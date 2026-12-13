using Reloaded.Mod.Launcher.Lib.Utility;

namespace Reloaded.Mod.Loader.Tests.Launcher;

public class ModDeletionTests : IDisposable
{
    [Fact]
    public void ShellLayoutsMatchTheX86AndX64HeaderPacking()
    {
        Assert.Equal(30, System.Runtime.InteropServices.Marshal.SizeOf<WindowsTrash.Operation32>());
        Assert.Equal(56, System.Runtime.InteropServices.Marshal.SizeOf<WindowsTrash.Operation64>());
        Assert.Equal(18, System.Runtime.InteropServices.Marshal.OffsetOf<WindowsTrash.Operation32>("Aborted").ToInt32());
        Assert.Equal(36, System.Runtime.InteropServices.Marshal.OffsetOf<WindowsTrash.Operation64>("Aborted").ToInt32());
        Assert.Equal(0x4450, WindowsTrash.RecycleFlags);
    }
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-delete-" + Guid.NewGuid().ToString("N"));
    private string Mods => Path.Combine(_root, "Mods");
    public ModDeletionTests() => Directory.CreateDirectory(Mods);

    private PathTuple<ModConfig> Mod(string id, string? folder = null, params string[] dependencies)
    {
        var directory = Path.Combine(Mods, folder ?? id); Directory.CreateDirectory(directory);
        var tuple = new PathTuple<ModConfig>(Path.Combine(directory, "ModConfig.json"), new ModConfig { ModId = id, ModName = id, ModDependencies = dependencies });
        tuple.Save(); return tuple;
    }
    private PathTuple<ApplicationConfig> App(string id, string[] enabled, string[] sorted)
    {
        var tuple = new PathTuple<ApplicationConfig>(Path.Combine(_root, id, "AppConfig.json"),
            new ApplicationConfig { AppId = id, AppName = id, EnabledMods = enabled, SortedMods = sorted });
        tuple.Save(); return tuple;
    }

    [Fact]
    public void WarningsCoverAllGamesAndTransitiveDependenciesAndCycles()
    {
        var api = Mod("api"); var mid = Mod("middle", null, "api", "leaf"); var leaf = Mod("leaf", null, "middle");
        var apps = new[] { App("game1", new[] { "middle" }, Array.Empty<string>()), App("game2", new[] { "leaf" }, Array.Empty<string>()) };
        var plan = ModDeletion.Prepare(new[] { api }, new[] { api, mid, leaf }, apps, Mods);
        Assert.Equal(2, plan.Warnings.Length);
        Assert.Contains(plan.Warnings, w => w.Contains("game1") && w.Contains("middle"));
        Assert.Contains(plan.Warnings, w => w.Contains("game2") && w.Contains("leaf"));
    }

    [Fact]
    public void NestedModsAreIncludedAndFoldersAreRemovedOnlyOnce()
    {
        var parent = Mod("parent"); var child = Mod("child", Path.Combine("parent", "nested")); var sibling = Mod("sibling", "parentSibling");
        var plan = ModDeletion.Prepare(new[] { parent, child, parent }, new[] { parent, child, sibling }, Array.Empty<PathTuple<ApplicationConfig>>(), Mods);
        Assert.Single(plan.Directories); Assert.Equal(2, plan.Mods.Length);
        Assert.DoesNotContain(plan.Mods, m => m.Id == "sibling");
    }

    [Theory]
    [InlineData(".")]
    [InlineData("../ModsSibling")]
    public void RootAndOutsideFoldersAreRejected(string folder)
    {
        var mod = Mod("invalid", folder);
        Assert.Throws<InvalidOperationException>(() => ModDeletion.Prepare(new[] { mod }, new[] { mod }, Array.Empty<PathTuple<ApplicationConfig>>(), Mods));
    }

    [Fact]
    public void StaleSelectionsAreRejected()
    {
        var mod = Mod("gone");
        Assert.Throws<InvalidOperationException>(() => ModDeletion.Prepare(new[] { mod }, Array.Empty<PathTuple<ModConfig>>(), Array.Empty<PathTuple<ApplicationConfig>>(), Mods));
    }

    [Fact]
    public async Task TrashIsDefaultAndOnlyActuallyRemovedIdsAreCleanedFromEveryApplication()
    {
        var removed = Mod("removed"); var locked = Mod("locked");
        var apps = new[] { App("one", new[] { "REMOVED", "locked", "other" }, new[] { "other", "removed", "locked" }), App("two", Array.Empty<string>(), new[] { "removed", "other" }) };
        var plan = ModDeletion.Prepare(new[] { removed, locked }, new[] { removed, locked }, apps, Mods);
        var thread = Environment.CurrentManagedThreadId;
        var result = await ModDeletion.RemoveAsync(plan, remove: (directory, permanent) =>
        {
            Assert.False(permanent); Assert.NotEqual(thread, Environment.CurrentManagedThreadId);
            if (directory.EndsWith("locked")) throw new IOException("Owned locked fixture");
            Directory.Move(directory, Path.Combine(_root, "recoverable"));
        });
        Assert.Single(result.Errors); Assert.Equal(new[] { "removed" }, result.RemovedIds);
        Assert.Empty(await ModDeletion.CleanupAsync(apps, result.RemovedIds));
        Assert.Equal(new[] { "locked", "other" }, IConfig<ApplicationConfig>.FromPath(apps[0].Path).EnabledMods);
        Assert.Equal(new[] { "other", "locked" }, IConfig<ApplicationConfig>.FromPath(apps[0].Path).SortedMods);
        Assert.Equal(new[] { "other" }, IConfig<ApplicationConfig>.FromPath(apps[1].Path).SortedMods);
        Assert.True(File.Exists(Path.Combine(_root, "recoverable", "ModConfig.json")));
        Assert.True(Directory.Exists(Path.GetDirectoryName(locked.Path)));
    }

