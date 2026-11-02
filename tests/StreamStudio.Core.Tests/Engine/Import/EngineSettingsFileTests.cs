using System.Globalization;
using System.Text.Json.Nodes;
using StreamStudio.Core.Engine.Import;

namespace StreamStudio.Core.Tests.Engine.Import;

/// <summary>Writing the copied picture and quality into the built-in engine's settings file.</summary>
public sealed class EngineSettingsFileTests : IDisposable
{
    private static readonly ObsImportVideo Hers = new(1920, 1080, 1280, 720, 30, 1);
    private static readonly ObsImportQuality HerQuality = new(2500, 160, "nvenc");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-engine-tests", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("\"text\"")]
    public void StartsANewFileWhenThereIsNoneToKeep(string? existing)
    {
        var root = Parse(EngineSettingsFile.Merge(existing, Hers, HerQuality));

        Assert.Equal(1, root["version"]?.GetValue<int>());
        Assert.Equal(1920, root["video"]?["baseWidth"]?.GetValue<int>());
        Assert.Equal(1080, root["video"]?["baseHeight"]?.GetValue<int>());
        Assert.Equal(1280, root["video"]?["outputWidth"]?.GetValue<int>());
        Assert.Equal(720, root["video"]?["outputHeight"]?.GetValue<int>());
        Assert.Equal(30, root["video"]?["fpsNumerator"]?.GetValue<int>());
        Assert.Equal(1, root["video"]?["fpsDenominator"]?.GetValue<int>());
        Assert.Equal("Simple", root["profile"]?["Output"]?["Mode"]?.GetValue<string>());
        Assert.Equal("2500", root["profile"]?["SimpleOutput"]?["VBitrate"]?.GetValue<string>());
        Assert.Equal("160", root["profile"]?["SimpleOutput"]?["ABitrate"]?.GetValue<string>());
        Assert.Equal("nvenc", root["profile"]?["SimpleOutput"]?["StreamEncoder"]?.GetValue<string>());
    }

    [Fact]
    public void KeepsEverythingElseInTheFile()
    {
        const string Existing = """
            {
              "version": 1,
              "video": { "baseWidth": 2560, "baseHeight": 1440, "outputWidth": 1920, "outputHeight": 1080, "fpsNumerator": 60, "fpsDenominator": 1 },
              "monitoring": { "id": "headphones-id", "name": "Headphones" },
              "studioMode": true,
              "profile": {
                "Output": { "Mode": "Advanced", "Other": "kept" },
                "AdvOut": { "Encoder": "obs_x264" },
                "SimpleOutput": { "Preset": "veryfast" }
              }
            }
            """;

        var root = Parse(EngineSettingsFile.Merge(Existing, Hers, HerQuality));

        Assert.Equal("headphones-id", root["monitoring"]?["id"]?.GetValue<string>());
        Assert.True(root["studioMode"]?.GetValue<bool>());
        Assert.Equal("kept", root["profile"]?["Output"]?["Other"]?.GetValue<string>());
        Assert.Equal("Simple", root["profile"]?["Output"]?["Mode"]?.GetValue<string>());
        Assert.Equal("obs_x264", root["profile"]?["AdvOut"]?["Encoder"]?.GetValue<string>());
        Assert.Equal("veryfast", root["profile"]?["SimpleOutput"]?["Preset"]?.GetValue<string>());
        Assert.Equal("2500", root["profile"]?["SimpleOutput"]?["VBitrate"]?.GetValue<string>());
        Assert.Equal(1280, root["video"]?["outputWidth"]?.GetValue<int>());
        Assert.Equal(30, root["video"]?["fpsNumerator"]?.GetValue<int>());
    }

    [Fact]
    public void ReplacesValuesWhateverTheirCase()
    {
        const string Existing = """
            { "version": 1, "profile": { "simpleoutput": { "vbitrate": "9000", "VBITRATE": "8000", "streamencoder": "x264" }, "SIMPLEOUTPUT": { "VBitrate": "7000" } } }
            """;

        var profile = Parse(EngineSettingsFile.Merge(Existing, null, HerQuality))["profile"]!.AsObject();

        var bitrates = profile
            .Where(p => string.Equals(p.Key, "SimpleOutput", StringComparison.OrdinalIgnoreCase))
            .SelectMany(p => p.Value!.AsObject())
            .Where(p => string.Equals(p.Key, "VBitrate", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Value!.GetValue<string>())
            .ToList();
        Assert.Equal(["2500"], bitrates);
        Assert.Equal("nvenc", profile["simpleoutput"]?["StreamEncoder"]?.GetValue<string>());
        Assert.Null(profile["simpleoutput"]?["streamencoder"]);
    }

    [Fact]
    public void WithoutAnEncoderTheEngineChoosesItself()
    {
        const string Existing = """{ "version": 1, "profile": { "SimpleOutput": { "StreamEncoder": "x264" } } }""";

        var simple = Parse(EngineSettingsFile.Merge(Existing, null, HerQuality with { Encoder = null }))["profile"]?["SimpleOutput"]?.AsObject();

        Assert.NotNull(simple);
        Assert.False(simple.ContainsKey("StreamEncoder"));
        Assert.Equal("2500", simple["VBitrate"]?.GetValue<string>());
    }

    [Fact]
    public void WithoutPictureOrQualityNothingChanges()
    {
        const string Existing = """
            { "version": 1, "video": { "baseWidth": 2560, "baseHeight": 1440, "outputWidth": 1920, "outputHeight": 1080, "fpsNumerator": 60, "fpsDenominator": 1 }, "profile": { "Output": { "Mode": "Advanced" } } }
            """;

        var root = Parse(EngineSettingsFile.Merge(Existing, null, null));

        Assert.True(JsonNode.DeepEquals(Parse(Existing), root));
    }

    [Fact]
    public void ReadsTheCanvasTheEngineDrawsAt()
    {
        var path = Path.Combine(_root, "engine-settings.json");
        Directory.CreateDirectory(_root);
        File.WriteAllText(path, """{ "version": 1, "video": { "baseWidth": 2560, "baseHeight": 1440, "outputWidth": 1920, "outputHeight": 1080, "fpsNumerator": 60, "fpsDenominator": 1 } }""");

        Assert.Equal((2560, 1440), EngineSettingsFile.ReadCanvas(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("""{ "version": 1 }""")]
    [InlineData("""{ "video": { "baseWidth": 2560, "baseHeight": 1440, "outputWidth": 1920, "outputHeight": 1080, "fpsNumerator": 60 } }""")]
    [InlineData("""{ "video": { "baseWidth": 5000, "baseHeight": 1440, "outputWidth": 1920, "outputHeight": 1080, "fpsNumerator": 60, "fpsDenominator": 1 } }""")]
    [InlineData("""{ "video": { "baseWidth": "2560", "baseHeight": 1440, "outputWidth": 1920, "outputHeight": 1080, "fpsNumerator": 60, "fpsDenominator": 1 } }""")]
    [InlineData("""{ "video": { "baseWidth": 2560.5, "baseHeight": 1440, "outputWidth": 1920, "outputHeight": 1080, "fpsNumerator": 60, "fpsDenominator": 1 } }""")]
    [InlineData("""{ "video": { "baseWidth": 2560, "baseHeight": 1440, "outputWidth": 1920, "outputHeight": 1080, "fpsNumerator": 60, "fpsDenominator": 0 } }""")]
    public void WithoutAWholeValidPictureTheCanvasIsTheEnginesDefault(string? text)
    {
        var path = Path.Combine(_root, "engine-settings.json");
        if (text is not null)
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(path, text);
        }

        Assert.Equal((1920, 1080), EngineSettingsFile.DefaultCanvas);
        Assert.Equal(EngineSettingsFile.DefaultCanvas, EngineSettingsFile.ReadCanvas(path));
    }

    [Fact]
    public void WritesTheWholeFileOrNothing()
    {
        var path = Path.Combine(_root, "engine", "engine-settings.json");

        EngineSettingsFile.WriteAtomically(path, "first");
        EngineSettingsFile.WriteAtomically(path, "second");

        Assert.Equal("second", File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
}
