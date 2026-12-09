using System.Diagnostics;
using Reloaded.Mod.Launcher.Lib.Models.ViewModel.Dialog;
using Xunit.Abstractions;

namespace Reloaded.Mod.Loader.Tests.Launcher;

public class PublishPreviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-publish-preview-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _output;
    public PublishPreviewTests(ITestOutputHelper output) { _output = output; Directory.CreateDirectory(_root); }
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void ExcludedFilesHonorIncludeOverridesAndNestedPaths()
    {
        var expected = new HashSet<string>();
        for (var i = 0; i < 250; i++)
        {
            var folder = i % 3 == 0 ? Path.Combine(_root, "nested") : _root; Directory.CreateDirectory(folder);
            var keep = i % 10 == 0;
            var name = (keep ? "keep-" : "file-") + i + (i % 2 == 0 ? ".tmp" : ".bak");
            var path = Path.Combine(folder, name); File.WriteAllText(path, "owned fixture");
            if (!keep) expected.Add(Path.GetRelativePath(_root, path));
        }
        var configPath = Path.Combine(_root, ModConfig.ConfigFileName); File.WriteAllText(configPath, "owned fixture");
        File.WriteAllText(Path.Combine(_root, "readme.txt"), "owned fixture");
        var config = new ModConfig { ModId = "owned.preview", IgnoreRegexes = new List<string> { @"\.tmp$", @"\.bak$" }, IncludeRegexes = new List<string> { "keep-" } };
        var model = new PublishModDialogViewModel(new PathTuple<ModConfig>(configPath, config));
        var allocated = GC.GetTotalAllocatedBytes(true); var watch = Stopwatch.StartNew();
        var excluded = model.GetExcludedFiles(); watch.Stop();
        allocated = GC.GetTotalAllocatedBytes(true) - allocated;
        Assert.Equal(225, excluded.Count);
        Assert.True(expected.SetEquals(excluded.Select(path => path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar))));
        _output.WriteLine("RELOADED_PREVIEW_MEASUREMENT " + JsonSerializer.Serialize(new { elapsedMs = watch.Elapsed.TotalMilliseconds, allocatedBytes = allocated, files = 252, ignored = excluded.Count }));
    }
}
