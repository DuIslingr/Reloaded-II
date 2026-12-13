using IOEx = Reloaded.Mod.Loader.IO.Utility.IOEx;

namespace Reloaded.Mod.Loader.Tests.IO;

public class DirectoryTraversalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Reloaded-Traversal-" + Guid.NewGuid().ToString("N"));

    public DirectoryTraversalTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (Exception) { /* Best effort. */ }
    }

    [Fact]
    public void GetFilesEx_SkipsLinksBackToParentFolders()
    {
        var mod = Path.Combine(_root, "mod");
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, "ModConfig.json"), "{}");

        // Two links back to the root: without cycle detection the search grows as 2^depth up to the depth cap.
        if (!TryCreateDirectoryLink(Path.Combine(mod, "loop1"), _root) || !TryCreateDirectoryLink(Path.Combine(mod, "loop2"), _root))
            return; // Creating symbolic links needs a privilege the test runner may not have.

        var search = Task.Run(() => IOEx.GetFilesEx(_root, "ModConfig.json", int.MaxValue, 0));
        Assert.True(search.Wait(TimeSpan.FromSeconds(30)), "Search did not finish; link cycle was followed.");
        Assert.Equal(new[] { Path.Combine(mod, "ModConfig.json") }, search.Result);
    }

    [Fact]
    public void GetFilesEx_FollowsLinksToOtherFolders()
    {
        var outside = Path.Combine(_root, "outside");
        var mods = Path.Combine(_root, "mods");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(mods);
        File.WriteAllText(Path.Combine(outside, "ModConfig.json"), "{}");

        if (!TryCreateDirectoryLink(Path.Combine(mods, "linked"), outside))
            return;

        Assert.Equal(new[] { Path.Combine(mods, "linked", "ModConfig.json") }, IOEx.GetFilesEx(mods, "ModConfig.json", int.MaxValue, 0));
    }

    [Fact]
    public void GetFilesEx_SupportsWildcards()
    {
        var sub = Path.Combine(_root, "sub");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "a.json"), "{}");
        File.WriteAllText(Path.Combine(sub, "b.txt"), "");

        Assert.Equal(new[] { Path.Combine(sub, "a.json") }, IOEx.GetFilesEx(_root, "*.json", 2, 1));
        Assert.Equal(new[] { Path.Combine(sub, "a.json") }, IOEx.GetFilesInDirectory(sub, "?.json"));
    }

    [Fact]
    public void GetFilesEx_SkipsSubfolderLinksThatCannotBeResolved()
    {
        var good = Path.Combine(_root, "good");
        Directory.CreateDirectory(good);
        File.WriteAllText(Path.Combine(good, "ModConfig.json"), "{}");

        // a -> b -> a: neither link resolves, and listing either one fails.
        if (!TryCreateDirectoryLink(Path.Combine(_root, "a"), Path.Combine(_root, "b")) ||
            !TryCreateDirectoryLink(Path.Combine(_root, "b"), Path.Combine(_root, "a")))
            return;

        Assert.Equal(new[] { Path.Combine(good, "ModConfig.json") }, IOEx.GetFilesEx(_root, "ModConfig.json", int.MaxValue, 0));
    }

    [Fact]
    public void GetFilesInDirectory_MatchesLikeDirectoryGetFiles()
    {
        File.WriteAllText(Path.Combine(_root, "README"), "");
        File.WriteAllText(Path.Combine(_root, "a.json"), "{}");

        Assert.Equal(Directory.GetFiles(_root, "*.*").Order(), IOEx.GetFilesInDirectory(_root, "*.*").Order());
        Assert.Contains(Path.Combine(_root, "README"), IOEx.GetFilesInDirectory(_root, "*.*"));
    }

    [Fact]
    public void GetFilesEx_ReturnsNothingForMissingFolder()
    {
        Assert.Empty(IOEx.GetFilesEx(Path.Combine(_root, "missing"), "ModConfig.json", 2, 1));
    }

    private static bool TryCreateDirectoryLink(string path, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(path, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
