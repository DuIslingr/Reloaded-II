using System;
using System.IO;
using System.Linq;
using Reloaded.Mod.Launcher.Lib.Utility;
using Xunit;

namespace Reloaded.Mod.Loader.Tests.Launcher;

public class ModTrashTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-linux-trash-" + Guid.NewGuid().ToString("N"));
    private string Trash => Path.Combine(_root, "Trash");
    public ModTrashTests() => Directory.CreateDirectory(_root);

    [LinuxFact]
    public void TrashRetainsPayloadAndEscapedOriginalPathWithPrivateDirectories()
    {
        var source = Path.Combine(_root, "mod # café"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "payload"), "owned recoverable fixture");
        ModTrash.MoveToFreedesktopTrash(source, Trash);
        Assert.False(Directory.Exists(source));
        var payload = Assert.Single(Directory.GetDirectories(Path.Combine(Trash, "files")));
        Assert.Equal("owned recoverable fixture", File.ReadAllText(Path.Combine(payload, "payload")));
        var metadata = File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(Trash, "info"))));
        Assert.Contains("Path=" + Uri.EscapeDataString(source).Replace("%2F", "/"), metadata);
        Assert.Contains("DeletionDate=", metadata);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Trash));
        Directory.Move(payload, source); Assert.True(File.Exists(Path.Combine(source, "payload")));
    }

    [LinuxFact]
    public void RepeatedNamesDoNotOverwriteEarlierTrashEntries()
    {
        foreach (var parent in new[] { "a", "b" })
        {
            var source = Path.Combine(_root, parent, "mod"); Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "payload"), parent);
            ModTrash.MoveToFreedesktopTrash(source, Trash);
        }
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Trash, "info")).Length);
        Assert.Equal(new[] { "a", "b" }, Directory.GetDirectories(Path.Combine(Trash, "files"))
            .Select(p => File.ReadAllText(Path.Combine(p, "payload"))).OrderBy(x => x));
    }

    [LinuxFact]
    public void FailedMoveLeavesNoOrphanMetadata()
    {
        Assert.Throws<DirectoryNotFoundException>(() => ModTrash.MoveToFreedesktopTrash(Path.Combine(_root, "missing"), Trash));
        Assert.Empty(Directory.GetFiles(Path.Combine(Trash, "info")));
    }

    [LinuxFact]
    public void SymbolicTrashDirectoryIsRejectedWithoutTouchingSourceOrTarget()
    {
        var source = Path.Combine(_root, "mod"); Directory.CreateDirectory(source);
        var target = Path.Combine(_root, "target"); Directory.CreateDirectory(target);
        Directory.CreateSymbolicLink(Trash, target);
        Assert.Throws<IOException>(() => ModTrash.MoveToFreedesktopTrash(source, Trash));
        Assert.True(Directory.Exists(source)); Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    public sealed class LinuxFactAttribute : FactAttribute
    {
        public LinuxFactAttribute() { if (!OperatingSystem.IsLinux()) Skip = "Freedesktop trash is exercised by the portable Linux test host."; }
    }

    public void Dispose() => Directory.Delete(_root, true);
}
