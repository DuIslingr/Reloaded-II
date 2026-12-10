// Bounded compatibility probe: assemble RET using the existing mod's assembler.
// With an optional loader DLL, exercise its process-exit hook in this disposable
// child only. The assembled RET is never executed. No other process is modified.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;

if (args.Length == 3 && args[0] == "library-tests")
{
    RunLibraryTests(args[1], args[2]);
    return;
}

if (args.Length is < 2 or > 4 || (args.Length == 4 && args[3] != "threadpool"))
    throw new ArgumentException("ASSEMBLER_DLL NEW_JSONL [LOADER_DLL [threadpool]]");
var assemblyPath = Path.GetFullPath(args[0]);
using var output = new StreamWriter(new FileStream(args[1], FileMode.CreateNew)) { AutoFlush = true };
void Mark(string stage, object? data = null) => output.WriteLine(JsonSerializer.Serialize(new
{
    stage, data, runtime = RuntimeInformation.FrameworkDescription,
    architecture = RuntimeInformation.ProcessArchitecture.ToString()
}));
Mark("entered");
try
{
    var folder = Path.GetDirectoryName(assemblyPath)!;
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        foreach (var directory in args.Length >= 3 ? new[] { folder, Path.GetDirectoryName(Path.GetFullPath(args[2]))! } : new[] { folder })
        {
            var candidate = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(candidate)) return context.LoadFromAssemblyPath(candidate);
        }
        return null;
    };
    var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
    var type = assembly.GetType("Reloaded.Assembler.Assembler", throwOnError: true)!;
    Mark("assembly-loaded", new { assembly.FullName });
    var method = type.GetMethod("Assemble", new[] { typeof(string), typeof(ushort) })
        ?? throw new MissingMethodException(type.FullName, "Assemble(string, ushort)");
    object? instance = null;
    if (!method.IsStatic)
    {
        var constructor = type.GetConstructors().Single(c => c.GetParameters().All(p => p.HasDefaultValue));
        instance = constructor.Invoke(constructor.GetParameters().Select(p => p.DefaultValue).ToArray());
    }
    Mark("before-assemble");
    try
    {
        var bytes = (byte[])method.Invoke(instance, new object[] { $"use{IntPtr.Size * 8}\nret", (ushort)100 })!;
        if (!bytes.SequenceEqual(new byte[] { 0xC3 })) throw new InvalidDataException("Unexpected RET encoding");
        Mark("passed", new { bytes = Convert.ToHexString(bytes) });
    }
    finally { (instance as IDisposable)?.Dispose(); }
    if (args.Length >= 3)
    {
        void CreateExitHook()
        {
        Mark("before-exit-hook", new { threadpool = Thread.CurrentThread.IsThreadPoolThread });
        var hooksAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(folder, "Reloaded.Hooks.dll"));
        var hooksType = hooksAssembly.GetType("Reloaded.Hooks.ReloadedHooks", throwOnError: true)!;
        var hooks = hooksType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? hooksType.GetField("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
            ?? throw new MissingMemberException(hooksType.FullName, "Instance");
        var loader = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[2]));
        var exitHookType = loader.GetType("Reloaded.Mod.Loader.Utilities.ProcessExitHook", throwOnError: true)!;
        var exitHook = Activator.CreateInstance(exitHookType, new[] { hooks });
        Mark("exit-hook-passed");
        GC.KeepAlive(exitHook);
        }
        if (args.Length == 4) Task.Run(CreateExitHook).GetAwaiter().GetResult();
        else CreateExitHook();
    }
}
catch (Exception error)
{
    Mark("failed", new { error = error.ToString() });
    Environment.ExitCode = 1;
}

// Run the library's unchanged synchronous tests under Wine without requiring
// the .NET Framework VSTest console. Native Windows uses its normal xUnit runner.
static void RunLibraryTests(string testAssembly, string trace)
{
    var path = Path.GetFullPath(testAssembly);
    var folder = Path.GetDirectoryName(path)!;
    using var output = new StreamWriter(new FileStream(trace, FileMode.CreateNew)) { AutoFlush = true };
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        var candidate = Path.Combine(folder, name.Name + ".dll");
        return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
    };
    Directory.SetCurrentDirectory(folder);
    var type = AssemblyLoadContext.Default.LoadFromAssemblyPath(path).GetType("Reloaded.Assembler.Tests.Assemble", true)!;
    foreach (var name in new[] { "GetVersion", "AssembleMnemonics", "ConcurrentAssembleMnemonics",
                 "AssemblerSpam", "AssembleException", "AssembleFile", "AssembleOutOfTextMemory" })
    {
        try
        {
            type.GetMethod(name)!.Invoke(Activator.CreateInstance(type), null);
            output.WriteLine(JsonSerializer.Serialize(new { name, passed = true, runtime = RuntimeInformation.FrameworkDescription }));
        }
        catch (Exception error)
        {
            output.WriteLine(JsonSerializer.Serialize(new { name, passed = false, error = error.ToString(), runtime = RuntimeInformation.FrameworkDescription }));
            Environment.ExitCode = 1;
            return;
        }
    }
}
