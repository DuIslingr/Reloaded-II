using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;
using Lookup = Reloaded.Mod.Interfaces.Utilities.Extensions;

namespace Reloaded.Mod.Loader.IO.Tests;

public class PluginDataLookupTests
{
    private static Dictionary<string, object> Parsed(string json) => new() { ["key"] = JsonSerializer.Deserialize<JsonElement>(json) };

    [Theory]
    [InlineData("\"hello\"", "hello")]
    [InlineData("\"quote \\\" newline \\n é\"", "quote \" newline \n é")]
    [InlineData("\"null\"", "null")]
    [InlineData("\"\"", "")]
    public void StringsUseTheirJsonRepresentation(string json, string expected)
    {
        Assert.True(Lookup.TryGetValue<string>(Parsed(json), "key", out var result)); Assert.Equal(expected, result);
    }

    [Fact]
    public void JsonNullReturnsTrueWithNullForNullableTypes()
    {
        var data = Parsed("null");
        Assert.True(Lookup.TryGetValue<string?>(data, "key", out var text)); Assert.Null(text);
        Assert.True(Lookup.TryGetValue<Metadata?>(data, "key", out var item)); Assert.Null(item);
        Assert.True(Lookup.TryGetValue<int?>(data, "key", out var number)); Assert.Null(number);
        Assert.Throws<JsonException>(() => Lookup.TryGetValue<int>(data, "key", out _));
    }

    [Fact]
    public void ParsedObjectsArraysNumbersAndBooleansRetainTypedValues()
    {
        Assert.True(Lookup.TryGetValue<Metadata>(Parsed("{\"version\":\"1.0.0\",\"Values\":[1,2,3]}"), "key", out var item));
        Assert.Equal("1.0.0", item.Version); Assert.Equal(new[] { 1, 2, 3 }, item.Values);
        Assert.True(Lookup.TryGetValue<bool>(Parsed("true"), "key", out var flag)); Assert.True(flag);
        Assert.True(Lookup.TryGetValue<decimal>(Parsed("12.50"), "key", out var number)); Assert.Equal(12.5m, number);
        Assert.True(Lookup.TryGetValue<string[]>(Parsed("[\"a\",\"b\"]"), "key", out var array)); Assert.Equal(new[] { "a", "b" }, array);
    }

    [Fact]
    public void MissingAndAlreadyTypedValuesPreserveExistingContracts()
    {
        Assert.False(Lookup.TryGetValue<Metadata>(new(), "key", out var missing)); Assert.Null(missing);
        var item = new Metadata(); var data = new Dictionary<string, object> { ["key"] = item };
        Assert.True(Lookup.TryGetValue<Metadata>(data, "key", out var existing)); Assert.Same(item, existing);
        Assert.Throws<Exception>(() => Lookup.TryGetValue<int>(data, "key", out _));
    }

    public class Metadata
    {
        [JsonPropertyName("version")] public string Version { get; set; } = "";
        public int[] Values { get; set; } = Array.Empty<int>();
    }
}
