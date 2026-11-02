using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Tests.Obs;

public sealed class ObsSourceFormsTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void ReadsTheFriendlyFieldsForEachKind()
    {
        var camera = ObsSources.ReadForm(ObsSourceKind.Camera, Json("""{"video_device_id":"cam-2","res_type":1,"resolution":"1280x720"}"""));
        Assert.Equal("cam-2", camera.Device);
        Assert.Equal("1280x720", camera.Resolution);

        var cameraOwnSize = ObsSources.ReadForm(ObsSourceKind.Camera, Json("""{"video_device_id":"cam-2","res_type":0,"resolution":"1280x720"}"""));
        Assert.Equal("", cameraOwnSize.Resolution);

        Assert.Equal("", ObsSources.ReadForm(ObsSourceKind.Game, Json("""{"capture_mode":"any_fullscreen","window":"x"}""")).Device);
        Assert.Equal("Game:UnityWndClass:game.exe", ObsSources.ReadForm(ObsSourceKind.Game, Json("""{"capture_mode":"window","window":"Game:UnityWndClass:game.exe"}""")).Device);
        Assert.Equal("1", ObsSources.ReadForm(ObsSourceKind.Screen, Json("""{"monitor":1}""")).Device);
        Assert.Equal("\\\\?\\DISPLAY#1", ObsSources.ReadForm(ObsSourceKind.Screen, Json("""{"monitor_id":"\\\\?\\DISPLAY#1"}""")).Device);

        var video = ObsSources.ReadForm(ObsSourceKind.Video, Json("""{"local_file":"C:\\v.mp4","looping":true}"""));
        Assert.Equal("C:\\v.mp4", video.FilePath);
        Assert.True(video.Loop);

        var page = ObsSources.ReadForm(ObsSourceKind.WebPage, Json("""{"url":"https://example.com","width":1920,"height":1080}"""));
        Assert.Equal(("https://example.com", 1920, 1080), (page.Url, page.Width, page.Height));

        var text = ObsSources.ReadForm(ObsSourceKind.Text, Json("""{"text":"Hi","font":{"face":"Impact","size":72,"style":"Bold","flags":1},"color":4278190335}"""));
        Assert.Equal("Hi", text.Text!.Text);
        Assert.Equal("Impact", text.Text.FontFace);
        Assert.Equal("#FF0000", text.Text.Color);
    }


    [Fact]
    public void DirectShowSettingsRoundTripEveryFriendlyKey()
    {
        var settings = Json("""{"video_device_id":"AVerMedia HD Capture GC573 1:pci","res_type":1,"resolution":"1920x1080","use_custom_audio_device":true,"audio_device_id":"Line In:audio","audio_output_mode":0,"frame_interval":166666,"video_format":5,"buffering":2,"deactivate_when_not_showing":false,"flip_vertically":true,"color_space":"709","color_range":"full"}""");
        var before = ObsSources.ReadForm(ObsSourceKind.Camera, settings);

        Assert.NotNull(before.DShow);
        Assert.True(before.DShow!.UseCustomAudioDevice);
        Assert.Equal("Line In:audio", before.DShow.AudioDeviceId);
        Assert.Equal(166666, before.DShow.FrameInterval);
        Assert.Equal(5, before.DShow.VideoFormat);
        Assert.Equal(2, before.DShow.Buffering);
        Assert.True(before.DShow.KeepRunningWhenHidden);
        Assert.True(before.DShow.FlipVertically);
        Assert.Equal("709", before.DShow.ColorSpace);
        Assert.Equal("full", before.DShow.ColorRange);

        var after = before with { DShow = before.DShow with { UseCustomAudioDevice = false, AudioDeviceId = "", FrameInterval = -1, VideoFormat = 0, Buffering = 1, KeepRunningWhenHidden = false, FlipVertically = false, ColorSpace = "default", ColorRange = "partial" } };
        var changes = ObsSources.FormChanges(before, after, settings);

        Assert.False(changes["use_custom_audio_device"]!.GetValue<bool>());
        Assert.Equal(0, changes["audio_output_mode"]!.GetValue<int>());
        Assert.Equal(-1L, changes["frame_interval"]!.GetValue<long>());
        Assert.Equal(0, changes["video_format"]!.GetValue<int>());
        Assert.Equal(1, changes["buffering"]!.GetValue<int>());
        Assert.True(changes["deactivate_when_not_showing"]!.GetValue<bool>());
        Assert.False(changes["flip_vertically"]!.GetValue<bool>());
        Assert.Equal("default", changes["color_space"]!.GetValue<string>());
        Assert.Equal("partial", changes["color_range"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("AVerMedia HD Capture GC573 1:pci", 2)]
    [InlineData("Depstech Webcam:usb", 0)]
    public void DirectShowDefaultsDependOnCaptureCards(string device, int buffering)
    {
        var form = ObsSources.ReadForm(ObsSourceKind.Camera, Json($$"""{"video_device_id":"{{device}}"}"""));
        Assert.Equal(buffering, form.DShow!.Buffering);
        Assert.False(form.DShow.UseCustomAudioDevice);
        Assert.Equal(-1, form.DShow.FrameInterval);
    }

    [Fact]
    public void UnchangedFormSendsNothing()
    {
        var settings = Json("""{"video_device_id":"cam-2","res_type":1,"resolution":"1280x720","frame_interval":333333}""");
        var form = ObsSources.ReadForm(ObsSourceKind.Camera, settings);

        Assert.Empty(ObsSources.FormChanges(form, form with { }, settings));
    }

    [Fact]
    public void PickingAnotherCameraAndItsOwnSizeSendsOnlyThose()
    {
        var settings = Json("""{"video_device_id":"old","res_type":1,"resolution":"1920x1080","frame_interval":333333}""");
        var before = ObsSources.ReadForm(ObsSourceKind.Camera, settings);

        var changes = ObsSources.FormChanges(before, before with { Device = "new", Resolution = "" }, settings);

        Assert.Equal("new", changes["video_device_id"]!.GetValue<string>());
        Assert.Equal(0, changes["res_type"]!.GetValue<int>());
        Assert.False(changes.ContainsKey("frame_interval"));
        Assert.False(changes.ContainsKey("resolution"));
    }

    [Fact]
    public void CameraSizeIsACustomResolution()
    {
        var settings = Json("""{"video_device_id":"cam","res_type":0}""");
        var before = ObsSources.ReadForm(ObsSourceKind.Camera, settings);

        var changes = ObsSources.FormChanges(before, before with { Resolution = "1280x720" }, settings);

        Assert.Equal(1, changes["res_type"]!.GetValue<int>());
        Assert.Equal("1280x720", changes["resolution"]!.GetValue<string>());
    }

    [Fact]
    public void GameDeviceSwitchesCaptureModeAndLeavesHotkeyModeAloneWhenUntouched()
    {
        var hotkey = Json("""{"capture_mode":"hotkey","window":""}""");
        var form = ObsSources.ReadForm(ObsSourceKind.Game, hotkey);
        Assert.Empty(ObsSources.FormChanges(form, form, hotkey));

        var picked = ObsSources.FormChanges(form, form with { Device = "Game:Cls:game.exe" }, hotkey);
        Assert.Equal("window", picked["capture_mode"]!.GetValue<string>());
        Assert.Equal("Game:Cls:game.exe", picked["window"]!.GetValue<string>());

        var windowed = Json("""{"capture_mode":"window","window":"Game:Cls:game.exe"}""");
        var any = ObsSources.FormChanges(ObsSources.ReadForm(ObsSourceKind.Game, windowed), ObsSources.ReadForm(ObsSourceKind.Game, windowed) with { Device = "" }, windowed);
        Assert.Equal("any_fullscreen", any["capture_mode"]!.GetValue<string>());
        Assert.False(any.ContainsKey("window"));
    }


    [Fact]
    public void NewCameraSettingsIncludeSoundPictureAndCaptureCardDefaults()
    {
        var capture = ObsSources.InitialSettings(new ObsNewSource(ObsNewSourceType.Camera, "Card", DeviceValue: "AVerMedia HD Capture GC573 1:pci"), 1920, 1080, null);
        Assert.False(capture.ContainsKey("use_custom_audio_device"));
        Assert.False(capture.ContainsKey("buffering"));

        var webcam = ObsSources.InitialSettings(new ObsNewSource(ObsNewSourceType.Camera, "Cam", DeviceValue: "Depstech Webcam:usb"), 1920, 1080, null);
        Assert.False(webcam.ContainsKey("use_custom_audio_device"));
        Assert.False(webcam.ContainsKey("buffering"));

        var custom = ObsSources.InitialSettings(new ObsNewSource(ObsNewSourceType.Camera, "Cam", DeviceValue: "Depstech Webcam:usb", CameraResolution: "1280x720", DShow: new ObsDShowSettings(true, "Line In:audio", 333333, 7, 1, true, true, "601", "partial")), 1920, 1080, null);
        Assert.Equal(1, custom["res_type"]!.GetValue<int>());
        Assert.Equal("1280x720", custom["resolution"]!.GetValue<string>());
        Assert.True(custom["use_custom_audio_device"]!.GetValue<bool>());
        Assert.Equal("Line In:audio", custom["audio_device_id"]!.GetValue<string>());
        Assert.Equal(0, custom["audio_output_mode"]!.GetValue<int>());
        Assert.Equal(333333L, custom["frame_interval"]!.GetValue<long>());
        Assert.Equal(7, custom["video_format"]!.GetValue<int>());
        Assert.Equal(1, custom["buffering"]!.GetValue<int>());
        Assert.False(custom["deactivate_when_not_showing"]!.GetValue<bool>());
        Assert.True(custom["flip_vertically"]!.GetValue<bool>());
        Assert.Equal("601", custom["color_space"]!.GetValue<string>());
        Assert.Equal("partial", custom["color_range"]!.GetValue<string>());
    }

    [Fact]
    public void DeviceKeepsTheSettingTypeAndMicrophonesFallBackToDefault()
    {
        var oldScreen = ObsSources.DeviceSettings(ObsSourceKind.Screen, Json("""{"monitor":0}"""), "2");
        Assert.Equal(2L, oldScreen["monitor"]!.GetValue<long>());

        var newScreen = ObsSources.DeviceSettings(ObsSourceKind.Screen, Json("""{"monitor_id":"DUMMY"}"""), "\\\\?\\DISPLAY#2");
        Assert.Equal("\\\\?\\DISPLAY#2", newScreen["monitor_id"]!.GetValue<string>());

        Assert.Equal("default", ObsSources.DeviceSettings(ObsSourceKind.Microphone, Json("""{"device_id":"x"}"""), "")["device_id"]!.GetValue<string>());
        Assert.Throws<ArgumentOutOfRangeException>(() => ObsSources.DeviceSettings(ObsSourceKind.Picture, Json("{}"), "x"));
    }

    [Fact]
    public void TextChangesKeepTheFontStyleAndOnlySendChangedParts()
    {
        var settings = Json("""{"text":"Hi","font":{"face":"Arial","size":72,"style":"Bold Italic","flags":3},"color":4294967295,"outline":true,"outline_size":4,"outline_color":4278190080}""");
        var before = ObsSources.ReadForm(ObsSourceKind.Text, settings);

        var bigger = ObsSources.FormChanges(before, before with { Text = before.Text! with { FontSize = 120 } }, settings);
        Assert.Equal("font", Assert.Single(bigger).Key);
        Assert.Equal(120, bigger["font"]!["size"]!.GetValue<int>());
        Assert.Equal("Bold Italic", bigger["font"]!["style"]!.GetValue<string>());
        Assert.Equal(3, bigger["font"]!["flags"]!.GetValue<int>());

        var words = ObsSources.FormChanges(before, before with { Text = before.Text! with { Text = "Back soon", Color = "#ff0000" } }, settings);
        Assert.Equal("Back soon", words["text"]!.GetValue<string>());
        Assert.Equal(ObsSources.HexToObsColor("#FF0000"), words["color"]!.GetValue<long>());
        Assert.False(words.ContainsKey("outline_size"));
        Assert.False(words.ContainsKey("font"));
    }

    [Fact]
    public void WebPageAndVideoChanges()
    {
        var page = Json("""{"url":"https://a.example","width":800,"height":600}""");
        var pageForm = ObsSources.ReadForm(ObsSourceKind.WebPage, page);
        var pageChanges = ObsSources.FormChanges(pageForm, pageForm with { Url = "https://b.example", Width = 99999 }, page);
        Assert.Equal("https://b.example", pageChanges["url"]!.GetValue<string>());
        Assert.Equal(7680, pageChanges["width"]!.GetValue<int>());
        Assert.False(pageChanges.ContainsKey("height"));

        var video = Json("""{"local_file":"a.mp4","is_local_file":true,"looping":false}""");
        var videoForm = ObsSources.ReadForm(ObsSourceKind.Video, video);
        var videoChanges = ObsSources.FormChanges(videoForm, videoForm with { Loop = true }, video);
        Assert.Equal("looping", Assert.Single(videoChanges).Key);
    }

    [Fact]
    public void NewAddressReplacesAWebPageFile()
    {
        var page = Json("""{"url":"","is_local_file":true,"local_file":"C:\\alerts.html","width":800,"height":600}""");
        var form = ObsSources.ReadForm(ObsSourceKind.WebPage, page);

        var changes = ObsSources.FormChanges(form, form with { Url = "https://alerts.example/" }, page);

        Assert.Equal("https://alerts.example/", changes["url"]!.GetValue<string>());
        Assert.False(changes["is_local_file"]!.GetValue<bool>());
        Assert.True(ObsSources.UndoSettings(page, changes)["is_local_file"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("example.com/alerts", "https://example.com/alerts")]
    [InlineData("  https://www.soundalerts.com/widget/abc?x=1  ", "https://www.soundalerts.com/widget/abc?x=1")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("localhost:8080/overlay", "http://localhost:8080/overlay")]
    [InlineData("127.0.0.1:17400", "http://127.0.0.1:17400/")]
    [InlineData("https://localhost/x", "https://localhost/x")]
    [InlineData("", null)]
    [InlineData("hello", null)]
    [InlineData("ftp://example.com", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("file:///C:/page.html", null)]
    public void WebAddressAcceptsOnlyWebPages(string typed, string? expected) => Assert.Equal(expected, ObsSources.WebAddress(typed));

    [Fact]
    public void UndoRestoresTheOldValuesOfChangedKeys()
    {
        var settings = Json("""{"text":"Hi","font":{"face":"Arial","size":72},"outline":false}""");
        var changes = new JsonObject { ["text"] = "Bye", ["font"] = new JsonObject { ["face"] = "Impact", ["size"] = 90 }, ["new_key"] = 1 };

        var undo = ObsSources.UndoSettings(settings, changes);

        Assert.Equal("Hi", undo["text"]!.GetValue<string>());
        Assert.Equal("Arial", undo["font"]!["face"]!.GetValue<string>());
        Assert.False(undo.ContainsKey("new_key"));
        Assert.False(undo.ContainsKey("outline"));
    }

    [Theory]
    [InlineData(ObsSourceKind.Camera, ObsNewSourceType.Camera)]
    [InlineData(ObsSourceKind.Microphone, ObsNewSourceType.Microphone)]
    [InlineData(ObsSourceKind.Overlay, ObsNewSourceType.Overlay)]
    [InlineData(ObsSourceKind.Color, null)]
    [InlineData(ObsSourceKind.Scene, null)]
    public void TypeForMatchesTheWizard(ObsSourceKind kind, ObsNewSourceType? expected) => Assert.Equal(expected, ObsSources.TypeFor(kind));

    [Fact]
    public void PickableChoicesDropOBSsPlaceholderForAMissingDevice()
    {
        // OBS adds the saved camera it can't find as a nameless, disabled first entry.
        var items = new[]
        {
            new ObsListItem("Old Cam:\\\\?\\usb#old", "Old Cam:\\\\?\\usb#old", false),
            new ObsListItem("HD Webcam", "HD Webcam:\\\\?\\usb#new", true),
            new ObsListItem("Nothing", "", true),
        };

        var choice = Assert.Single(ObsSources.PickableChoices(items));

        Assert.Equal("HD Webcam", choice.Name);
    }

    [Theory]
    [InlineData("1920x1080", null)]
    [InlineData("1920X1080", null)]
    [InlineData("", null)]
    [InlineData("640x360", 0)]
    public void CameraSizeFallsBackOnlyWhenTheNewCameraCantDoIt(string resolution, int? expectedResType)
    {
        var sizes = new[] { new ObsListItem("1920x1080", "1920x1080", true), new ObsListItem("1280x720", "1280x720", true) };

        var fallback = ObsSources.CameraSizeFallback(resolution, sizes);

        Assert.Equal(expectedResType, fallback?["res_type"]?.GetValue<int>());
    }

    [Fact]
    public void CameraSizeIsLeftAloneWhenTheSizesAreUnknown() => Assert.Null(ObsSources.CameraSizeFallback("1280x720", []));

    [Theory]
    [InlineData("HD Webcam:usb1", false)]
    [InlineData("Lost:usb9", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    public void ACameraIsMissingUnlessOBSCanSeeThatExactDevice(string? device, bool missing)
    {
        var cameras = new[] { new ObsListItem("HD Webcam", "HD Webcam:usb1", true), new ObsListItem("Lost:usb9", "Lost:usb9", false) };
        Assert.Equal(missing, ObsSources.IsCameraMissing(device, cameras));
    }

    [Fact]
    public void TheOnlyFreeRealCameraIsSuggestedForALostCamera()
    {
        var cameras = new[]
        {
            new ObsListItem("Lost camera", "lost:id", false),
            new ObsListItem("OBS Virtual Camera", "OBS Virtual Camera:", true),
            new ObsListItem("HD Webcam", "HD Webcam:usb1", true),
        };

        Assert.Equal("HD Webcam:usb1", ObsSources.SuggestCamera(cameras, new Dictionary<string, string>(), "Camera"));
    }

    [Fact]
    public void NoCameraIsSuggestedWhenThereIsNoSingleObviousOne()
    {
        var two = new[] { new ObsListItem("HD Webcam", "HD Webcam:usb1", true), new ObsListItem("Capture card", "Capture card:pci", true) };
        Assert.Null(ObsSources.SuggestCamera(two, new Dictionary<string, string>(), "Camera"));

        var usedElsewhere = new[] { new ObsListItem("HD Webcam", "HD Webcam:usb1", true) };
        Assert.Null(ObsSources.SuggestCamera(usedElsewhere, new Dictionary<string, string> { ["HD Webcam:usb1"] = "Face cam" }, "Camera"));
        Assert.Equal("HD Webcam:usb1", ObsSources.SuggestCamera(usedElsewhere, new Dictionary<string, string> { ["HD Webcam:usb1"] = "Camera" }, "Camera"));

        Assert.Null(ObsSources.SuggestCamera([], new Dictionary<string, string>(), "Camera"));
    }

    [Theory]
    [InlineData("dshow_input", true)]
    [InlineData("text_gdiplus_v2", true)]
    [InlineData("browser_source", true)]
    [InlineData("wasapi_process_output_capture", true)]
    [InlineData("text_ft2_source_v2", false)]
    [InlineData("vlc_source", false)]
    [InlineData("av_capture_input", false)]
    [InlineData("color_source_v3", false)]
    [InlineData(null, false)]
    public void FriendlyFormsOnlyCoverTheKindsTheWizardAdds(string? inputKind, bool expected) => Assert.Equal(expected, ObsSources.HasFriendlyForm(inputKind));

    [Fact]
    public void CameraSizesAreListedBiggestFirstAndOnce()
    {
        var sizes = new[]
        {
            new ObsListItem("640x480", "640x480", true),
            new ObsListItem("1920x1080", "1920x1080", true),
            new ObsListItem("1280x720", "1280x720", true),
            new ObsListItem("1920x1080", "1920x1080", true),
            new ObsListItem("odd", "odd", true),
        };

        Assert.Equal(["1920x1080", "1280x720", "640x480", "odd"], ObsSources.CameraSizes(sizes).Select(s => s.Value));
    }
}
