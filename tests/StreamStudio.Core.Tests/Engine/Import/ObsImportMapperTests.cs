using System.Text.Json.Nodes;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.Secrets;

namespace StreamStudio.Core.Tests.Engine.Import;

public sealed class ObsImportMapperTests
{
    private const string OverlayUrl = "http://127.0.0.1:17645/overlay?token=current";
    private const string OverlayName = "Stream Studio Overlay";

    private const string HerProfile = """
        [General]
        Name=Untitled

        [Output]
        Mode=Simple

        [SimpleOutput]
        VBitrate=2500
        StreamEncoder=nvenc
        ABitrate=160

        [Video]
        BaseCX=1920
        BaseCY=1080
        OutputCX=1280
        OutputCY=720
        FPSType=0
        FPSCommon=30

        [Audio]
        SampleRate=48000
        ChannelSetup=Stereo
        """;

    // --- The collection ----------------------------------------------------------------------------------------

    [Fact]
    public void ASetupLikeHersComesAcrossWithNothingToMention()
    {
        var collection = Collection(
            [
                Scene("Just Chatting"),
                Scene("Browser"),
                Source("Sound Alerts", "browser_source", new JsonObject { ["url"] = "https://alerts.example.com/widget/abc" }),
                Source("Video Capture Device 2", "dshow_input", new JsonObject { ["video_device_id"] = "Fake Camera:\\\\?\\usb#fake-camera" }),
                Source("Window Capture", "window_capture", new JsonObject { ["window"] = "Fake page - Browser:Chrome_WidgetWin_1:browser.exe" }),
                Source(OverlayName, "browser_source", new JsonObject { ["url"] = "http://127.0.0.1:17645/overlay?token=old" }),
            ],
            desktopAudio: Source("Desktop Audio", "wasapi_output_capture", new JsonObject { ["device_id"] = "default" }),
            mic: Source("Mic/Aux", "wasapi_input_capture", new JsonObject { ["device_id"] = "default" }),
            withOverlay: false);
        collection["current_transition"] = "Fade";
        collection["transitions"] = new JsonArray();
        collection["modules"] = new JsonObject
        {
            ["scripts-tool"] = new JsonArray(),
            ["output-timer"] = new JsonObject { ["streamTimerHours"] = 0, ["autoStartStreamTimer"] = false },
            ["auto-scene-switcher"] = new JsonObject { ["active"] = false, ["switches"] = new JsonArray() },
            ["captions"] = new JsonObject { ["enabled"] = false },
        };

        var plan = Map(collection, HerProfile);

        Assert.Empty(plan.Notes);
        Assert.Equal("Untitled", plan.CollectionName);
        Assert.Equal(2, plan.Scenes);
        Assert.Equal(6, plan.Sources);
        Assert.Equal(new ObsImportVideo(1920, 1080, 1280, 720, 30, 1), plan.Video);
        Assert.Equal(new ObsImportQuality(2500, 160, "nvenc"), plan.Quality);
        Assert.Equal([new ObsImportDevice("Video Capture Device 2", ObsImportDeviceKind.Camera, "Fake Camera:\\\\?\\usb#fake-camera")], plan.Devices);
        Assert.Equal(OverlayUrl, SettingsOf(plan, OverlayName)["url"]!.GetValue<string>());
        Assert.Equal("https://alerts.example.com/widget/abc", SettingsOf(plan, "Sound Alerts")["url"]!.GetValue<string>());
    }

