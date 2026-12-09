using System.Text.Json;
using System.Text.Json.Serialization;
using Reloaded.Mod.Loader.IO.Config;
using Xunit;

namespace Reloaded.Mod.Loader.IO.Tests;

public class GeneratedConfigSerializationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reloaded-config-serialization-" + Guid.NewGuid().ToString("N"));
    public GeneratedConfigSerializationTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task GeneratedWritesPreserveReflectionBytesAndRoundTrip(int kind)
    {
        var metadata = new Dictionary<string, object>
        {
            ["parsed"] = JsonSerializer.Deserialize<JsonElement>("{\"array\":[true,null,12.50],\"text\":\"é < > &\"}"),
            ["runtime"] = new RuntimeData { Name = "custom é < > &", Values = new[] { 1, 2, 3 } },
            ["converted"] = new ConvertedData(), ["string"] = "hello", ["number"] = 12.5m, ["null"] = null!
        };
        if (kind == 0) await Check(new ModConfig { ModId = "owned", ModName = "name é", PluginData = metadata });
        if (kind == 1) await Check(new ApplicationConfig { AppId = "owned", AppName = "name é", PluginData = metadata });
        if (kind == 2) await Check(new LoaderConfig
        {
            ApplicationConfigDirectory = Path.Combine(_root, "Apps"), ModConfigDirectory = Path.Combine(_root, "Mods"),
            ModUserConfigDirectory = Path.Combine(_root, "Users"), PluginConfigDirectory = Path.Combine(_root, "Plugins"),
            MiscConfigDirectory = Path.Combine(_root, "Misc"), UsePortableMode = true
        });
        if (kind == 3) await Check(new ModUserConfig { ModId = "owned", PluginData = metadata, AllowPrereleases = true });
    }

    private async Task Check<T>(T config) where T : IConfig<T>, new()
    {
        var info = IConfig<T>.GetJsonTypeInfoHelper(out var supportsSerialize);
        Assert.True(supportsSerialize); Assert.NotNull(info);
        var reflection = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        var generated = JsonSerializer.Serialize(config, info!);
        Assert.Equal(reflection, generated);
        var parsed = JsonSerializer.Deserialize(generated, info!)!;
        Assert.Equal(generated, JsonSerializer.Serialize(parsed, info!));
        var path = Path.Combine(_root, "config.json");
        IConfig<T>.ToPath(config, path);
        Assert.Equal(reflection + System.Environment.NewLine, File.ReadAllText(path));
        await IConfig<T>.ToPathAsync(config, path);
        Assert.Equal(reflection, File.ReadAllText(path));
        if (config is LoaderConfig)
        {
            using var document = JsonDocument.Parse(generated);
            foreach (var name in new[] { "ApplicationConfigDirectory", "ModConfigDirectory", "ModUserConfigDirectory", "PluginConfigDirectory", "MiscConfigDirectory" })
                Assert.StartsWith(_root, document.RootElement.GetProperty(name).GetString());
            Assert.False(document.RootElement.TryGetProperty("UsePortableMode", out _));
        }
    }

    [Fact]
    public async Task RuntimeMetadataSerializationFailurePreservesExistingFile()
    {
        var config = new ModConfig { ModId = "owned", PluginData = new() { ["bad"] = new ThrowingData() } };
        var path = Path.Combine(_root, "existing.json"); File.WriteAllText(path, "preserve");
        Assert.ThrowsAny<Exception>(() => IConfig<ModConfig>.ToPath(config, path));
        Assert.Equal("preserve", File.ReadAllText(path));
        await Assert.ThrowsAnyAsync<Exception>(() => IConfig<ModConfig>.ToPathAsync(config, path));
        Assert.Equal("preserve", File.ReadAllText(path)); Assert.Single(Directory.GetFiles(_root));
    }

    public class RuntimeData
    {
        [JsonPropertyName("renamed")] public string Name { get; set; } = "";
        public int[] Values { get; set; } = Array.Empty<int>();
    }
    public class ThrowingData { public string Value => throw new InvalidOperationException("owned getter failure"); }
    [JsonConverter(typeof(ConvertedDataConverter))]
    public class ConvertedData { }
    public class ConvertedDataConverter : JsonConverter<ConvertedData>
    {
        public override ConvertedData Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new();
        public override void Write(Utf8JsonWriter writer, ConvertedData value, JsonSerializerOptions options) => writer.WriteStringValue("converted custom runtime value");
    }
}
