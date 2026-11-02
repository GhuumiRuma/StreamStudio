using System.Text.Json;
using StreamStudio.Core.Engine;

namespace StreamStudio.Core.Tests.Engine;

public sealed class EngineStartInfoTests
{
    [Fact]
    public void ReadsEverythingTheEngineReports()
    {
        var info = Parse("""
            {
              "obsVersion": "32.2.2",
              "videoEncoder": "jim_nvenc",
              "nvencAvailable": true,
              "collection": { "createdDefault": true, "fromBackup": "scenes-20250102-030405.json", "scenes": 2, "inputs": 5 },
              "notices": ["Camera not found: pick your camera.", "", 5, null, "Sound Alerts couldn't load."],
              "modules": [
                { "name": "obs-ffmpeg", "loaded": true },
                { "name": "obs-nvenc", "loaded": "yes", "detail": "No NVIDIA graphics card." },
                { "name": "win-dshow", "loaded": false, "detail": 42 },
                { "loaded": true },
                { "name": 7, "loaded": true },
                "obs-x264"
              ]
            }
            """);

        Assert.Equal("32.2.2", info.ObsVersion);
        Assert.Equal("jim_nvenc", info.VideoEncoder);
        Assert.True(info.NvencAvailable);
        Assert.True(info.CreatedDefaultCollection);
        Assert.Equal("scenes-20250102-030405.json", info.RestoredFromBackup);
        Assert.Equal(2, info.SceneCount);
        Assert.Equal(5, info.InputCount);
        Assert.Equal(["Camera not found: pick your camera.", "Sound Alerts couldn't load."], info.Notices);
        Assert.Equal(
            [
                new EngineModuleInfo("obs-ffmpeg", true, null),
                new EngineModuleInfo("obs-nvenc", false, "No NVIDIA graphics card."),
                new EngineModuleInfo("win-dshow", false, null),
            ],
            info.Modules);
    }

    [Fact]
    public void AnEmptyAnswerGivesSafeDefaults()
    {
        var info = Parse("{}");

        Assert.Equal("unknown", info.ObsVersion);
        Assert.Null(info.VideoEncoder);
        Assert.False(info.NvencAvailable);
        Assert.False(info.CreatedDefaultCollection);
        Assert.Null(info.RestoredFromBackup);
        Assert.Equal(0, info.SceneCount);
        Assert.Equal(0, info.InputCount);
        Assert.Empty(info.Notices);
        Assert.Empty(info.Modules);
    }

    [Theory]
    [InlineData("4", 4)]
    [InlineData("[1, 2, 3]", 3)]
    [InlineData("\"12\"", 12)]
    [InlineData("3.5", 0)]
    [InlineData("\"many\"", 0)]
    [InlineData("null", 0)]
    [InlineData("99999999999", 0)]
    [InlineData("true", 0)]
    [InlineData("{}", 0)]
    public void CountsAcceptNumbersListsAndNumericText(string value, int expected)
    {
        var info = Parse($$"""{ "collection": { "scenes": {{value}}, "inputs": {{value}} } }""");

        Assert.Equal(expected, info.SceneCount);
        Assert.Equal(expected, info.InputCount);
    }

    [Fact]
    public void IgnoresValuesOfTheWrongKind()
    {
        var info = Parse("""
            {
              "obsVersion": 32,
              "videoEncoder": ["jim_nvenc"],
              "nvencAvailable": "true",
              "collection": { "createdDefault": 1, "fromBackup": false },
              "notices": "Camera not found",
              "modules": { "name": "obs-ffmpeg", "loaded": true }
            }
            """);

        Assert.Equal("unknown", info.ObsVersion);
        Assert.Null(info.VideoEncoder);
        Assert.False(info.NvencAvailable);
        Assert.False(info.CreatedDefaultCollection);
        Assert.Null(info.RestoredFromBackup);
        Assert.Empty(info.Notices);
        Assert.Empty(info.Modules);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"scenes.json\"")]
    [InlineData("null")]
    [InlineData("true")]
    public void ACollectionThatIsntAnObjectIsIgnored(string collection)
    {
        var info = Parse($$"""{ "obsVersion": "32.2.2", "collection": {{collection}} }""");

        Assert.Equal("32.2.2", info.ObsVersion);
        Assert.False(info.CreatedDefaultCollection);
        Assert.Null(info.RestoredFromBackup);
        Assert.Equal(0, info.SceneCount);
        Assert.Equal(0, info.InputCount);
    }

    [Fact]
    public void ReadsTheSourcesThatNeedAPluginItDoesntLoad()
    {
        var info = Parse("""
            {
              "collection": {
                "unsupported": [
                  { "source": "Visualizer", "kind": "spectralizer_source" },
                  { "source": "Mic", "kind": "vst_filter", "filter": "Voice" },
                  { "source": "", "kind": "ndi_source" },
                  { "source": "No kind" },
                  { "source": 4, "kind": "ndi_source" },
                  "ndi_source",
                  null
                ]
              }
            }
            """);

        Assert.Equal(
            [
                new EngineUnsupportedItem("Visualizer", "spectralizer_source", null),
                new EngineUnsupportedItem("Mic", "vst_filter", "Voice"),
            ],
            info.Unsupported);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "collection": { "unsupported": "ndi_source" } }""")]
    [InlineData("""{ "collection": [], "unsupported": [{ "source": "A", "kind": "ndi_source" }] }""")]
    public void NothingUnsupportedUnlessTheCollectionListsIt(string json)
    {
        Assert.Empty(Parse(json).Unsupported);
    }

    [Fact]
    public void ReadsHowGameCaptureIsSetUp()
    {
        var info = Parse("""
            { "gameCapture": { "loaded": true, "filesReady": true, "vulkanReady": false, "armed64": true, "sharedFolder64": "keep" } }
            """);

        Assert.Equal(new EngineGameCaptureInfo(true, true, false), info.GameCapture);
    }

    [Theory]
    [InlineData("{}", null)]
    [InlineData("""{ "gameCapture": null }""", null)]
    [InlineData("""{ "gameCapture": true }""", null)]
    [InlineData("""{ "gameCapture": {} }""", "False False False")]
    [InlineData("""{ "gameCapture": { "loaded": "yes", "filesReady": 1, "vulkanReady": true } }""", "False False True")]
    [InlineData("""{ "gameCapture": { "loaded": false, "filesReady": false, "problem": "locked" } }""", "False False False")]
    public void GameCaptureIsOnlyTrueWhenTheEngineSaysSo(string json, string? expected)
    {
        var game = Parse(json).GameCapture;

        Assert.Equal(expected, game is null ? null : $"{game.Loaded} {game.FilesReady} {game.VulkanReady}");
    }

    private static EngineStartInfo Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return EngineStartInfo.Parse(document.RootElement.Clone());
    }
}
