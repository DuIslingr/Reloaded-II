using Reloaded.Hooks.Definitions.Enums;
using static Reloaded.Mod.Loader.Utilities.Native.Kernel32;
using static Reloaded.Mod.Loader.Utilities.Native.Kernel32.MEM_PROTECTION;
using static Reloaded.Mod.Loader.Utilities.Native.Kernel32.MEM_STATE;

namespace Reloaded.Mod.Loader.Utilities;

/// <summary>
/// Mass hooks Windows APIs to inject a callback which will be used to run a function once.
/// Then all hooks are undone.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Difficult to test in unit tests. Mostly covered by tests in Reloaded.Hooks. This is tested on executables using Steam DRM.")]
public unsafe class DelayInjector
{
    private List<DllEntry> _dlls;
    private List<IAsmHook> _hooks = new();
    private List<IReverseWrapper<Macros.AsmAction>> _wrappers = new();

    private Action _method;
    private Action<Exception> _onError;
    private int _triggered;
    private int* _asmEntryDllOrdinal;
    private int* _asmEntryFunctionOrdinal;
    private Logger _logger;

    /// <param name="hooks">The hooking library to use.</param>
    /// <param name="action">The function to run once, from the first hooked call.</param>
    /// <param name="logger">The loader's logger.</param>
    /// <param name="onError">Called if running <paramref name="action"/> fails; it can't throw to the hooked native code.</param>
    public DelayInjector(IReloadedHooks hooks, Action action, Logger logger, Action<Exception> onError = null)
    {
        _logger = logger;
        _onError = onError;

        // Allocate space for code to identify entry point from hooks.
        // DO NOT CHANGE, UNLESS ALSO CHANGING ASSEMBLY BELOW
        var utils = hooks.Utilities;
        
        // An implementation detail is this will allocate in 0-2GB range needed for our ASM to work.
        _asmEntryDllOrdinal = (int*)utils.WritePointer(0);
        _asmEntryFunctionOrdinal = (int*)utils.WritePointer(0);

        var assemblyFolder = Path.GetDirectoryName(typeof(DelayInjector).Assembly.Location);
        var predefinedDllPath = Path.Combine(assemblyFolder!, "DelayInjectHooks.json");

        _method = action;
        _dlls = JsonSerializer.Deserialize<List<DllEntry>>(File.ReadAllText(predefinedDllPath));

        // Game threads may already call a hooked function while later hooks are still being made;
        // HookImpl takes the same lock before it touches the hook list.
        lock (_hooks)
        {
            try
            {
                for (var x = 0; x < _dlls.Count; x++)
                {
                    var dll = _dlls[x];
                    var handle = GetModuleHandle(dll.Name);
                    if (handle == IntPtr.Zero)
                        continue;

                    for (var y = 0; y < dll.Functions.Length; y++)
                    {
                        var functionAddr = GetProcAddress(handle, dll.Functions[y]);
                        if (functionAddr == IntPtr.Zero)
                            continue;

                        // Before hooking, assert that our functions are executable. 
                        MEMORY_BASIC_INFORMATION mi = default;
                        VirtualQuery((nuint)functionAddr, &mi, (nuint)sizeof(MEMORY_BASIC_INFORMATION));
                        var isExecutable =
                            (mi.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE |
                                           PAGE_EXECUTE_WRITECOPY)) != 0;

                        if (mi.State != COMMIT || !isExecutable)
                            continue;

                        // Track the hook before activating it, so it is disabled with the others.
                        // If one already fired (on this thread), the rest are no longer needed.
                        var hook = CreateHook((ulong)functionAddr, x, y, hooks);
                        _hooks.Add(hook);
                        if (Volatile.Read(ref _triggered) == 0)
                            hook.Activate();
                    }
                }
            }
            catch
            {
                // Don't leave hooks active that would later run the loader after this setup failed.
                Dispose();
                throw;
            }

            // Without any hook, nothing would ever start the delayed load and the game would run without mods
            // while the launcher sees Reloaded as started.
            if (_hooks.Count == 0)
                throw new Exception("Delayed loading (DRM workaround) found none of the functions it hooks to start late, so mods would never be loaded.\n" +
                                    "Please report this game, and use ASI Loader instead: `Edit Application -> Deploy ASI Loader`.");
        }
    }

    /// <summary>
    /// Creates a hook for a specified address.
    /// </summary>
    /// <param name="address">The address to hook.</param>
    /// <param name="dllOrdinal">Index of the DLL in the DLL list.</param>
    /// <param name="functionOrdinal">Index of the function in the DLL's function list.</param>
    /// <param name="hooks">The hooking library to use.</param>
    private unsafe IAsmHook CreateHook(ulong address, int dllOrdinal, int functionOrdinal, IReloadedHooks hooks)
    {
        var utilities = hooks.Utilities;
        
        // Assumes function uses Microsoft call convention on x64.
        var asmCode = new string[]
        {
            $"{Macros._use32}",

            // Backup
            Macros.Is64Bit ? "sub rsp, 8" : "", // Stack alignment.
            $"{Macros.PushAll}",
            Macros.Is64Bit ? Macros.PushSseCallConvRegistersx64 : "", // Push Microsoft Call Convention SSE Float Registers

            $"mov dword [dword 0x{(ulong)_asmEntryDllOrdinal:X}], {dllOrdinal}",
            $"mov dword [dword 0x{(ulong)_asmEntryFunctionOrdinal:X}], {functionOrdinal}",

            utilities.GetAbsoluteCallMnemonics<Macros.AsmAction>(HookImpl, out var wrapper),

            // Restore
            Macros.Is64Bit ? Macros.PopSseCallConvRegistersx64 : "", // Pop Microsoft Call Convention SSE Float Registers
            $"{Macros.PopAll}",
            Macros.Is64Bit ? "add rsp, 8" : "", // Stack alignment.
        };

        _wrappers.Add(wrapper);

        // The current Reloaded.Hooks library has some shortcomings with handling invalid bytes leftover from
        // previous hooks. While we wait for the much more advanced Rust rewrite, `reloaded-hooks-rs`, requesting a
        // relative jump should be sufficient.
        return hooks.CreateAsmHook(asmCode, (long)address, new AsmHookOptions()
        {
            Behaviour = AsmHookBehaviour.ExecuteFirst,
            PreferRelativeJump = true,
            MaxOpcodeSize = 5,
            hookLength = -1,
        });
        // dw 'address' is still unsigned, it's signed in API for backcompat
    }

    /// <summary>
    /// Runs the action and undoes all hooks.
    /// </summary>
    private void HookImpl()
    {
        // Several game threads can be inside hooks at once, and a disabled hook can still be entered by a
        // thread that was already in its stub. Only the first one runs the load.
        if (Interlocked.Exchange(ref _triggered, 1) != 0)
            return;

        // This is called from native code; an exception escaping here would crash the game.
        try
        {
            // A failing log line must not stop the load.
            TryLog(() => $"Delay Injection via Entry Point: {GetEntryPointName()}", _logger.ColorInformation);

            // Dispose first to prevent potential recursion.
            lock (_hooks)
                Dispose();

            _method?.Invoke();
        }
        catch (Exception ex)
        {
            // Formatting the exception (e.g. a throwing Message getter) or writing the log can fail too;
            // the failure must still be reported below.
            TryLog(() => $"Delayed load failed: {ex.Message}\n{ex.StackTrace}", _logger.ColorError);

            // The load won't be tried again, so report it as failed initialization.
            try { _onError?.Invoke(ex); }
            catch (Exception) { /* Nothing more can be done without throwing into native code. */ }
        }
    }

    /// <summary>
    /// Writes a log line, ignoring any failure to build or write it.
    /// </summary>
    private void TryLog(Func<string> message, Color color)
    {
        try { _logger.LogWriteLineAsync(message(), color); }
        catch (Exception) { /* Logging is best effort here. */ }
    }

    /// <summary>
    /// Gets the name of the hooked function that triggered the load, for the log.
    /// </summary>
    private string GetEntryPointName()
    {
        // Every stub writes both ordinals, so with several threads in stubs the pair can mix two hooks.
        var dllOrdinal = *_asmEntryDllOrdinal;
        var functionOrdinal = *_asmEntryFunctionOrdinal;
        if ((uint)dllOrdinal >= (uint)_dlls.Count)
            return "unknown";

        var dll = _dlls[dllOrdinal];
        return (uint)functionOrdinal < (uint)dll.Functions.Length ? $"{dll.Name}, {dll.Functions[functionOrdinal]}" : dll.Name;
    }

    /// <summary>
    /// Disables all performed hooks.
    /// </summary>
    private void Dispose()
    {
        foreach (var hook in _hooks)
            hook.Disable();

        // The wrappers are kept: a thread that entered a stub before it was disabled still calls through
        // its wrapper, which must not be collected under it. Later calls return at the check above.
    }

    private struct DllEntry
    {
        public string Name { get; set; }
        public string[] Functions { get; set; }
    }
}