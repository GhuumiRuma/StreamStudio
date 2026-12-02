using System.Text.Json;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Common;

/// <summary>
/// How the app reads one field of an answer or a file when it's missing, null, of another type, blank or a fraction. The
/// readers differ on purpose, so each is checked through the code that relies on it.
/// </summary>
public sealed class JsonFieldReadingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "StreamStudioCoreTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    // Text: a string as it is, a number or true/false as its JSON, nothing for null. Whole numbers only for colours,
    // rounded and clamped numbers for sizes, true or false only for the outline. Anything but an object reads as nothing.
    [Theory]
    [InlineData("""{"text":"Hi","font":{"face":"Comic Sans","size":12.6},"color":4278190335,"outline":true,"outline_size":3.5,"outline_color":4278255360}""", "Hi", "Comic Sans", 13, "#FF0000", true, 4, "#00FF00")]
    [InlineData("""{"text":12,"font":{"face":null,"size":"40"},"color":"red","outline":"yes","outline_size":null,"outline_color":1.5}""", "12", "Arial", 256, "#FFFFFF", false, 2, "#000000")]
    [InlineData("""{"text":true,"font":{"size":1e300},"color":-1,"outline":false,"outline_size":2.5}""", "true", "Arial", int.MaxValue, "#FFFFFF", false, 2, "#000000")]
    [InlineData("""{"text":null,"font":[1]}""", "", "Arial", 256, "#FFFFFF", false, 2, "#000000")]
    [InlineData("""[1,2]""", "", "Arial", 256, "#FFFFFF", false, 2, "#000000")]
    public void A_text_style_reads_text_rounded_sizes_whole_colours_and_true_or_false(string json, string text, string face, int size, string color, bool outline, int outlineSize, string outlineColor) =>
        Assert.Equal(new ObsTextStyle(text, face, size, color, outline, outlineSize, outlineColor), ObsSources.ReadTextStyle(Json(json)));

    [Fact]
    public void A_transform_reads_finite_numbers_and_falls_back_for_anything_else()
    {
        var transform = ObsTransform.FromJson(Json("""{"positionX":12.5,"positionY":"7","rotation":null,"scaleX":true,"alignment":5.7,"cropLeft":2.9,"cropToBounds":"yes"}"""));

        Assert.Equal((12.5, 0d, 0d, 1d, 1d, 5, ObsTransform.BoundsNone, 2, (bool?)null), (transform.PositionX, transform.PositionY, transform.Rotation, transform.ScaleX, transform.ScaleY, transform.Alignment, transform.BoundsType, transform.CropLeft, transform.CropToBounds));
    }

    [Fact]
    public void Video_settings_round_their_numbers_and_count_anything_else_as_none()
    {
        Assert.Equal(new ObsVideoSettings(1920, 1080, 0, 0, 30, 1), ObsVideoSettings.FromJson(Json("""{"baseWidth":1919.6,"baseHeight":1080,"outputWidth":"1280","outputHeight":null,"fpsNumerator":29.97,"fpsDenominator":1}""")));
        Assert.Null(ObsVideoSettings.FromJson(Json("""{"baseWidth":"1920","baseHeight":1080}""")));
    }

    // String: only a string counts; anything else is none.
    [Fact]
    public void What_OBS_says_it_is_reads_only_strings()
    {
        var capabilities = ObsCapabilities.FromGetVersion(Json("""{"obsVersion":30,"obsWebSocketVersion":"5.2.3","rpcVersion":1,"availableRequests":["GetVersion",7],"supportedImageFormats":["png",null]}"""));

        Assert.Null(capabilities.ObsVersion);
        Assert.Equal("5.2.3", capabilities.WebSocketVersion);
        Assert.Equal(["GetVersion"], capabilities.AvailableRequests);
        Assert.Equal(["png"], capabilities.SupportedImageFormats);
    }

    [Fact]
    public void A_rename_needs_both_names_as_text()
    {
        Assert.Null(HotkeyRenames.FromEvent(new ObsEvent("SceneNameChanged", Json("""{"oldSceneName":5,"sceneName":"New"}"""))));
        Assert.Equal(new HotkeyRename(HotkeyRenameKind.Source, "Cam", "Camera"), HotkeyRenames.FromEvent(new ObsEvent("InputNameChanged", Json("""{"oldInputName":"Cam","inputName":"Camera"}"""))));
    }

    // IsTrue: only JSON true counts.
    [Fact]
    public void The_engines_chat_boxes_need_text_names_and_count_only_true_as_yes()
    {
        var report = TikTokChatGuard.ReadReport(Json("""{"chatBoxes":[{"sceneName":"Scene","sourceName":"Chat","visible":"true","shownOnTikTok":true},{"sceneName":1,"sourceName":"Chat"},{"sceneName":"Scene","sourceName":null}]}"""));

        Assert.Equal([new ChatBoxInScene("Scene", "Chat", false, true)], report.ChatBoxes);
    }

    [Fact]
    public void What_the_engine_says_when_it_starts_reads_text_true_and_counts()
    {
        var info = EngineStartInfo.Parse(Json("""
            {"obsVersion":32,"videoEncoder":null,"nvencAvailable":"true",
             "collection":{"createdDefault":true,"scenes":[1,2,3],"inputs":"4","fromBackup":7,
                           "unsupported":[{"source":"Cam","kind":"vst_filter","filter":5},{"source":" ","kind":""}]},
             "modules":[{"name":"win-capture","loaded":"true","detail":3},{"name":9}],
             "gameCapture":{"loaded":true,"filesReady":1,"vulkanReady":false}}
            """));

        Assert.Equal(("unknown", (string?)null, false, true, (string?)null, 3, 4), (info.ObsVersion, info.VideoEncoder, info.NvencAvailable, info.CreatedDefaultCollection, info.RestoredFromBackup, info.SceneCount, info.InputCount));
        Assert.Equal([new EngineModuleInfo("win-capture", false, null)], info.Modules);
        Assert.Equal([new EngineUnsupportedItem("Cam", "vst_filter", null)], info.Unsupported);
        Assert.Equal(new EngineGameCaptureInfo(true, false, false), info.GameCapture);
    }

    // NonBlankString: text with something other than spaces in it, else none.
    [Fact]
    public void Headphones_skip_blank_ids_and_use_the_id_for_a_blank_name()
    {
        var choice = EngineHeadphones.Parse(
            Json("""{"devices":[{"id":"  ","name":"Blank"},{"id":"usb-1","name":"   "},{"id":"usb-2","name":"Headset"},{"id":5,"name":"Number"}]}"""),
            Json("""{"deviceId":"usb-9","deviceName":" "}"""));

        Assert.Equal([(HeadphonesChoice.DefaultName, HeadphonesChoice.DefaultId), ("usb-1", "usb-1"), ("Headset", "usb-2")], choice.Devices.Select(d => (d.Name, d.Value)));
        Assert.Equal(("usb-9", "usb-9"), (choice.CurrentId, choice.CurrentName));
    }

    // StringOrEmpty and Int32: "" and 0 instead of nothing; only whole numbers that fit count.
    [Fact]
    public void Property_forms_effects_and_list_items_read_blank_text_and_whole_numbers()
    {
        var form = ObsPropertyForm.FromJson(Json("""{"sourceName":null,"filterName":"","kind":5,"properties":[{"name":7,"label":"Size","type":"int","suffix":3,"pathType":"file","slider":"true","password":true,"min":1.5,"max":"9"}]}"""));
        var field = Assert.Single(form.Properties);
        var effect = ObsSourceFilterInfo.FromJson(Json("""{"filterName":7,"filterKind":"color_filter_v2","filterEnabled":"no","filterIndex":2.0}"""));
        var item = ObsPropertyListItem.FromJson(Json("""{"name":null,"value":3,"enabled":"no"}"""));

        Assert.Equal(("", (string?)null, ""), (form.SourceName, form.FilterName, form.Kind));
        Assert.Equal(("", "Size", "int", (string?)null, "file", false, true, (double?)1.5, (double?)null), (field.Name, field.Label, field.Type, field.Suffix, field.PathType, field.Slider, field.Password, field.Min, field.Max));
        Assert.Equal(("", "color_filter_v2", true, 0), (effect.Name, effect.Kind, effect.Enabled, effect.Index));
        Assert.Equal(2, ObsSourceFilterInfo.FromJson(Json("""{"filterIndex":2}""")).Index);
        Assert.Equal(("", "3", true), (item.Name, item.Value.GetRawText(), item.Enabled));
    }

    [Fact]
    public void Twitch_events_read_only_text_names_and_only_true_as_yes()
    {
        Assert.Equal(new AlertEvent(AlertKind.Follow, "fake_follower"), TwitchEventSubParser.ToAlert("channel.follow", Json("""{"user_name":5,"user_login":"fake_follower"}""")));
        Assert.NotNull(TwitchEventSubParser.ToAlert("channel.subscribe", Json("""{"user_name":"fake_sub","is_gift":"true","tier":"1000"}""")));
        Assert.Null(TwitchEventSubParser.ToAlert("channel.subscribe", Json("""{"user_name":"fake_sub","is_gift":true,"tier":"1000"}""")));
    }

    // Settings files: only a whole number that fits counts, so 1280.0 or "1280" makes the picture the default.
    [Theory]
    [InlineData("1280", 1280, 720)]
    [InlineData("1280.0", 1920, 1080)]
    [InlineData("\"1280\"", 1920, 1080)]
    [InlineData("4294968576", 1920, 1080)]
    public void The_engines_settings_file_counts_only_whole_numbers(string width, int expectedWidth, int expectedHeight)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "engine-settings.json");
        File.WriteAllText(path, """{"video":{"baseWidth":""" + width + ""","baseHeight":720,"outputWidth":1280,"outputHeight":720,"fpsNumerator":30,"fpsDenominator":1}}""");

        Assert.Equal((expectedWidth, expectedHeight), EngineSettingsFile.ReadCanvas(path));
    }

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
}
