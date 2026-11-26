using System.Text.Json;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsSourcesTests
{
    [Fact]
    public void MapsKindsAndChoosesNewestVersionedKind()
    {
        Assert.Equal("text_gdiplus", ObsSources.Unversioned("text_gdiplus_v3"));
        Assert.Equal("text_gdiplus_v3", ObsSources.ResolveKind("text_gdiplus", ["text_gdiplus_v2", "text_gdiplus_v3"]));
        Assert.Equal("text_gdiplus_v2", ObsSources.ResolveKind("text_gdiplus", []));
        Assert.Equal(ObsSourceKind.Overlay, ObsSources.KindOf("browser_source", "Stream Studio Overlay", "Stream Studio Overlay"));
        Assert.Equal(ObsSourceKind.WebPage, ObsSources.KindOf("browser_source", "Browser", "Stream Studio Overlay"));
        Assert.Equal("Camera", ObsSources.FriendlyKind(ObsSourceKind.Camera));
    }

    [Fact]
    public void DefaultsNamesPlacementAndNameValidationAreFriendly()
    {
        Assert.Equal("Camera", ObsSources.DefaultName(ObsNewSourceType.Camera));
        Assert.Equal(ObsLayoutPreset.CameraSmallBottomRight, ObsSources.DefaultPlacement(ObsNewSourceType.Camera));
        Assert.Equal(ObsLayoutPreset.Fit, ObsSources.DefaultPlacement(ObsNewSourceType.Screen));
        Assert.True(ObsSources.DefaultAddToAllScenes(ObsNewSourceType.Microphone));
        Assert.Equal("Camera 3", ObsSources.UniqueName(" Camera ", ["Camera", "Camera 2"]));
        Assert.Equal("Give it a name.", ObsSources.NameProblem(" ", []));
        Assert.Null(ObsSources.NameProblem("Camera", ["Camera"], "Camera"));
    }

    [Fact]
    public void Names_are_numbered_up_to_9999_and_then_made_unique_at_random()
    {
        var taken = new List<string> { "Camera" };
        for (var number = 2; number < 9_999; number++) taken.Add("Camera " + number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("Camera 9999", ObsSources.UniqueName("Camera", taken));
        Assert.Equal("Source", ObsSources.UniqueName("  ", ["camera"]));
        Assert.Equal("camera", ObsSources.UniqueName("camera", ["Camera"]));

        taken.Add("Camera 9999");
        var name = ObsSources.UniqueName("Camera", taken);

        Assert.StartsWith("Camera ", name, StringComparison.Ordinal);
        Assert.True(Guid.TryParseExact(name["Camera ".Length..], "N", out _), name);
    }

    [Fact]
    public void InitialSettingsAndTextColorsRoundTrip()
    {
        var overlay = ObsSources.InitialSettings(new ObsNewSource(ObsNewSourceType.Overlay, "Overlay"), 1920, 1080, "http://overlay");
        Assert.Equal("http://overlay", overlay["url"]!.GetValue<string>());
        Assert.True(overlay["reroute_audio"]!.GetValue<bool>());

        var game = ObsSources.InitialSettings(new ObsNewSource(ObsNewSourceType.Game, "Game"), 1920, 1080, null);
        Assert.Equal("any_fullscreen", game["capture_mode"]!.GetValue<string>());

        var style = new ObsTextStyle("Hi", "Arial", 48, "#123456", true, 3, "#ABCDEF");
        var settings = ObsSources.TextSettings(style);
        using var document = JsonDocument.Parse(settings.ToJsonString());
        var read = ObsSources.ReadTextStyle(document.RootElement);
        Assert.Equal(style.Text, read.Text);
        Assert.Equal("#123456", ObsSources.ObsColorToHex(ObsSources.HexToObsColor("#123456")));
        Assert.Equal("#AABBCC", ObsSources.ObsColorToHex(ObsSources.HexToObsColor("#ABC")));
    }

    [Theory]
    [InlineData(ObsNewSourceType.Microphone, "device_id", "")]
    [InlineData(ObsNewSourceType.DesktopAudio, "device_id", "")]
    [InlineData(ObsNewSourceType.Camera, "video_device_id", "")]
    [InlineData(ObsNewSourceType.Game, "capture_mode", "window")]
    [InlineData(ObsNewSourceType.AppAudio, "window", "")]
    public void DraftSettingsNeverOpenADeviceOrHookAGame(ObsNewSourceType type, string key, string expected)
    {
        var draft = ObsSources.DraftSettings(type);

        Assert.Equal(expected, draft[key]!.GetValue<string>());
        Assert.False(draft.ContainsKey("capture_mode") && draft["capture_mode"]!.GetValue<string>() == "any_fullscreen");
    }
}
