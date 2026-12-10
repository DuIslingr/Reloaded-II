namespace Reloaded.Mod.Loader.Utilities;

/// <summary>Preserves native image ordering for older shared-hooks packages.</summary>
internal static class NativeAssemblerPreparation
{
    internal static void Preload(string managedLibraryPath)
    {
        // Legacy Reloaded.Assembler allocates constrained buffers before loading
        // FASM. Under Wine those buffers can occupy FASM's low-address image slot,
        // forcing relocation above the range its 32-bit absolute addresses support.
        // Honor the legacy wrapper's working-directory-first lookup order.
        var name = IntPtr.Size == 8 ? "FASMX64.DLL" : "FASM.DLL";
        var path = File.Exists(name)
            ? Path.GetFullPath(name)
            : Path.Combine(Path.GetDirectoryName(managedLibraryPath)!, name);

        // A future hooks backend may not use FASM. No native file is required here.
        if (!File.Exists(path))
            return;

        // Keep this reference for process lifetime: legacy assembler delegates and
        // generated hooks can remain live after an individual mod context changes.
        _ = NativeLibrary.Load(path);
    }
}
