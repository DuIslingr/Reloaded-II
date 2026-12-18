using IOEx = Reloaded.Mod.Loader.IO.Utility.IOEx;

namespace Reloaded.Mod.Loader.Tests.IO;

/// <summary>
/// Config services, mod config helpers, directory moves and PE parsing with unusual input.
/// </summary>
public class LoaderIOEdgeCaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-io-" + Guid.NewGuid().ToString("N"));
    private string ModsFolder => Path.Combine(_root, "Mods");
    private string UserFolder => Path.Combine(_root, "User");

    public LoaderIOEdgeCaseTests()
    {
        Directory.CreateDirectory(ModsFolder);
        Directory.CreateDirectory(UserFolder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private LoaderConfig MakeLoaderConfig() => new() { ModConfigDirectory = ModsFolder, ModUserConfigDirectory = UserFolder };

    private string WriteMod(string folder, string json)
    {
        var directory = Path.Combine(ModsFolder, folder);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ModConfig.ConfigFileName);
        File.WriteAllText(path, json);
        return path;
    }

    /* Config services */

    [Fact]
    public void ModConfigService_SkipsModWithoutId()
    {
        WriteMod("A", """{ "ModId": "mod.a" }""");
        WriteMod("B", """{ "ModId": null }""");

        using var service = new ModConfigService(MakeLoaderConfig(), new SynchronizationContext());

        var item = Assert.Single(service.GetSnapshot());
        Assert.Equal("mod.a", item.Config.ModId);
        Assert.True(service.ItemsById.ContainsKey("mod.a"));
    }

    [Fact]
    public void ModUserConfigService_SkipsUserConfigWithoutId()
    {
        WriteMod("A", """{ "ModId": "mod.a" }""");
        var userConfigFolder = Path.Combine(UserFolder, "broken");
        Directory.CreateDirectory(userConfigFolder);
        File.WriteAllText(Path.Combine(userConfigFolder, ModUserConfig.ConfigFileName), """{ "ModId": null }""");

        var context = new SynchronizationContext();
        using var modService = new ModConfigService(MakeLoaderConfig(), context);
        using var userService = new ModUserConfigService(MakeLoaderConfig(), modService, context);

        Assert.All(userService.GetSnapshot(), x => Assert.NotNull(x.Config.ModId));
        Assert.True(userService.ItemsById.ContainsKey("mod.a"));
    }

    [Fact]
    public void GetMissingDependencies_IgnoresIdCase()
    {
        WriteMod("A", """{ "ModId": "mod.a", "ModDependencies": [ "MOD.B" ] }""");
        WriteMod("B", """{ "ModId": "mod.b" }""");

        using var service = new ModConfigService(MakeLoaderConfig(), new SynchronizationContext());

        Assert.True(service.GetMissingDependenciesFromSnapshot(Array.Empty<ModConfig>()).AllAvailable);
    }

    [Fact]
    public void ChangedModId_IsReportedAsNewMod_AndGetsUserConfig()
    {
        var path = WriteMod("A", """{ "ModId": "mod.a" }""");
        var context = new SynchronizationContext();
        using var modService = new ModConfigService(MakeLoaderConfig(), context);
        using var userService = new ModUserConfigService(MakeLoaderConfig(), modService, context);

        var removed = new List<string>();
        var added = new List<string>();
        modService.OnRemoveItem += x => { lock (removed) removed.Add(x.Config.ModId); };
        modService.OnAddItem += x => { lock (added) added.Add(x.Config.ModId); };

        File.WriteAllText(path, """{ "ModId": "mod.renamed" }""");
        modService.ForceRefresh();

        Assert.True(modService.ItemsById.ContainsKey("mod.renamed"));
        lock (removed) Assert.Contains("mod.a", removed);
        lock (added) Assert.Contains("mod.renamed", added);
        Assert.True(File.Exists(ModUserConfig.GetUserConfigPathForMod("mod.renamed", UserFolder)));
    }

    [Fact]
    public void FullRefresh_KeepsModWhoseConfigIsLocked()
    {
        var path = WriteMod("A", """{ "ModId": "mod.a" }""");
        using var service = new ModConfigService(MakeLoaderConfig(), new SynchronizationContext());
        Assert.True(service.ItemsById.ContainsKey("mod.a"));

        var removed = new List<string>();
        service.OnRemoveItem += x => { lock (removed) removed.Add(x.Config.ModId); };
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            service.ForceRefresh();

        Assert.True(service.ItemsById.ContainsKey("mod.a"));
        lock (removed) Assert.Empty(removed);
    }

    [Fact]
    public async Task IncompleteListingDuringQueuedRefresh_IsRetried()
    {
        var path = WriteMod("A", """{ "ModId": "mod.a" }""");
        var reads = 0;
        using var service = new ListingService(ModsFolder, () =>
        {
            // The first read (on initialization) succeeds. Then it fails for the forced refresh and for the
            // queued refresh that starts; the retry after that succeeds.
            var read = Interlocked.Increment(ref reads);
            if (read is 2 or 3) throw new IOException("listing failed");
            return new List<PathTuple<ModConfig>> { new(path, new ModConfig { ModId = read == 1 ? "mod.a" : "mod.b" }) };
        });

        service.ForceRefresh();
        await WaitUntil(() => service.GetSnapshot().Any(x => x.Config.ModId == "mod.b"));
        Assert.True(Volatile.Read(ref reads) >= 4);
    }

    [Fact]
    public async Task ListingThatKeepsFailing_IsNotRetriedForever()
    {
        var path = WriteMod("A", """{ "ModId": "mod.a" }""");
        var reads = 0;
        using var service = new ListingService(ModsFolder, () =>
        {
            if (Interlocked.Increment(ref reads) > 1) throw new IOException("listing failed");
            return new List<PathTuple<ModConfig>> { new(path, new ModConfig { ModId = "mod.a" }) };
        });

        service.ForceRefresh();
        await Task.Delay(2000);
        var settled = Volatile.Read(ref reads);
        Assert.InRange(settled, 3, 8); // Initialization, the forced read, then a bounded number of retries.
        await Task.Delay(500);
        Assert.Equal(settled, Volatile.Read(ref reads));
        Assert.Single(service.GetSnapshot()); // The current list is kept.
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(20, deadline.Token);
    }

    private sealed class ListingService : ConfigServiceBase<ModConfig>
    {
        public ListingService(string folder, Func<List<PathTuple<ModConfig>>> read) =>
            Initialize(folder, ModConfig.ConfigFileName, read, new SynchronizationContext());
    }

    /* Mod config helpers */

    [Fact]
    public void GetManagedDllPath_UsesR2RDllOfCurrentArchitectureOnly()
    {
        var path = WriteMod("R2R", """{ "ModId": "mod.r2r", "ModDll": "mod.dll", "ModR2RManagedDll32": "x86/mod.dll", "ModR2RManagedDll64": "x64/mod.dll" }""");
        var config = IConfig<ModConfig>.FromPath(path);
        var folder = Path.GetDirectoryName(path)!;
        var current = Environment.Is64BitProcess ? "x64" : "x86";
        var other = Environment.Is64BitProcess ? "x86" : "x64";

        // Only the other architecture's R2R build exists: use the regular DLL.
        Directory.CreateDirectory(Path.Combine(folder, other));
        File.WriteAllText(Path.Combine(folder, other, "mod.dll"), "");
        Assert.Equal(Path.Combine(folder, "mod.dll"), config.GetManagedDllPath(path));

        Directory.CreateDirectory(Path.Combine(folder, current));
        File.WriteAllText(Path.Combine(folder, current, "mod.dll"), "");
        Assert.Equal(ModConfig.GetManagedDllPath(path, config), Environment.Is64BitProcess
            ? ModConfig.GetR2RManagedDllPath64(path, config)
            : ModConfig.GetR2RManagedDllPath32(path, config));
    }

    /* Directory moves */

    [Fact]
    public void MoveDirectory_RefusesTargetInsideSource()
    {
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "file.txt"), "data");

        Assert.Throws<ArgumentException>(() => IOEx.MoveDirectory(source, Path.Combine(source, "inner")));
        Assert.Throws<ArgumentException>(() => IOEx.MoveDirectory(source, source));
        Assert.False(Directory.Exists(Path.Combine(source, "inner")));

        // A sibling whose name starts with the source's name is fine.
        var sibling = source + "2";
        IOEx.MoveDirectory(source, sibling);
        Assert.True(File.Exists(Path.Combine(sibling, "file.txt")));
    }

    /* PE parsing */

    private const int NumberOfRvaAndSizesOffset64 = 108; // Offset in IMAGE_OPTIONAL_HEADER64.

    private static int GetOptionalHeaderOffset(byte[] image) => BitConverter.ToInt32(image, 0x3C) + 4 + 20;

    [Fact]
    public void PeParser_ReadsFromStreamThatDoesNotStartAtZero()
    {
        var image = File.ReadAllBytes("HelloWorld64.exe");
        using var expected = new BasicPeParser(new MemoryStream(image), false);

        var padded = new byte[1000 + image.Length];
        image.CopyTo(padded, 1000);
        using var stream = new MemoryStream(padded) { Position = 1000 };
        using var parser = new BasicPeParser(stream, false);

        Assert.Equal(expected.FileHeader.Machine, parser.FileHeader.Machine);
        Assert.Equal(expected.ImageSectionHeaders.Length, parser.ImageSectionHeaders.Length);
        Assert.Equal(expected.GetImportDescriptorNames(), parser.GetImportDescriptorNames());
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(0x10000000u)]
    public void PeParser_HandlesUnusualDataDirectoryCounts(uint count)
    {
        var image = File.ReadAllBytes("HelloWorld64.exe");
        using var expected = new BasicPeParser(new MemoryStream(image), false);
        BitConverter.GetBytes(count).CopyTo(image, GetOptionalHeaderOffset(image) + NumberOfRvaAndSizesOffset64);

        using var parser = new BasicPeParser(new MemoryStream(image), false);

        Assert.Equal((int)Math.Min(count, 16), parser.DataDirectories.Length);
        // Section headers are found from SizeOfOptionalHeader, whatever the number of data directories.
        Assert.Equal(expected.ImageSectionHeaders.Select(x => x.VirtualAddress), parser.ImageSectionHeaders.Select(x => x.VirtualAddress));
        if (count < 2)
            Assert.Empty(parser.ImportDescriptors);
        else
            Assert.Equal(expected.GetImportDescriptorNames(), parser.GetImportDescriptorNames());
    }
}