    [Fact]
    public void HerOwnFileIsNeverChanged()
    {
        var collection = Collection([Source("Game", "game_capture", new JsonObject { ["capture_mode"] = "any_fullscreen" })]);
        var before = collection.ToJsonString();

        var plan = Map(collection, HerProfile);

        Assert.Equal(before, collection.ToJsonString());
        Assert.NotSame(collection, plan.Collection);
        Assert.Equal("game_capture", plan.Collection["sources"]![0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public void CountsScenesAndSourcesButNotGroups()
    {
        var collection = Collection(
            [Scene("One"), Scene("Two"), Source("Color", "color_source_v3"), Source("Text", "text_gdiplus_v3")],
            desktopAudio: Source("Desktop Audio", "wasapi_output_capture"),
            mic: Source("Mic/Aux", "wasapi_input_capture"),
            withOverlay: false);
        collection["groups"] = new JsonArray(Source("Group", "group"));

        var plan = Map(collection, HerProfile);

        Assert.Equal((2, 4), ObsImportMapper.Count(collection));
        Assert.Equal(2, plan.Scenes);
        Assert.Equal(4, plan.Sources);
    }

    [Fact]
    public void KeepsOnlyFiltersLoadedByTheBuiltInEngine()
    {
        var source = Source("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "Fake Camera:\\\\?\\usb#fake" });
        source["filters"] = new JsonArray(
            Filter("Mask", "mask_filter_v2"),
            Filter("Luma", "luma_key_filter"),
            Filter("Color key", "color_key_filter_v2"),
            Filter("Unknown", "unknown_filter"));
        var collection = Collection([source]);

        var plan = Map(collection, HerProfile);

        var filters = (JsonArray)plan.Collection["sources"]![0]!["filters"]!;
        Assert.Equal(["mask_filter_v2", "luma_key_filter", "color_key_filter_v2"], filters.OfType<JsonObject>().Select(f => f["id"]!.GetValue<string>()).ToArray());
        var note = Assert.Single(plan.Notes, n => n.Text.Contains("Unknown", StringComparison.Ordinal));
        Assert.DoesNotContain("://", note.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void CaptureCardMissingBufferingMeansAutoAndGetsTurnedOff()
    {
        var collection = Collection([Source("Capture Card", "dshow_input", new JsonObject { ["video_device_id"] = "AVerMedia GC573:\\\\?\\usb#fake" })]);

        var plan = Map(collection, HerProfile);

        Assert.Equal(2, SettingsOf(plan, "Capture Card")["buffering"]!.GetValue<int>());
        Assert.Contains(plan.Notes, n => n.Text.Contains("Turned off buffering", StringComparison.Ordinal));
    }

    [Fact]
    public void CaptureCardExplicitBufferingOnStaysOn()
    {
        var collection = Collection([Source("Capture Card", "dshow_input", new JsonObject { ["video_device_id"] = "AVerMedia GC573:\\\\?\\usb#fake", ["buffering"] = 1 })]);

        var plan = Map(collection, HerProfile);

        Assert.Equal(1, SettingsOf(plan, "Capture Card")["buffering"]!.GetValue<int>());
        Assert.DoesNotContain(plan.Notes, n => n.Text.Contains("Turned off buffering", StringComparison.Ordinal));
    }

    // --- Game capture --------------------------------------------------------------------------------------------

    [Fact]
    public void AGameCaptureOfOneWindowStaysAGameCaptureOfThatWindow()
    {
        var collection = Collection([Source("Game", "game_capture", new JsonObject
        {
            ["capture_mode"] = "window",
            ["window"] = "Fake Game:UnityWndClass:fakegame.exe",
            ["priority"] = 2,
            ["capture_cursor"] = false,
            ["anti_cheat_hook"] = true,
        })]);

        var plan = Map(collection, HerProfile);

        var source = (JsonObject)plan.Collection["sources"]![0]!;
        Assert.Equal("game_capture", source["id"]!.GetValue<string>());
        Assert.Equal("game_capture", source["versioned_id"]!.GetValue<string>());
        Assert.Equal(
            """{"capture_mode":"window","window":"Fake Game:UnityWndClass:fakegame.exe","priority":2,"capture_cursor":false,"anti_cheat_hook":true}""",
            source["settings"]!.ToJsonString());
        Assert.Empty(plan.Notes);
    }

    [Theory]
    [InlineData("any_fullscreen")]
    [InlineData("hotkey")]
    public void AGameCaptureOfAnyGameStaysGameCapture(string mode)
    {
        var collection = Collection([Source("Game", "game_capture", new JsonObject { ["capture_mode"] = mode, ["window"] = "Old:Class:old.exe" })]);

        var plan = Map(collection, HerProfile);

        var source = (JsonObject)plan.Collection["sources"]![0]!;
        Assert.Equal("game_capture", source["id"]!.GetValue<string>());
        Assert.Equal(mode == "hotkey" ? "any_fullscreen" : "any_fullscreen", source["settings"]!["capture_mode"]!.GetValue<string>());
        if (mode == "hotkey")
        {
            var note = Assert.Single(plan.Notes);
            Assert.Equal(ObsImportNoteKind.Changed, note.Kind);
            Assert.Contains("any full-screen game", note.Text, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(plan.Notes);
        }
    }

    // --- The overlay -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("http://localhost:17645/overlay?token=old")]
    [InlineData("http://127.0.0.1:17645/overlay/")]
    public void TheOverlayIsFoundByItsAddressEvenWhenRenamed(string url)
    {
        var collection = Collection([Source("My overlay", "browser_source", new JsonObject { ["url"] = url, ["width"] = 1920 })], withOverlay: false);

        var plan = Map(collection, HerProfile);

        var settings = SettingsOf(plan, "My overlay");
        Assert.Equal(OverlayUrl, settings["url"]!.GetValue<string>());
        Assert.False(settings["is_local_file"]!.GetValue<bool>());
        Assert.Equal(1920, settings["width"]!.GetValue<int>());
        Assert.Empty(plan.Notes);
    }

    [Theory]
    [InlineData("http://127.0.0.1:9999/overlay")]
    [InlineData("http://192.168.1.20:17645/overlay")]
    [InlineData("http://127.0.0.1:17645/other")]
    public void OtherPagesAreNotMistakenForTheOverlay(string url)
    {
        var collection = Collection([Source("Page", "browser_source", new JsonObject { ["url"] = url })], withOverlay: false);

        var plan = Map(collection, HerProfile);

        Assert.Equal(url, SettingsOf(plan, "Page")["url"]!.GetValue<string>());
        var note = Assert.Single(plan.Notes);
        Assert.Equal(new ObsImportNote(ObsImportNoteKind.Action, "Stream Studio's overlay wasn't in your OBS scenes. Studio can add it for you."), note);
    }

    [Fact]
    public void TheOverlayWithoutSettingsGetsTheAddress()
    {
        var collection = Collection([new JsonObject { ["name"] = OverlayName, ["id"] = "browser_source" }], withOverlay: false);

        var plan = Map(collection, HerProfile);

        Assert.Equal(OverlayUrl, SettingsOf(plan, OverlayName)["url"]!.GetValue<string>());
    }

    [Fact]
    public void EveryStreamlabsWidgetKeepsItsSettingsAndItsAddressIsHiddenWhenSaved()
    {
        var widgets = StreamlabsWidgetFixtures.All;
        var collection = Collection(widgets.Select((widget, i) => Source("Widget " + i, "browser_source", new JsonObject
        {
            ["url"] = widget.Url,
            ["width"] = 600,
            ["height"] = 400,
            ["css"] = "body { background-color: rgba(0, 0, 0, 0); }",
            ["shutdown"] = true,
            ["restart_when_active"] = true,
            ["reroute_audio"] = true,
        })));

        var plan = Map(collection, HerProfile);

        for (var i = 0; i < widgets.Length; i++)
        {
            var settings = SettingsOf(plan, "Widget " + i);
            Assert.Equal(widgets[i].Url, settings["url"]!.GetValue<string>());
            Assert.Equal(600, settings["width"]!.GetValue<int>());
            Assert.Equal(400, settings["height"]!.GetValue<int>());
            Assert.Equal("body { background-color: rgba(0, 0, 0, 0); }", settings["css"]!.GetValue<string>());
            Assert.True(settings["shutdown"]!.GetValue<bool>());
            Assert.True(settings["restart_when_active"]!.GetValue<bool>());
            Assert.True(settings["reroute_audio"]!.GetValue<bool>());
        }

        Assert.All(plan.Notes, note =>
        {
            Assert.DoesNotContain(StreamlabsWidgetFixtures.FakeToken, note.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("https://", note.Text, StringComparison.OrdinalIgnoreCase);
        });

        var saved = WebAddressSecrets.ProtectCollection((JsonObject)plan.Collection.DeepClone());
        var savedText = saved.ToJsonString();
        Assert.DoesNotContain(StreamlabsWidgetFixtures.FakeToken, savedText, StringComparison.Ordinal);
        Assert.DoesNotContain("streamlabs.com", savedText, StringComparison.OrdinalIgnoreCase);
        for (var i = 0; i < widgets.Length; i++)
        {
            var savedSettings = ObsImportMapper.AllSources(saved).Single(s => s["name"]!.GetValue<string>() == "Widget " + i)["settings"]!;
            Assert.Equal(widgets[i].Label, savedSettings["ss_url_label"]!.GetValue<string>());
            Assert.Equal(string.Empty, savedSettings["url"]!.GetValue<string>());
        }
    }

    // --- Files -------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> FileSources => new()
    {
        { "image_source", """{"file":"C:\\Users\\someone\\Pictures\\logo.png"}""", "a picture" },
        { "ffmpeg_source", """{"local_file":"C:\\Users\\someone\\Videos\\intro.mp4"}""", "a video" },
        { "ffmpeg_source", """{"is_local_file":true,"local_file":"C:/Users/someone/Videos/intro.mp4"}""", "a video" },
        { "browser_source", """{"is_local_file":true,"local_file":"C:\\Users\\someone\\page.html"}""", "a web page" },
        { "text_gdiplus_v3", """{"read_from_file":true,"file":"C:\\Users\\someone\\now-playing.txt"}""", "a text file" },
        { "text_ft2_source_v2", """{"from_file":true,"text_file":"C:\\Users\\someone\\now-playing.txt"}""", "a text file" },
    };

    [Theory]
    [MemberData(nameof(FileSources))]
    public void AFileThatIsntOnThisPcIsNamedByItsFileNameOnly(string kind, string settings, string what)
    {
        var collection = Collection([Source("Thing", Unversioned(kind), JsonNode.Parse(settings)!.AsObject())]);

        var plan = Map(collection, HerProfile, pathExists: _ => false);

        var note = Assert.Single(plan.Notes, n => n.Kind == ObsImportNoteKind.Action && n.Text.StartsWith("“Thing”", StringComparison.Ordinal));
        Assert.Contains($"shows {what} that isn't on this PC", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(":\\", note.Text, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(FileSources))]
    public void AFileThatIsOnThisPcIsNotMentioned(string kind, string settings, string what)
    {
        _ = what;
        var collection = Collection([Source("Thing", Unversioned(kind), JsonNode.Parse(settings)!.AsObject())]);

        var plan = Map(collection, HerProfile, pathExists: _ => true);

        Assert.DoesNotContain(plan.Notes, n => n.Text.StartsWith("“Thing”", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ffmpeg_source", """{"is_local_file":false,"input":"rtmp://example.com/live"}""")]
    [InlineData("browser_source", """{"url":"https://example.com","local_file":"C:\\missing.html"}""")]
    [InlineData("text_gdiplus", """{"read_from_file":false,"file":"C:\\missing.txt","text":"Hi"}""")]
    [InlineData("text_ft2_source", """{"from_file":false,"text_file":"C:\\missing.txt"}""")]
    [InlineData("image_source", """{"file":""}""")]
    public void FilesASourceDoesntShowAreNotChecked(string kind, string settings)
    {
        var collection = Collection([Source("Thing", kind, JsonNode.Parse(settings)!.AsObject())]);

        var plan = Map(collection, HerProfile, pathExists: _ => false);

        Assert.DoesNotContain(plan.Notes, n => n.Text.StartsWith("“Thing”", StringComparison.Ordinal));
    }

    [Fact]
    public void ASlideshowListsEachMissingPictureOnce()
    {
        var collection = Collection([Source("Slides", "slideshow", new JsonObject
        {
            ["files"] = new JsonArray(
                new JsonObject { ["value"] = "C:\\Pics\\one.png" },
                new JsonObject { ["value"] = "C:\\Pics\\two.png" },
                new JsonObject { ["value"] = "C:\\Pics\\one.png" },
                new JsonObject { ["value"] = "C:\\Pics\\here.png" }),
        })]);

        var plan = Map(collection, HerProfile, pathExists: path => path.EndsWith("here.png", StringComparison.Ordinal));

        var note = Assert.Single(plan.Notes, n => n.Text.StartsWith("“Slides”", StringComparison.Ordinal));
        Assert.Equal("“Slides” shows pictures that aren't on this PC any more (one.png, two.png). Pick them again in Studio.", note.Text);
    }

    // --- Files on other computers ------------------------------------------------------------------------------

    [Theory]
    [InlineData("""\\evil.example\share\logo.png""")]
    [InlineData("//evil.example/share/logo.png")]
    [InlineData("""\\?\UNC\evil.example\share\logo.png""")]
    [InlineData("""\\.\pipe\logo.png""")]
    [InlineData("""  \\evil.example\share\logo.png""")]
    [InlineData("file://evil.example/share/logo.png")]
    [InlineData("FILE:////evil.example/share/logo.png")]
    [InlineData("""file:\\evil.example\share\logo.png""")]
    [InlineData("file:/\t/evil.example/share/logo.png")]
    public void SomethingOnAnotherComputerIsRecognised(string value) =>
        Assert.True(ObsImportMapper.IsNetworkPath(value));

    [Theory]
    [InlineData("")]
    [InlineData("""C:\Users\someone\logo.png""")]
    [InlineData("D:/clips/intro.mp4")]
    [InlineData("""Pictures\logo.png""")]
    [InlineData("""\Users\someone\logo.png""")]
    [InlineData("file:///C:/Users/someone/page.html")]
    [InlineData("https://example.com/logo.png")]
    [InlineData("rtmp://example.com/live")]
    public void SomethingOnThisPcOrTheWebIsNotMistakenForAnotherComputer(string value) =>
        Assert.False(ObsImportMapper.IsNetworkPath(value));

    public static TheoryData<string, string, string, string> NetworkFileSources => new()
    {
        { "image_source", """{"file":"\\\\evil.example\\share\\logo.png"}""", "file", "a picture" },
        { "ffmpeg_source", """{"local_file":"//evil.example/share/intro.mp4"}""", "local_file", "a video" },
        { "ffmpeg_source", """{"is_local_file":false,"input":"file://evil.example/share/intro.mp4"}""", "input", "a video" },
        { "browser_source", """{"is_local_file":true,"local_file":"\\\\?\\UNC\\evil.example\\share\\page.html"}""", "local_file", "a web page" },
        { "browser_source", """{"url":"file://evil.example/share/page.html"}""", "url", "a web page" },
        { "text_gdiplus_v3", """{"read_from_file":true,"file":"\\\\evil.example\\share\\now-playing.txt"}""", "file", "a text file" },
        { "text_ft2_source_v2", """{"from_file":true,"text_file":"\\\\evil.example\\share\\now-playing.txt"}""", "text_file", "a text file" },
    };

    [Theory]
    [MemberData(nameof(NetworkFileSources))]
    public void AFileOnAnotherComputerIsNeverLookedUpAndIsLeftEmpty(string kind, string settings, string key, string what)
    {
        var collection = Collection([Source("Thing", Unversioned(kind), JsonNode.Parse(settings)!.AsObject())]);
        var looked = new List<string>();

        var plan = Map(collection, HerProfile, pathExists: path =>
        {
            looked.Add(path);
            return true;
        });

        Assert.Empty(looked);
        Assert.Equal(string.Empty, SettingsOf(plan, "Thing")[key]!.GetValue<string>());
        var note = Assert.Single(plan.Notes, n => n.Kind == ObsImportNoteKind.Action && n.Text.StartsWith("“Thing”", StringComparison.Ordinal));
        Assert.Contains($"shows {what} from another computer", note.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", note.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("image_source", """{"file":"C:\\Users\\someone\\logo.png"}""", "file")]
    [InlineData("browser_source", """{"is_local_file":true,"local_file":"C:\\Users\\someone\\page.html"}""", "local_file")]
    [InlineData("browser_source", """{"url":"file:///C:/Users/someone/page.html"}""", "url")]
    [InlineData("browser_source", """{"url":"https://example.com/alerts"}""", "url")]
    [InlineData("ffmpeg_source", """{"is_local_file":false,"input":"rtmp://example.com/live"}""", "input")]
    public void FilesOnThisPcAndWebAddressesAreLeftAsTheyAre(string kind, string settings, string key)
    {
        var original = JsonNode.Parse(settings)!.AsObject();
        var collection = Collection([Source("Thing", kind, (JsonObject)original.DeepClone())]);

        var plan = Map(collection, HerProfile, pathExists: _ => true);

        Assert.Equal(original[key]!.GetValue<string>(), SettingsOf(plan, "Thing")[key]!.GetValue<string>());
        Assert.DoesNotContain(plan.Notes, n => n.Text.StartsWith("“Thing”", StringComparison.Ordinal));
    }

    [Fact]
    public void ASlideshowDropsPicturesFromOtherComputersAndKeepsTheRest()
    {
        var collection = Collection([Source("Slides", "slideshow", new JsonObject
        {
            ["files"] = new JsonArray(
                new JsonObject { ["value"] = "C:\\Pics\\one.png" },
                new JsonObject { ["value"] = "\\\\evil.example\\share\\two.png" },
                new JsonObject { ["value"] = "//evil.example/share/three.png" },
                new JsonObject { ["value"] = "C:\\Pics\\four.png" }),
        })]);
        var looked = new List<string>();

        var plan = Map(collection, HerProfile, pathExists: path =>
        {
            looked.Add(path);
            return true;
        });

        string[] onThisPc = ["C:\\Pics\\one.png", "C:\\Pics\\four.png"];
        Assert.Equal(onThisPc, looked.ToArray());
        var kept = ((JsonArray)SettingsOf(plan, "Slides")["files"]!).Select(f => f!["value"]!.GetValue<string>()).ToArray();
        Assert.Equal(onThisPc, kept);
        var note = Assert.Single(plan.Notes, n => n.Text.StartsWith("“Slides”", StringComparison.Ordinal));
        Assert.Equal("“Slides” shows pictures from other computers (two.png, three.png), so Stream Studio left them empty for safety. Pick them again in Studio if you trust them.", note.Text);
    }

    [Fact]
    public void AFilterPictureFromAnotherComputerIsLeftEmptyEvenOnAScene()
    {
        static JsonObject Masked(string picture)
        {
            var filter = Filter("Mask", "mask_filter_v2");
            filter["settings"] = new JsonObject { ["image_path"] = picture };
            return filter;
        }

        var scene = Scene("Main");
        scene["filters"] = new JsonArray(Masked("//evil.example/share/mask.png"));
        var remote = Source("Remote", "image_source");
        remote["filters"] = new JsonArray(Masked("\\\\evil.example\\share\\mask.png"));
        var local = Source("Local", "image_source");
        local["filters"] = new JsonArray(Masked("C:\\Masks\\mask.png"));

        var plan = Map(Collection([scene, remote, local]), HerProfile);

        string PictureOn(string name) => ObsImportMapper.AllSources(plan.Collection)
            .Single(s => s["name"]!.GetValue<string>() == name)["filters"]![0]!["settings"]!["image_path"]!.GetValue<string>();
        Assert.Equal(string.Empty, PictureOn("Main"));
        Assert.Equal(string.Empty, PictureOn("Remote"));
        Assert.Equal("C:\\Masks\\mask.png", PictureOn("Local"));
        Assert.Equal(2, plan.Notes.Count(n => n.Text.StartsWith("The “Mask” filter on", StringComparison.Ordinal)));
    }

    // --- Devices and push-to-talk ------------------------------------------------------------------------------

    [Fact]
    public void DevicesAreListedForCheckingExceptTheDefaultOnes()
    {
        var collection = Collection(
            [
                Source("Camera", "dshow_input", new JsonObject { ["video_device_id"] = "Fake Camera:fake-path" }),
                Source("No camera yet", "dshow_input", new JsonObject { ["video_device_id"] = "" }),
                Source("Headset mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "{fake-mic}" }),
                Source("Default mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "default" }),
            ],
            desktopAudio: Source("Desktop Audio", "wasapi_output_capture", new JsonObject { ["device_id"] = "{fake-speakers}" }),
            mic: Source("Mic/Aux", "wasapi_input_capture", new JsonObject { ["device_id"] = "Default" }));

        var plan = Map(collection, HerProfile);

        Assert.Equal(
            [
                new ObsImportDevice("Camera", ObsImportDeviceKind.Camera, "Fake Camera:fake-path"),
                new ObsImportDevice("Headset mic", ObsImportDeviceKind.Microphone, "{fake-mic}"),
                new ObsImportDevice("Desktop Audio", ObsImportDeviceKind.Speakers, "{fake-speakers}"),
            ],
            plan.Devices);
    }

    [Fact]
    public void PushToTalkAndPushToMuteAreTurnedOff()
    {
        var talking = Source("Mic/Aux", "wasapi_input_capture");
        talking["push-to-talk"] = true;
        talking["push-to-talk-delay"] = 0;
        var muting = Source("Second mic", "wasapi_input_capture");
        muting["push-to-mute"] = true;
        var collection = Collection([muting], mic: talking);

        var plan = Map(collection, HerProfile);

        Assert.False(plan.Collection["AuxAudioDevice1"]!["push-to-talk"]!.GetValue<bool>());
        Assert.False(plan.Collection["sources"]![0]!["push-to-mute"]!.GetValue<bool>());
        Assert.Equal(
            [
                new ObsImportNote(ObsImportNoteKind.Changed, "“Second mic” used push-to-mute, which only works in OBS. Mute it with its mute button or a hotkey instead."),
                new ObsImportNote(ObsImportNoteKind.Changed, "“Mic/Aux” used push-to-talk, which only works in OBS, so it's always on now. Mute it with its mute button or a hotkey instead."),
            ],
            plan.Notes.Where(n => n.Text.Contains("push-to", StringComparison.Ordinal)));
    }

    // --- Modules, transitions and hotkeys ----------------------------------------------------------------------

    [Fact]
    public void OBSToolsThatWereInUseAreMentioned()
    {
        var collection = Collection([]);
        collection["modules"] = new JsonObject
        {
            ["auto-scene-switcher"] = new JsonObject { ["active"] = true },
            ["scripts-tool"] = new JsonArray(
                new JsonObject { ["path"] = "C:/Users/someone/scripts/countdown.lua", ["settings"] = new JsonObject() },
                new JsonObject { ["path"] = "C:\\Users\\someone\\scripts\\clock.py" }),
            ["output-timer"] = new JsonObject { ["autoStartRecordTimer"] = true },
            ["captions"] = new JsonObject { ["enabled"] = true, ["source"] = "Mic/Aux" },
        };

        var plan = Map(collection, HerProfile);

        Assert.Equal(
            [
                "OBS's Automatic Scene Switcher doesn't come across. Switch scenes in Studio or with hotkeys.",
                "OBS's scripts (countdown.lua, clock.py) don't come across: Stream Studio doesn't run OBS scripts.",
                "OBS's Output Timer (stopping after a set time) doesn't come across.",
                "OBS's captions don't come across.",
            ],
            plan.Notes.Where(n => n.Kind == ObsImportNoteKind.NotImported).Select(n => n.Text));
    }

    [Theory]
    [InlineData("Fade", "[]", null)]
    [InlineData("Cut", "[]", null)]
    [InlineData(null, "[]", null)]
    [InlineData("Stinger", "[{\"name\":\"Stinger\",\"id\":\"obs_stinger_transition\"}]", "Scenes change with a fade instead of OBS's “Stinger” transition.")]
    [InlineData("Fade", "[{\"name\":\"Swipe\"},{\"name\":\"Swipe\"},{\"name\":\"Luma\"}]", "OBS's other transitions (“Swipe”, “Luma”) don't come across. Scenes change with a fade.")]
    [InlineData("Cut", "[{\"name\":\"Swipe\"}]", "OBS's other transitions (“Swipe”) don't come across. Scenes change with a cut.")]
    public void TransitionsOtherThanFadeAndCutAreMentioned(string? current, string transitions, string? expected)
    {
        var collection = Collection([]);
        if (current is not null)
        {
            collection["current_transition"] = current;
        }

        collection["transitions"] = JsonNode.Parse(transitions);

        var plan = Map(collection, HerProfile);

        var notes = plan.Notes.Where(n => n.Text.Contains("transition", StringComparison.Ordinal)).Select(n => n.Text);
        Assert.Equal(expected is null ? [] : [expected], notes);
    }

    [Fact]
    public void HotkeysGiveOneNote()
    {
        var muted = Source("Mic/Aux", "wasapi_input_capture");
        muted["hotkeys"] = new JsonObject { ["libobs.mute"] = new JsonArray(new JsonObject { ["key"] = "OBS_KEY_M" }), ["libobs.unmute"] = new JsonArray() };
        var scene = Scene("Main");
        scene["hotkeys"] = new JsonObject { ["OBSBasic.SelectScene"] = new JsonArray(new JsonObject { ["key"] = "OBS_KEY_F1" }) };
        var collection = Collection([scene], mic: muted);
        var profile = HerProfile + "\n[Hotkeys]\nOBSBasic.StartStreaming={\"bindings\":[{\"key\":\"OBS_KEY_F9\"}]}\n";

        var plan = Map(collection, profile);

        var note = Assert.Single(plan.Notes);
        Assert.Equal(ObsImportNoteKind.NotImported, note.Kind);
        Assert.StartsWith("Your OBS hotkeys don't come across.", note.Text, StringComparison.Ordinal);
        Assert.Contains("on the Shortcuts page", note.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void HotkeysWithNoKeysAreNotMentioned()
    {
        var source = Source("Mic/Aux", "wasapi_input_capture");
        source["hotkeys"] = new JsonObject { ["libobs.mute"] = new JsonArray(), ["libobs.unmute"] = new JsonArray() };
        var profile = HerProfile + "\n[Hotkeys]\nOBSBasic.StartStreaming={\"bindings\":[]}\nOBSBasic.Broken=not json\n";

        var plan = Map(Collection([], mic: source), profile);

        Assert.Empty(plan.Notes);
    }

    // --- Picture -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("BaseCX=1920\nBaseCY=1080\nOutputCX=1280\nOutputCY=720\nFPSType=0\nFPSCommon=30", 1920, 1080, 1280, 720, 30, 1)]
    [InlineData("BaseCX=1920\nBaseCY=1080\nOutputCX=1920\nOutputCY=1080\nFPSType=0\nFPSCommon=59.94", 1920, 1080, 1920, 1080, 60000, 1001)]
    [InlineData("BaseCX=1920\nBaseCY=1080\nOutputCX=1920\nOutputCY=1080\nFPSType=0\nFPSCommon=24 NTSC", 1920, 1080, 1920, 1080, 24000, 1001)]
    [InlineData("BaseCX=1920\nBaseCY=1080\nOutputCX=1920\nOutputCY=1080\nFPSType=1\nFPSInt=48", 1920, 1080, 1920, 1080, 48, 1)]
    [InlineData("BaseCX=1920\nBaseCY=1080\nOutputCX=1920\nOutputCY=1080\nFPSType=2\nFPSNum=30000\nFPSDen=1001", 1920, 1080, 1920, 1080, 30000, 1001)]
    [InlineData("BaseCX=1920\nBaseCY=1080\nOutputCX=1280\nOutputCY=720", 1920, 1080, 1280, 720, 30, 1)]
    [InlineData("BaseCX=1920\nBaseCY=1080", 1920, 1080, 1280, 720, 30, 1)]
    [InlineData("BaseCX=2560\nBaseCY=1440", 2560, 1440, 1280, 720, 30, 1)]
    [InlineData("BaseCX=3840\nBaseCY=2160", 3840, 2160, 1280, 720, 30, 1)]
    [InlineData("BaseCX=1366\nBaseCY=768", 1366, 768, 1092, 614, 30, 1)]
    [InlineData("BaseCX=1280\nBaseCY=720", 1280, 720, 1280, 720, 30, 1)]
    [InlineData("", 1920, 1080, 1280, 720, 30, 1)]
    public void ReadsThePictureLikeOBSDoes(string video, int baseWidth, int baseHeight, int outputWidth, int outputHeight, int fpsNumerator, int fpsDenominator)
    {
        var notes = new ObsImportMapper.NoteList();

        var picture = ObsImportMapper.ReadVideo(IniDocument.Parse("[Video]\n" + video), notes);

        Assert.Equal(new ObsImportVideo(baseWidth, baseHeight, outputWidth, outputHeight, fpsNumerator, fpsDenominator), picture);
        Assert.Empty(notes.Items);
    }

    [Theory]
    [InlineData("BaseCX=10000\nBaseCY=1080")]
    [InlineData("BaseCX=1920\nBaseCY=1080\nOutputCX=0\nOutputCY=720")]
    [InlineData("BaseCX=1920\nBaseCY=1080\nOutputCX=1280")]
    [InlineData("BaseCX=1920")]
    [InlineData("BaseCX=1920\nBaseCY=1080\nFPSType=1\nFPSInt=0")]
    [InlineData("BaseCX=1920\nBaseCY=1080\nFPSType=1\nFPSInt=500")]
    [InlineData("BaseCX=1920\nBaseCY=1080\nFPSType=2\nFPSNum=30000")]
    [InlineData("BaseCX=1920\nBaseCY=1080\nFPSType=2\nFPSNum=30\nFPSDen=0")]
    public void APictureThatDoesntWorkHereFallsBackToTheDefault(string video)
    {
        var notes = new ObsImportMapper.NoteList();

        var picture = ObsImportMapper.ReadVideo(IniDocument.Parse("[Video]\n" + video), notes);

        Assert.Null(picture);
        Assert.Equal(
            [new ObsImportNote(ObsImportNoteKind.Changed, "OBS's picture size or frame rate doesn't work here, so Stream Studio uses 1920×1080 at 30 fps.")],
            notes.Items);
    }

    [Fact]
    public void WithoutAProfileTheEnginesOwnPictureAndQualityStay()
    {
        var plan = Map(Collection([]), profile: null);

        Assert.Null(plan.Video);
        Assert.Null(plan.Quality);
        Assert.Equal(
            [new ObsImportNote(ObsImportNoteKind.Changed, "Stream Studio couldn't read OBS's picture settings, so it uses 1920×1080 at 30 fps.")],
            plan.Notes);
    }

    // --- Quality -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("nvenc", "nvenc", null)]
    [InlineData("x264", "x264", null)]
    [InlineData("x264_lowcpu", "x264", null)]
    [InlineData("nvenc_hevc", "nvenc", "Video is sent as H.264, what Twitch and TikTok expect (OBS used HEVC or AV1).")]
    [InlineData("nvenc_av1", "nvenc", "Video is sent as H.264, what Twitch and TikTok expect (OBS used HEVC or AV1).")]
    [InlineData("qsv", null, "OBS used Intel graphics to make the video. Stream Studio uses your NVIDIA graphics card when there is one, otherwise the processor.")]
    [InlineData("amd", null, "OBS used an AMD graphics card to make the video. Stream Studio uses your NVIDIA graphics card when there is one, otherwise the processor.")]
    [InlineData("apple_h264", null, "OBS used an encoder Stream Studio doesn't have to make the video. Stream Studio uses your NVIDIA graphics card when there is one, otherwise the processor.")]
    public void ReadsSimpleOutputsEncoder(string encoder, string? expected, string? note)
    {
        var notes = new ObsImportMapper.NoteList();

        var quality = ObsImportMapper.ReadQuality(IniDocument.Parse($"[Output]\nMode=Simple\n[SimpleOutput]\nVBitrate=6000\nABitrate=160\nStreamEncoder={encoder}"), null, notes);

        Assert.Equal(new ObsImportQuality(6000, 160, expected), quality);
        Assert.Equal(note is null ? [] : [note], notes.Items.Select(n => n.Text));
    }

    [Fact]
    public void SimpleOutputDefaultsLikeOBS()
    {
        var notes = new ObsImportMapper.NoteList();

        var quality = ObsImportMapper.ReadQuality(IniDocument.Parse("[General]\nName=New"), null, notes);

        Assert.Equal(new ObsImportQuality(2500, 160, "x264"), quality);
        Assert.Empty(notes.Items);
    }

    [Fact]
    public void ReadsAdvancedOutputsEncoderBitrateAndAudioTrack()
    {
        var notes = new ObsImportMapper.NoteList();
        var basic = IniDocument.Parse("[Output]\nMode=Advanced\n[AdvOut]\nEncoder=jim_nvenc\nTrackIndex=2\nTrack1Bitrate=160\nTrack2Bitrate=192\n[SimpleOutput]\nVBitrate=1000");
        var streamEncoder = new JsonObject { ["rate_control"] = "CBR", ["bitrate"] = 4500, ["keyint_sec"] = 8 };

        var quality = ObsImportMapper.ReadQuality(basic, streamEncoder, notes);

        Assert.Equal(new ObsImportQuality(4500, 160, "nvenc"), quality);
        Assert.Equal(["Sound is sent at 160 kbps (OBS used 192 kbps)."], notes.Items.Select(n => n.Text));
    }

    [Theory]
    [InlineData(null, 2500)]
    [InlineData("\"7000\"", 7000)]
    [InlineData("6000.0", 6000)]
    [InlineData("true", 2500)]
    public void AdvancedOutputReadsTheBitrateAsANumberOrText(string? bitrate, int expected)
    {
        var streamEncoder = bitrate is null ? null : new JsonObject { ["bitrate"] = JsonNode.Parse(bitrate) };

        var quality = ObsImportMapper.ReadQuality(IniDocument.Parse("[Output]\nMode=Advanced\n[AdvOut]\nEncoder=obs_x264"), streamEncoder, new ObsImportMapper.NoteList());

        Assert.Equal(new ObsImportQuality(expected, 160, "x264"), quality);
    }

    [Theory]
    [InlineData(100_000, 50_000)]
    [InlineData(200, 500)]
    public void ABitrateStreamStudioDoesntSupportIsBroughtIntoRange(int bitrate, int expected)
    {
        var notes = new ObsImportMapper.NoteList();

        var quality = ObsImportMapper.ReadQuality(IniDocument.Parse($"[SimpleOutput]\nVBitrate={bitrate}\nStreamEncoder=nvenc"), null, notes);

        Assert.Equal(expected, quality!.VideoBitrateKbps);
        Assert.Equal([$"Video is sent at {expected} kbps (OBS used {bitrate} kbps, which Stream Studio doesn't support)."], notes.Items.Select(n => n.Text));
    }

    [Fact]
    public void SoundSettingsOtherThan48kStereoAreMentioned()
    {
        var notes = new ObsImportMapper.NoteList();

        ObsImportMapper.ReadQuality(IniDocument.Parse("[SimpleOutput]\nABitrate=128\n[Audio]\nSampleRate=44100\nChannelSetup=5.1"), null, notes);

        Assert.Equal(
            ["Sound is sent at 160 kbps (OBS used 128 kbps).", "Sound runs at 48 kHz (OBS used 44.1 kHz).", "Sound is stereo (OBS used 5.1)."],
            notes.Items.Select(n => n.Text));
    }

    [Fact]
    public void TheSameNoteIsGivenOnce()
    {
        var notes = new ObsImportMapper.NoteList();

        notes.Add(ObsImportNoteKind.Action, "Pick your camera.");
        notes.Add(ObsImportNoteKind.Changed, "Pick your camera.");

        Assert.Equal([new ObsImportNote(ObsImportNoteKind.Action, "Pick your camera.")], notes.Items);
    }

    // --- Helpers -----------------------------------------------------------------------------------------------

    private static ObsImportPlan Map(JsonObject collection, string? profile, Func<string, bool>? pathExists = null) =>
        ObsImportMapper.Map(new ObsImportInput(
            collection,
            "Untitled",
            profile is null ? null : IniDocument.Parse(profile),
            null,
            OverlayUrl,
            OverlayName,
            pathExists ?? (_ => true)));

    /// <summary>A collection with the given sources and, unless <paramref name="withOverlay"/> is false, Stream Studio's overlay.</summary>
    internal static JsonObject Collection(IEnumerable<JsonObject> sources, JsonObject? desktopAudio = null, JsonObject? mic = null, bool withOverlay = true)
    {
        var list = new JsonArray([.. sources]);
        if (withOverlay)
        {
            list.Add(Source(OverlayName, "browser_source", new JsonObject { ["url"] = "http://127.0.0.1:17645/overlay?token=old" }));
        }

        var collection = new JsonObject
        {
            ["name"] = "Untitled",
            ["current_scene"] = "Just Chatting",
            ["sources"] = list,
        };

        if (desktopAudio is not null)
        {
            collection["DesktopAudioDevice1"] = desktopAudio;
        }

        if (mic is not null)
        {
            collection["AuxAudioDevice1"] = mic;
        }

        return collection;
    }

    internal static JsonObject Scene(string name) => new()
    {
        ["name"] = name,
        ["id"] = "scene",
        ["versioned_id"] = "scene",
        ["settings"] = new JsonObject { ["items"] = new JsonArray() },
    };

    internal static JsonObject Source(string name, string kind, JsonObject? settings = null) => new()
    {
        ["name"] = name,
        ["id"] = kind,
        ["versioned_id"] = kind,
        ["settings"] = settings ?? [],
    };

    private static JsonObject Filter(string name, string kind) => new()
    {
        ["name"] = name,
        ["id"] = kind,
        ["versioned_id"] = kind,
        ["settings"] = new JsonObject(),
        ["enabled"] = true,
    };

    private static JsonObject SettingsOf(ObsImportPlan plan, string name) =>
        (JsonObject)ObsImportMapper.AllSources(plan.Collection).Single(s => s["name"]!.GetValue<string>() == name)["settings"]!;

    // OBS keeps the versioned id (text_gdiplus_v3) in versioned_id and the plain one in id.
    private static string Unversioned(string kind) => kind switch
    {
        "text_gdiplus_v3" => "text_gdiplus",
        "text_ft2_source_v2" => "text_ft2_source",
        _ => kind,
    };
}
