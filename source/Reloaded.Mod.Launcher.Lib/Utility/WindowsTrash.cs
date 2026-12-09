using System.Runtime.InteropServices;

namespace Reloaded.Mod.Launcher.Lib.Utility;

internal static unsafe partial class WindowsTrash
{
    // ALLOWUNDO | NOCONFIRMATION | NOERRORUI | WANTNUKEWARNING. The app confirms
    // the batch; retain the shell's warning if recycling would become permanent.
    internal const ushort RecycleFlags = 0x4450;

    internal static bool IsWine
    {
        get
        {
            if (!NativeLibrary.TryLoad("ntdll.dll", out var module)) return false;
            try { return NativeLibrary.TryGetExport(module, "wine_get_version", out _); }
            finally { NativeLibrary.Free(module); }
        }
    }


    internal static void Move(string directory)
    {
        directory = Path.GetFullPath(directory);
        if (directory.IndexOfAny(new[] { '*', '?', '\0' }) >= 0)
            throw new ArgumentException("The recycle source must be a single literal directory.", nameof(directory));
        var source = directory + "\0\0";
        fixed (char* from = source)
        {
            int result, aborted;
            if (IntPtr.Size == 8)
            {
                var operation = new Operation64 { Function = 3, From = (ulong)from, Flags = RecycleFlags };
                result = SHFileOperation(&operation); aborted = operation.Aborted;
            }
            else
            {
                var operation = new Operation32 { Function = 3, From = (uint)from, Flags = RecycleFlags };
                result = SHFileOperation(&operation); aborted = operation.Aborted;
            }
            if (aborted != 0 || result == 0x75) throw new OperationCanceledException("Recycling was cancelled.");
            if (result != 0) throw new IOException($"Shell recycling failed (0x{result:X}).");
        }
    }

    // shellapi.h uses pack(1) for x86 and natural alignment for x64. Explicit
    // pointer widths let both ABI layouts be verified in either test process.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct Operation32
    {
        internal uint Owner, Function, From, To;
        internal ushort Flags;
        internal int Aborted;
        internal uint NameMappings, ProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Operation64
    {
        internal ulong Owner;
        internal uint Function;
        internal ulong From, To;
        internal ushort Flags;
        internal int Aborted;
        internal ulong NameMappings, ProgressTitle;
    }

    // Pinned UTF-16 double-NUL source and the stack operation remain alive for the
    // synchronous call. No owned HWND or mapping handle is requested/returned.
    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    private static partial int SHFileOperation(void* operation);
}