    [Fact]
    public async Task NestedModRemovedBeforeParentFailureIsReportedAsRemoved()
    {
        var parent = Mod("parent"); var child = Mod("child", Path.Combine("parent", "nested"));
        var plan = ModDeletion.Prepare(new[] { parent }, new[] { parent, child }, Array.Empty<PathTuple<ApplicationConfig>>(), Mods);
        var result = await ModDeletion.RemoveAsync(plan, permanently: true, remove: (directory, _) =>
        {
            Directory.Delete(Path.Combine(directory, "nested"), true);
            throw new IOException("Owned locked fixture");
        });
        Assert.Single(result.Errors); Assert.Equal(new[] { "child" }, result.RemovedIds);
    }

    [Fact]
    public async Task PermanentRemovalRequiresExplicitFlag()
    {
        var mod = Mod("permanent"); var plan = ModDeletion.Prepare(new[] { mod }, new[] { mod }, Array.Empty<PathTuple<ApplicationConfig>>(), Mods);
        var result = await ModDeletion.RemoveAsync(plan, permanently: true);
        Assert.Empty(result.Errors); Assert.Single(result.RemovedIds); Assert.False(File.Exists(mod.Path));
    }

    [Fact]
    public async Task CanceledTrashDoesNotFallBackToPermanentDelete()
    {
        var mod = Mod("cancelled"); var other = Mod("untouched");
        var plan = ModDeletion.Prepare(new[] { mod, other }, new[] { mod, other }, Array.Empty<PathTuple<ApplicationConfig>>(), Mods);
        var calls = 0;
        var result = await ModDeletion.RemoveAsync(plan, remove: (_, _) => { calls++; throw new OperationCanceledException(); });
        Assert.True(result.Cancelled); Assert.Equal(1, calls);
        Assert.Empty(result.Errors); Assert.Empty(result.RemovedIds); Assert.True(File.Exists(mod.Path)); Assert.True(File.Exists(other.Path));
    }

    [Fact]
    public async Task CleanupContinuesAfterASaveFailureAndReportsThePath()
    {
        var apps = new[] { App("one", new[] { "removed" }, Array.Empty<string>()), App("two", new[] { "removed" }, Array.Empty<string>()) };
        var errors = await ModDeletion.CleanupAsync(apps, new[] { "removed" }, app => app == apps[0] ? Task.FromException(new IOException("owned failure")) : app.SaveAsync());
        Assert.Single(errors); Assert.Contains(apps[0].Path, errors[0].Message);
        Assert.Equal(new[] { "removed" }, apps[0].Config.EnabledMods);
        Assert.Empty(IConfig<ApplicationConfig>.FromPath(apps[1].Path).EnabledMods);
    }

    [Fact]
    public async Task NativeRecycleBinRetainsTheOwnedFixtureAndCanRestoreIt()
    {
        var mod = Mod("recycle-" + Guid.NewGuid().ToString("N"));
        var original = Path.GetDirectoryName(mod.Path)!;
        var plan = ModDeletion.Prepare(new[] { mod }, new[] { mod }, Array.Empty<PathTuple<ApplicationConfig>>(), Mods);
        var result = await ModDeletion.RemoveAsync(plan);
        Assert.Empty(result.Errors); Assert.Single(result.RemovedIds); Assert.False(Directory.Exists(original));
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        var recycle = Path.Combine(Path.GetPathRoot(original)!, "$Recycle.Bin", sid);
        string? metadata = null;
        foreach (var candidate in Directory.EnumerateFiles(recycle, "$I*"))
        {
            var bytes = File.ReadAllBytes(candidate);
            if (bytes.Length < 28) continue;
            var offset = BitConverter.ToInt64(bytes, 0) == 2 ? 28 : 24;
            var path = Encoding.Unicode.GetString(bytes, offset, bytes.Length - offset).TrimEnd('\0');
            if (string.Equals(path, original, StringComparison.OrdinalIgnoreCase)) { metadata = candidate; break; }
        }
        Assert.NotNull(metadata);
        var payload = Path.Combine(recycle, "$R" + Path.GetFileName(metadata)[2..]);
        Assert.True(File.Exists(Path.Combine(payload, "ModConfig.json")));
        Directory.Move(payload, original); // Restore only this GUID-owned entry, never empty the bin.
        File.Delete(metadata);
        Assert.True(File.Exists(mod.Path));
    }

    public void Dispose() => Directory.Delete(_root, true);
}
