using System.Text.Json.Nodes;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Engine.Import.Streamlabs;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Secrets;

namespace StreamStudio.Core.Tests.Engine.Import;

public sealed class StreamlabsScenesTests : IDisposable
{
    internal const string ChatBoxNote = "“Twitch chat” is hidden on TikTok, because TikTok's rules for going live don't allow chat from other sites. Nothing changes on Twitch.";
    private const string FakeToken = "FAKE0TOKEN0abcdefghijklmnop0123456789";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss040-slobs-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void ListsActiveCollectionFirstAndChoosesNewestWhenActiveDeleted()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "old", deletedActive: true, includeMain: false);
        WriteCollection(slobs, "new", Collection("New", 1920, 1080));

        var reader = Reader(slobs);

        var info = Assert.Single(reader.ListCollections());
        Assert.Equal("new", info.Id);
        Assert.Equal("New", info.Name);
        Assert.Equal("new", reader.DefaultCollection()!.Id);
    }

    [Fact]
    public void ConvertsSourcesScenesScalingAndPrivateWidgetsWithoutLeakingNotes()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        WriteCollection(slobs, "main", Collection("Main", 2560, 1440));
        var reader = Reader(slobs);

        var conversion = reader.Convert("main", 1920, 1080)!;

        Assert.Equal(2560, conversion.SourceCanvasWidth);
        Assert.Equal(1440, conversion.SourceCanvasHeight);
        var sources = conversion.ObsCollection["sources"]!.AsArray();
        Assert.Contains(sources, s => s!["name"]!.GetValue<string>() == "Alert box");
        Assert.Contains(sources, s => s!["id"]!.GetValue<string>() == "scene" && s!["name"]!.GetValue<string>() == "Gameplay");
        var scene = sources.OfType<JsonObject>().Single(s => s["id"]!.GetValue<string>() == "scene");
        var item = scene["settings"]!["items"]!.AsArray().OfType<JsonObject>().Single();
        Assert.Equal(75, item["pos"]!["x"]!.GetValue<double>());
        Assert.Equal(150, item["pos"]!["y"]!.GetValue<double>());
        Assert.All(conversion.Notes, note =>
        {
            Assert.DoesNotContain("https://", note.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(FakeToken, note.Text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ScreenCaptureModesConvertToEngineKinds()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 1920, 1080);
        var sources = collection["sources"]!["items"]!.AsArray();
        sources.Add(Source("Auto game", "screen_capture", new JsonObject { ["capture_source_list"] = "game:1" }));
        sources.Add(Source("Browser window", "screen_capture", new JsonObject { ["capture_source_list"] = "window:1:2", ["capture_window_line"] = "Chat:Chrome_WidgetWin_1:chrome.exe", ["capture_cursor"] = false }));
        sources.Add(Source("Game window", "screen_capture", new JsonObject { ["capture_source_list"] = "window:3:4", ["capture_window_line"] = "Fake Game:FakeGameWindow:fakegame.exe" }));
        sources.Add(Source("Main screen", "screen_capture", new JsonObject { ["capture_source_list"] = "monitor:0" }));
        sources.Add(Source("Second screen", "screen_capture", new JsonObject { ["capture_source_list"] = "monitor:2" }));
        sources.Add(Source("Nothing picked", "screen_capture", new JsonObject()));
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var converted = conversion.ObsCollection["sources"]!.AsArray().OfType<JsonObject>().ToDictionary(s => s["name"]!.GetValue<string>());
        JsonObject SettingsOf(string name) => converted[name]["settings"]!.AsObject();

        Assert.Equal("game_capture", converted["Auto game"]["id"]!.GetValue<string>());
        Assert.Equal("any_fullscreen", SettingsOf("Auto game")["capture_mode"]!.GetValue<string>());
        Assert.Equal("window_capture", converted["Browser window"]["id"]!.GetValue<string>());
        Assert.Equal("Chat:Chrome_WidgetWin_1:chrome.exe", SettingsOf("Browser window")["window"]!.GetValue<string>());
        Assert.False(SettingsOf("Browser window")["cursor"]!.GetValue<bool>());
        Assert.Equal("game_capture", converted["Game window"]["id"]!.GetValue<string>());
        Assert.Equal("window", SettingsOf("Game window")["capture_mode"]!.GetValue<string>());
        Assert.Equal("Fake Game:FakeGameWindow:fakegame.exe", SettingsOf("Game window")["window"]!.GetValue<string>());
        Assert.Equal("monitor_capture", converted["Main screen"]["id"]!.GetValue<string>());
        Assert.Equal(0, SettingsOf("Main screen")["monitor"]!.GetValue<int>());
        Assert.Equal("monitor_capture", converted["Second screen"]["id"]!.GetValue<string>());
        Assert.Equal(2, SettingsOf("Second screen")["monitor"]!.GetValue<int>());
        Assert.False(converted.ContainsKey("Nothing picked"));
        Assert.All(converted.Values, s => Assert.Null(s["settings"]!["capture_source_list"]));

        Assert.Contains(conversion.Notes, n => n.Text.Contains("automatic game detection", StringComparison.Ordinal));
        Assert.Contains(conversion.Notes, n => n.Text == "“Second screen” may need its screen picked again.");
        Assert.DoesNotContain(conversion.Notes, n => n.Text.Contains("Main screen", StringComparison.Ordinal));
        Assert.Contains(conversion.Notes, n => n.Text.Contains("“Nothing picked” didn't have anything picked", StringComparison.Ordinal));
    }

    [Fact]
    public void EveryWidgetBecomesAWebPageThatKeepsItsSettingsAndHidesItsAddressWhenSaved()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        var sources = collection["sources"]!["items"]!.AsArray();
        var widgets = StreamlabsWidgetFixtures.All;
        for (var i = 0; i < widgets.Length; i++)
        {
            var source = Source("Widget " + i, "browser_source", new JsonObject
            {
                ["url"] = widgets[i].Url,
                ["width"] = 600,
                ["height"] = 400,
                ["css"] = "body { background-color: rgba(0, 0, 0, 0); }",
                ["shutdown"] = true,
                ["restart_when_active"] = true,
                ["reroute_audio"] = true,
            });
            source["propertiesManager"] = "widget";
            source["propertiesManagerSettings"] = new JsonObject { ["widgetType"] = widgets[i].Type };
            source["monitoringType"] = 1;
            sources.Add(source);
            Nodes(collection).Add(Node("item-widget-" + i, "src-Widget " + i));
        }

        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var converted = conversion.ObsCollection["sources"]!.AsArray().OfType<JsonObject>().ToDictionary(s => s["name"]!.GetValue<string>());
        for (var i = 0; i < widgets.Length; i++)
        {
            var widget = converted["Widget " + i];
            var settings = widget["settings"]!.AsObject();
            Assert.Equal("browser_source", widget["id"]!.GetValue<string>());
            Assert.Equal(widgets[i].Url, settings["url"]!.GetValue<string>());
            Assert.Equal(600, settings["width"]!.GetValue<int>());
            Assert.Equal(400, settings["height"]!.GetValue<int>());
            Assert.Equal("body { background-color: rgba(0, 0, 0, 0); }", settings["css"]!.GetValue<string>());
            Assert.True(settings["shutdown"]!.GetValue<bool>());
            Assert.True(settings["restart_when_active"]!.GetValue<bool>());
            Assert.True(settings["reroute_audio"]!.GetValue<bool>());
            Assert.Equal(1, widget["monitoring_type"]!.GetValue<int>());
        }

        var scene = conversion.ObsCollection["sources"]!.AsArray().OfType<JsonObject>().Single(s => s["id"]!.GetValue<string>() == "scene");
        Assert.Equal(widgets.Length + 1, scene["settings"]!["items"]!.AsArray().Count);
        Assert.All(conversion.Notes, note =>
        {
            Assert.DoesNotContain(FakeToken, note.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("https://", note.Text, StringComparison.OrdinalIgnoreCase);
        });

        var saved = WebAddressSecrets.ProtectCollection((JsonObject)conversion.ObsCollection.DeepClone());
        var savedText = saved.ToJsonString();
        Assert.DoesNotContain(FakeToken, savedText, StringComparison.Ordinal);
        Assert.DoesNotContain("streamlabs.com", savedText, StringComparison.OrdinalIgnoreCase);
        var labels = saved["sources"]!.AsArray().OfType<JsonObject>()
            .Where(s => s["name"]!.GetValue<string>().StartsWith("Widget ", StringComparison.Ordinal))
            .ToDictionary(s => s["name"]!.GetValue<string>(), s => s["settings"]!["ss_url_label"]!.GetValue<string>());
        for (var i = 0; i < widgets.Length; i++)
        {
            Assert.Equal(widgets[i].Label, labels["Widget " + i]);
        }
    }

    [Fact]
    public void EverySourceTypeAndItsSoundComeAcross()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 1920, 1080);
        var sources = collection["sources"]!["items"]!.AsArray();
        sources.Add(Source("Logo", "image_source", new JsonObject { ["file"] = "C:\\Fake\\logo.png" }));
        sources.Add(Source("Intro video", "ffmpeg_source", new JsonObject { ["local_file"] = "C:\\Fake\\intro.mp4", ["looping"] = true }));
        sources.Add(Source("Title", "text_gdiplus_v3", new JsonObject { ["text"] = "Starting soon" }));
        sources.Add(Source("Subtitle", "text_ft2_source_v2", new JsonObject { ["text"] = "Back soon" }));
        sources.Add(Source("Background", "color_source_v3", new JsonObject { ["color"] = 4281545523L, ["width"] = 1920, ["height"] = 1080 }));
        var card = Source("Capture Card", "dshow_input", new JsonObject
        {
            ["video_device_id"] = "AVerMedia HD Capture GC573 1:\\\\?\\pci#fake",
            ["audio_output_mode"] = 2,
            ["res_type"] = 1,
            ["resolution"] = "1920x1080",
            ["frame_interval"] = 166667,
            ["video_format"] = 2,
            ["color_space"] = "709",
            ["color_range"] = "full",
            ["deactivate_when_not_showing"] = false,
        });
        card["volume"] = 0.5;
        card["monitoringType"] = 1;
        sources.Add(card);
        sources.Add(Source("Webcam", "dshow_input", new JsonObject
        {
            ["video_device_id"] = "Depstech webcam:\\\\?\\usb#fake",
            ["use_custom_audio_device"] = true,
            ["audio_device_id"] = "Fake Microphone:{0.0.1.00000000}.{fake}",
        }));
        var mic = Source("Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "{0.0.1.00000000}.{fake-mic}" });
        mic["volume"] = 0.8;
        mic["muted"] = true;
        mic["monitoringType"] = 2;
        mic["audioMixers"] = 3;
        mic["forceMono"] = true;
        mic["syncOffset"] = new JsonObject { ["sec"] = 0, ["nsec"] = 200000000 };
        mic["filters"] = new JsonObject { ["items"] = new JsonArray(Filter("Noise suppression", "noise_suppress_filter_v2"), Filter("Noise gate", "noise_gate_filter")) };
        sources.Add(mic);
        var desktop = Source("Desktop Audio", "wasapi_output_capture", new JsonObject { ["device_id"] = "default" });
        desktop["channel"] = 1;
        desktop["volume"] = 0.7;
        sources.Add(desktop);
        var aux = Source("Mic/Aux", "wasapi_input_capture", new JsonObject { ["device_id"] = "default" });
        aux["channel"] = 3;
        aux["muted"] = true;
        sources.Add(aux);
        sources.Add(Source("Headset", "openvr_capture", new JsonObject()));
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var root = conversion.ObsCollection;
        var converted = root["sources"]!.AsArray().OfType<JsonObject>().ToDictionary(s => s["name"]!.GetValue<string>());

        Assert.Equal("image_source", converted["Logo"]["id"]!.GetValue<string>());
        Assert.Equal("C:\\Fake\\logo.png", converted["Logo"]["settings"]!["file"]!.GetValue<string>());
        Assert.Equal("ffmpeg_source", converted["Intro video"]["id"]!.GetValue<string>());
        Assert.True(converted["Intro video"]["settings"]!["looping"]!.GetValue<bool>());
        Assert.Equal("text_gdiplus", converted["Title"]["id"]!.GetValue<string>());
        Assert.Equal("text_gdiplus_v3", converted["Title"]["versioned_id"]!.GetValue<string>());
        Assert.Equal("text_ft2_source", converted["Subtitle"]["id"]!.GetValue<string>());
        Assert.Equal("text_ft2_source_v2", converted["Subtitle"]["versioned_id"]!.GetValue<string>());
        Assert.Equal("color_source", converted["Background"]["id"]!.GetValue<string>());
        Assert.Equal("color_source_v3", converted["Background"]["versioned_id"]!.GetValue<string>());
        Assert.Equal(4281545523L, converted["Background"]["settings"]!["color"]!.GetValue<long>());

        var cardSettings = converted["Capture Card"]["settings"]!.AsObject();
        Assert.Equal("dshow_input", converted["Capture Card"]["id"]!.GetValue<string>());
        Assert.Equal(2, cardSettings["audio_output_mode"]!.GetValue<int>());
        Assert.Equal(2, cardSettings["buffering"]!.GetValue<int>());
        Assert.Equal("1920x1080", cardSettings["resolution"]!.GetValue<string>());
        Assert.Equal(166667, cardSettings["frame_interval"]!.GetValue<int>());
        Assert.Equal(2, cardSettings["video_format"]!.GetValue<int>());
        Assert.Equal("709", cardSettings["color_space"]!.GetValue<string>());
        Assert.Equal("full", cardSettings["color_range"]!.GetValue<string>());
        Assert.False(cardSettings["deactivate_when_not_showing"]!.GetValue<bool>());
        Assert.Equal(0.5, converted["Capture Card"]["volume"]!.GetValue<double>());
        Assert.Equal(1, converted["Capture Card"]["monitoring_type"]!.GetValue<int>());

        var webcamSettings = converted["Webcam"]["settings"]!.AsObject();
        Assert.True(webcamSettings["use_custom_audio_device"]!.GetValue<bool>());
        Assert.Equal("Fake Microphone:{0.0.1.00000000}.{fake}", webcamSettings["audio_device_id"]!.GetValue<string>());
        Assert.Null(webcamSettings["buffering"]);

        var micSource = converted["Mic"];
        Assert.Equal("wasapi_input_capture", micSource["id"]!.GetValue<string>());
        Assert.Equal(0.8, micSource["volume"]!.GetValue<double>());
        Assert.True(micSource["muted"]!.GetValue<bool>());
        Assert.Equal(2, micSource["monitoring_type"]!.GetValue<int>());
        Assert.Equal(3, micSource["mixers"]!.GetValue<int>());
        Assert.Equal(4, micSource["flags"]!.GetValue<int>());
        Assert.Equal(200000000L, micSource["sync"]!.GetValue<long>());
        Assert.Equal(["noise_suppress_filter_v2", "noise_gate_filter"], micSource["filters"]!.AsArray().OfType<JsonObject>().Select(f => f["id"]!.GetValue<string>()).ToArray());

        Assert.False(converted.ContainsKey("Desktop Audio"));
        Assert.Equal("wasapi_output_capture", root["DesktopAudioDevice1"]!["id"]!.GetValue<string>());
        Assert.Equal(0.7, root["DesktopAudioDevice1"]!["volume"]!.GetValue<double>());
        Assert.Equal("wasapi_input_capture", root["AuxAudioDevice1"]!["id"]!.GetValue<string>());
        Assert.True(root["AuxAudioDevice1"]!["muted"]!.GetValue<bool>());

        Assert.False(converted.ContainsKey("Headset"));
        Assert.Contains(conversion.Notes, n => n.Kind == ObsImportNoteKind.NotImported && n.Text == "“Headset” uses VR capture, which Stream Studio doesn't include, so it wasn't copied.");
        Assert.Contains(conversion.Notes, n => n.Text.Contains("buffering", StringComparison.Ordinal));
    }

    [Fact]
    public void PositionsFoldersNestedScenesAndTheVerticalLayoutComeAcrossScaledToTheCanvas()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        var sources = collection["sources"]!["items"]!.AsArray();
        sources.Add(Source("Logo", "image_source", new JsonObject { ["file"] = "C:\\Fake\\logo.png" }));
        sources.Add(Source("Title", "text_gdiplus_v3", new JsonObject { ["text"] = "Hi" }));
        sources.Add(Source("Background", "color_source_v3", new JsonObject { ["color"] = 4278190080L }));
        collection["scenes"]!["items"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "scene-2",
            ["name"] = "BRB",
            ["sceneItems"] = new JsonObject { ["items"] = new JsonArray() },
        });

        var logo = Node("item-logo", "src-Logo", x: 100, y: 200, scale: 2);
        logo["rotation"] = 90;
        logo["crop"] = new JsonObject { ["left"] = 10, ["top"] = 20, ["right"] = 30, ["bottom"] = 40 };
        logo["locked"] = true;
        var verticalLogo = Node("item-logo-vertical", "src-Logo");
        verticalLogo["display"] = "vertical";
        var hiddenFolder = new JsonObject { ["id"] = "folder-hidden", ["sceneNodeType"] = "folder", ["name"] = "Hidden folder", ["visible"] = false, ["locked"] = false, ["childrenIds"] = new JsonArray("item-title") };
        var title = Node("item-title", "src-Title");
        title["parentId"] = "folder-hidden";
        var lockedFolder = new JsonObject { ["id"] = "folder-locked", ["sceneNodeType"] = "folder", ["name"] = "Locked folder", ["visible"] = true, ["locked"] = true, ["childrenIds"] = new JsonArray("folder-inner") };
        var innerFolder = new JsonObject { ["id"] = "folder-inner", ["sceneNodeType"] = "folder", ["name"] = "Inner folder", ["parentId"] = "folder-locked", ["visible"] = true, ["locked"] = false, ["childrenIds"] = new JsonArray("item-background") };
        var background = Node("item-background", "src-Background");
        background["parentId"] = "folder-inner";
        var brb = Node("item-brb", "scene-2", x: 1280, y: 720, scale: 0.5);
        foreach (var node in new[] { logo, verticalLogo, hiddenFolder, title, lockedFolder, innerFolder, background, brb })
        {
            Nodes(collection).Add(node);
        }

        collection["nodeMap"] = new JsonObject { ["scene-1"] = new JsonObject { ["item-logo"] = "item-logo-vertical" } };
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var root = conversion.ObsCollection;
        var scenes = root["sources"]!.AsArray().OfType<JsonObject>().Where(s => s["id"]!.GetValue<string>() == "scene").ToDictionary(s => s["name"]!.GetValue<string>());
        var items = scenes["Gameplay"]["settings"]!["items"]!.AsArray().OfType<JsonObject>().ToList();

        Assert.Equal(["Alert box", "Logo", "Title", "Background", "BRB"], items.Select(i => i["name"]!.GetValue<string>()).ToArray());
        var logoItem = items[1];
        Assert.Equal(75, logoItem["pos"]!["x"]!.GetValue<double>());
        Assert.Equal(150, logoItem["pos"]!["y"]!.GetValue<double>());
        Assert.Equal(1.5, logoItem["scale"]!["x"]!.GetValue<double>());
        Assert.Equal(1.5, logoItem["scale"]!["y"]!.GetValue<double>());
        Assert.Equal(90, logoItem["rot"]!.GetValue<double>());
        Assert.Equal(10, logoItem["crop_left"]!.GetValue<int>());
        Assert.Equal(20, logoItem["crop_top"]!.GetValue<int>());
        Assert.Equal(30, logoItem["crop_right"]!.GetValue<int>());
        Assert.Equal(40, logoItem["crop_bottom"]!.GetValue<int>());
        Assert.Equal(0, logoItem["bounds_type"]!.GetValue<int>());
        Assert.True(logoItem["locked"]!.GetValue<bool>());
        Assert.True(logoItem["visible"]!.GetValue<bool>());

        Assert.False(items[2]["visible"]!.GetValue<bool>());
        Assert.False(items[2]["locked"]!.GetValue<bool>());
        Assert.True(items[3]["visible"]!.GetValue<bool>());
        Assert.True(items[3]["locked"]!.GetValue<bool>());
        Assert.Equal(960, items[4]["pos"]!["x"]!.GetValue<double>());
        Assert.Equal(540, items[4]["pos"]!["y"]!.GetValue<double>());

        // BRB is already drawn at the new canvas size, so it keeps its own scale instead of shrinking twice.
        Assert.Equal(0.5, items[4]["scale"]!["x"]!.GetValue<double>());
        Assert.Equal((0, 0, 0, 0), Crop(items[4]));

        Assert.Equal(["Gameplay", "BRB"], root["scene_order"]!.AsArray().Select(s => s!["name"]!.GetValue<string>()).ToArray());
        var phoneNote = Assert.Single(conversion.Notes, n => n.Text.Contains("vertical", StringComparison.Ordinal));
        Assert.StartsWith("Your vertical (phone) layout came across as what TikTok viewers see.", phoneNote.Text, StringComparison.Ordinal);
        Assert.Single(conversion.Notes, n => n.Text.StartsWith("Folders were flattened", StringComparison.Ordinal));
        Assert.DoesNotContain(conversion.Notes, n => n.Text.Contains("different shape", StringComparison.Ordinal));
    }

    [Fact]
    public void ADifferentShapedCanvasIsScaledEvenlyAndCentered()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 1080, 1920);
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var item = conversion.ObsCollection["sources"]!.AsArray().OfType<JsonObject>().Single(s => s["id"]!.GetValue<string>() == "scene")["settings"]!["items"]!.AsArray().OfType<JsonObject>().Single();

        Assert.Equal(0.5625, item["scale"]!["x"]!.GetValue<double>());
        Assert.Equal(656.25 + 100 * 0.5625, item["pos"]!["x"]!.GetValue<double>(), 6);
        Assert.Equal(200 * 0.5625, item["pos"]!["y"]!.GetValue<double>(), 6);
        Assert.Contains(conversion.Notes, n => n.Text.Contains("different shape", StringComparison.Ordinal));
    }

    [Fact]
    public void ThingsInFoldersComeAcrossOnceInStackOrderAndTakeTheirFoldersHiddenAndLocked()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        AddImages(collection, "Background", "Logo", "Frame", "Title", "Chat");

        // As Streamlabs saves folders: the list runs bottom to top, a folder's children sit right after it, its
        // childrenIds run top to bottom, and only a folder inside a folder names its parent.
        var nodes = Nodes(collection);
        nodes.Add(Folder("folder-outer", parentId: null, visible: true, locked: true, "folder-inner", "item-logo", "item-background"));
        nodes.Add(Node("item-background", "src-Background"));
        nodes.Add(Node("item-logo", "src-Logo"));
        nodes.Add(Folder("folder-inner", parentId: "folder-outer", visible: false, locked: false, "item-title", "item-frame"));
        nodes.Add(Node("item-frame", "src-Frame"));
        nodes.Add(Node("item-title", "src-Title"));
        nodes.Add(Node("item-chat", "src-Chat"));
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var items = SceneItemsOf(conversion);

        Assert.Equal(["Alert box", "Background", "Logo", "Frame", "Title", "Chat"], items.Select(ItemName).ToArray());
        Assert.Equal([true, true, true, false, false, true], items.Select(i => i["visible"]!.GetValue<bool>()).ToArray());
        Assert.Equal([false, true, true, true, true, false], items.Select(i => i["locked"]!.GetValue<bool>()).ToArray());
        Assert.Single(conversion.Notes, n => n.Text == "Folders were flattened; their sources stayed in the same stack order.");
    }

    [Fact]
    public void ACroppedSceneInsideASceneShowsTheSameAreaAtTheSameSize()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        AddScene(collection, "scene-2", "BRB");
        var brb = Node("item-brb", "scene-2", x: 400, y: 200, scale: 0.5);
        brb["crop"] = new JsonObject { ["left"] = 100, ["top"] = 600, ["right"] = 300, ["bottom"] = 360 };
        Nodes(collection).Add(brb);
        WriteCollection(slobs, "main", collection);

        var item = SceneItemsOf(Reader(slobs).Convert("main", 1920, 1080)!).Single(i => ItemName(i) == "BRB");

        // BRB is drawn 0.75 times as big now, so its crop shrinks with it: Streamlabs showed rows 600 to 1080 of
        // 1440, and Stream Studio shows rows 450 to 810 of 1080, the same strip, at the same size on screen.
        Assert.Equal(0.5, item["scale"]!["x"]!.GetValue<double>());
        Assert.Equal(0.5, item["scale"]!["y"]!.GetValue<double>());
        Assert.Equal(300, item["pos"]!["x"]!.GetValue<double>());
        Assert.Equal(150, item["pos"]!["y"]!.GetValue<double>());
        var (left, top, right, bottom) = Crop(item);
        Assert.Equal((75, 450, 225, 270), (left, top, right, bottom));
        Assert.Equal(360, 1080 - top - bottom);
        Assert.Equal((2560 - 100 - 300) * 0.5 * 0.75, (1920 - left - right) * 0.5);
        Assert.Equal((1440 - 600 - 360) * 0.5 * 0.75, (1080 - top - bottom) * 0.5);
    }

    [Fact]
    public void ASceneInsideASceneFromADifferentShapedCanvasLeavesOutTheEmptySides()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 1080, 1920);
        AddScene(collection, "scene-2", "BRB");
        var cropped = Node("item-cropped", "scene-2", scale: 0.5);
        cropped["crop"] = new JsonObject { ["left"] = 108, ["top"] = 192, ["right"] = 216, ["bottom"] = 384 };
        Nodes(collection).Add(cropped);
        Nodes(collection).Add(Node("item-whole", "scene-2", x: 540, y: 960, scale: 0.25));
        WriteCollection(slobs, "main", collection);

        var items = SceneItemsOf(Reader(slobs).Convert("main", 1920, 1080)!).Where(i => ItemName(i) == "BRB").ToList();

        // The 1080x1920 layout is drawn 0.5625 times as big in the middle of BRB's 1920x1080 picture, with 656.25
        // empty pixels on each side, so the crop leaves those out as well.
        var (left, top, right, bottom) = Crop(items[0]);
        Assert.Equal((717, 108, 778, 216), (left, top, right, bottom));
        Assert.Equal(0.5, items[0]["scale"]!["x"]!.GetValue<double>());
        Assert.Equal(656.25, items[0]["pos"]!["x"]!.GetValue<double>());
        Assert.Equal((1080 - 108 - 216) * 0.5 * 0.5625, (1920 - left - right) * 0.5, 0.25);
        Assert.Equal((1920 - 192 - 384) * 0.5 * 0.5625, (1080 - top - bottom) * 0.5);

        Assert.Equal((656, 0, 656, 0), Crop(items[1]));
        Assert.Equal(0.25, items[1]["scale"]!["x"]!.GetValue<double>());
        Assert.Equal(960, items[1]["pos"]!["x"]!.GetValue<double>());
        Assert.Equal(540, items[1]["pos"]!["y"]!.GetValue<double>());
    }

    [Fact]
    public void ThePhoneLayoutComesAcrossAsWhatTikTokViewersSee()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        AddPhoneCanvas(collection);
        AddImages(collection, "Logo", "Frame", "Title", "Goal");
        var nodes = Nodes(collection);
        Horizontal(nodes[0]!.AsObject());
        var logo = Horizontal(Node("item-logo", "src-Logo", x: 100, y: 200, scale: 2));
        logo["crop"] = new JsonObject { ["left"] = 10, ["top"] = 20, ["right"] = 30, ["bottom"] = 40 };
        var title = Horizontal(Node("item-title", "src-Title"));
        title["visible"] = false;
        var goal = Horizontal(Node("item-goal", "src-Goal"));
        goal["visible"] = false;
        var phoneLogo = Vertical(Node("phone-logo", "src-Logo", x: 10, y: 20, scale: 0.5));
        phoneLogo["rotation"] = -90;
        phoneLogo["crop"] = new JsonObject { ["left"] = 10, ["top"] = 20, ["right"] = 30, ["bottom"] = 40 };
        var phoneFrame = Vertical(Node("phone-frame", "src-Frame"));
        phoneFrame["visible"] = false;
        phoneFrame["crop"] = new JsonObject { ["bottom"] = 100 };
        foreach (var node in new[]
        {
            logo, Horizontal(Node("item-frame", "src-Frame")), title, goal,
            Vertical(Node("phone-alert", "src-Alert box", x: 60, y: 100)), phoneLogo, phoneFrame,
            Vertical(Node("phone-title", "src-Title", x: 30, y: 40)), Vertical(Node("phone-goal", "src-Goal")),
        })
        {
            nodes.Add(node);
        }

        MapNodes(collection, "current", ("item-1", "phone-alert"), ("item-logo", "phone-logo"), ("item-frame", "phone-frame"), ("item-title", "phone-title"), ("item-goal", "phone-goal"));
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var list = SceneItemsOf(conversion);
        var items = list.ToDictionary(ItemName);

        Assert.Equal(["Alert box", "Logo", "Frame", "Title", "Goal"], list.Select(ItemName).ToArray());
        Assert.Equal(75, items["Logo"]["pos"]!["x"]!.GetValue<double>());
        Assert.Equal(1.5, items["Logo"]["scale"]!["x"]!.GetValue<double>());
        Assert.Equal((10, 20, 30, 40), Crop(items["Logo"]));

        // TikTok's picture is 1080x1920, 1.5 times the phone layout's 720x1280.
        Assert.Equal((90.0, 150.0, 1.5, 1.5, 0.0), Placement(items["Alert box"]));
        Assert.Equal((15.0, 30.0, 0.75, 0.75, 270.0), Placement(items["Logo"]));
        var logoTransform = TikTokOf(items["Logo"])!["transform"]!.AsObject();
        Assert.Equal(5, logoTransform["alignment"]!.GetValue<int>());
        Assert.Equal("OBS_BOUNDS_NONE", logoTransform["boundsType"]!.GetValue<string>());
        Assert.False(logoTransform.ContainsKey("cropLeft"));
        Assert.Null(TikTokOf(items["Logo"])!["shown"]);

        var frame = TikTokOf(items["Frame"])!;
        Assert.False(frame["shown"]!.GetValue<bool>());
        Assert.True(items["Frame"]["visible"]!.GetValue<bool>());
        Assert.Equal(100, frame["transform"]!["cropBottom"]!.GetValue<int>());
        Assert.Equal(0, frame["transform"]!["cropTop"]!.GetValue<int>());

        // Shown only on the phone layout: hidden on Twitch, so hidden on TikTok too.
        Assert.False(items["Title"]["visible"]!.GetValue<bool>());
        Assert.Equal((45.0, 60.0, 1.5, 1.5, 0.0), Placement(items["Title"]));
        Assert.Null(TikTokOf(items["Title"])!["shown"]);
        Assert.False(items["Goal"]["visible"]!.GetValue<bool>());

        Assert.Single(conversion.Notes, n => n.Kind == ObsImportNoteKind.Changed && n.Text == "Your vertical (phone) layout came across as what TikTok viewers see. To change it, open Studio, turn on “Move and resize” and pick TikTok.");
        Assert.Single(conversion.Notes, n => n.Text == "Some things showed only on your vertical (phone) layout. They stay hidden on TikTok too, as they are on Twitch.");
        Assert.DoesNotContain(conversion.Notes, n => n.Text.Contains("different shape", StringComparison.Ordinal) || n.Text.Contains("wasn't copied", StringComparison.Ordinal) || n.Text.Contains("scene inside", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("current", true)]
    [InlineData("older", true)]
    [InlineData("older", false)]
    [InlineData("none", true)]
    public void EveryWayStreamlabsSavesThePhoneLayoutPairsTheSameThings(string nodeMap, bool marked)
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        AddPhoneCanvas(collection);
        AddImages(collection, "Logo");
        var nodes = Nodes(collection);
        nodes.Add(Node("item-logo-1", "src-Logo"));
        nodes.Add(Node("item-logo-2", "src-Logo", x: 100));
        nodes.Add(Node("phone-logo-1", "src-Logo", x: 10, y: 10));
        nodes.Add(Node("phone-logo-2", "src-Logo", x: 20, y: 20));
        if (marked)
        {
            foreach (var node in nodes.OfType<JsonObject>())
            {
                node["display"] = node["id"]!.GetValue<string>().StartsWith("phone-", StringComparison.Ordinal) ? "vertical" : "horizontal";
            }
        }

        if (nodeMap != "none")
        {
            MapNodes(collection, nodeMap, ("item-logo-1", "phone-logo-1"), ("item-logo-2", "phone-logo-2"));
        }

        WriteCollection(slobs, "main", collection);

        var items = SceneItemsOf(Reader(slobs).Convert("main", 1920, 1080)!);

        Assert.Equal(["Alert box", "Logo", "Logo"], items.Select(ItemName).ToArray());
        Assert.Equal((15.0, 15.0, 1.5, 1.5, 0.0), Placement(items[1]));
        Assert.Equal((30.0, 30.0, 1.5, 1.5, 0.0), Placement(items[2]));
    }

    [Fact]
    public void TheNodeMapSaysWhichCopyIsWhichAndAPhoneOnlyCopyIsLeftOut()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        AddPhoneCanvas(collection);
        AddImages(collection, "Logo");
        var nodes = Nodes(collection);
        nodes.Add(Horizontal(Node("item-logo-1", "src-Logo")));
        nodes.Add(Horizontal(Node("item-logo-2", "src-Logo", x: 100)));
        nodes.Add(Vertical(Node("phone-extra", "src-Logo", x: 300)));
        nodes.Add(Vertical(Node("phone-logo-2", "src-Logo", x: 20, y: 20)));
        nodes.Add(Vertical(Node("phone-logo-1", "src-Logo", x: 10, y: 10)));
        MapNodes(collection, "current", ("item-logo-1", "phone-logo-1"), ("item-logo-2", "phone-logo-2"));
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var items = SceneItemsOf(conversion);

        Assert.Equal(["Alert box", "Logo", "Logo"], items.Select(ItemName).ToArray());
        Assert.Null(TikTokOf(items[0]));
        Assert.Equal((15.0, 15.0, 1.5, 1.5, 0.0), Placement(items[1]));
        Assert.Equal((30.0, 30.0, 1.5, 1.5, 0.0), Placement(items[2]));
        Assert.Contains(conversion.Notes, n => n.Kind == ObsImportNoteKind.NotImported && n.Text == "“Logo” was only on your vertical (phone) layout, so it wasn't copied.");
    }

    [Fact]
    public void ADifferentShapedPhoneLayoutIsScaledEvenlyAndCentered()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        AddPhoneCanvas(collection, 1080, 1350);
        AddImages(collection, "Logo");
        Nodes(collection).Add(Horizontal(Node("item-logo", "src-Logo")));
        Nodes(collection).Add(Vertical(Node("phone-logo", "src-Logo", x: 100, y: 200)));
        MapNodes(collection, "current", ("item-logo", "phone-logo"));
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;

        Assert.Equal((100.0, 485.0, 1.0, 1.0, 0.0), Placement(SceneItemsOf(conversion).Single(i => ItemName(i) == "Logo")));
        Assert.Contains(conversion.Notes, n => n.Text == "Your vertical (phone) layout is a different shape from TikTok's picture, so it was scaled evenly and centered.");
    }

    [Fact]
    public void ASceneInsideASceneOnlyTakesWhetherItShowsFromThePhoneLayout()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        AddPhoneCanvas(collection);
        AddScene(collection, "scene-2", "BRB");
        var hidden = Vertical(Node("phone-brb-2", "scene-2"));
        hidden["visible"] = false;
        foreach (var node in new[] { Horizontal(Node("item-brb-1", "scene-2")), Horizontal(Node("item-brb-2", "scene-2", x: 100)), Vertical(Node("phone-brb-1", "scene-2", x: 10)), hidden })
        {
            Nodes(collection).Add(node);
        }

        MapNodes(collection, "current", ("item-brb-1", "phone-brb-1"), ("item-brb-2", "phone-brb-2"));
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var brbs = SceneItemsOf(conversion).Where(i => ItemName(i) == "BRB").ToList();

        Assert.Null(TikTokOf(brbs[0]));
        Assert.Equal("""{"shown":false}""", TikTokOf(brbs[1])!.ToJsonString());
        Assert.Contains(conversion.Notes, n => n.Text == "On TikTok, a scene inside another scene shows the middle of its Twitch picture, not its vertical (phone) layout.");
    }

    [Fact]
    public void AHiddenFolderOnThePhoneLayoutHidesWhatsInItOnTikTokOnly()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);
        AddPhoneCanvas(collection);
        AddImages(collection, "Logo");
        Nodes(collection).Add(Horizontal(Node("item-logo", "src-Logo")));
        Nodes(collection).Add(Vertical(Folder("phone-folder", parentId: null, visible: false, locked: false, "phone-logo")));
        Nodes(collection).Add(Vertical(Node("phone-logo", "src-Logo", x: 10, y: 20)));
        MapNodes(collection, "current", ("item-logo", "phone-logo"));
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var logo = SceneItemsOf(conversion).Single(i => ItemName(i) == "Logo");

        Assert.True(logo["visible"]!.GetValue<bool>());
        Assert.False(TikTokOf(logo)!["shown"]!.GetValue<bool>());
        Assert.Equal((15.0, 30.0, 1.5, 1.5, 0.0), Placement(logo));
        Assert.DoesNotContain(conversion.Notes, n => n.Text.StartsWith("Folders were flattened", StringComparison.Ordinal));
    }

    // Her choice, from TikTok's rules for going live: "Do not show information from a third-party platform."
    [Theory]
    [InlineData("widget", "6", true)]
    [InlineData("widget", "\"6\"", false)]
    [InlineData("default", null, true)]
    public void TheChatBoxIsHiddenOnTikTokAndStaysOnTwitch(string? manager, string? widgetType, bool chatBoxAddress)
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        WriteCollection(slobs, "main", ChatBoxCollection(manager, widgetType, chatBoxAddress));

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var items = SceneItemsOf(conversion).ToDictionary(ItemName);

        var chat = items["Twitch chat"];
        Assert.True(chat["visible"]!.GetValue<bool>());
        Assert.Equal(1350, chat["pos"]!["x"]!.GetValue<double>());
        Assert.False(TikTokOf(chat)!["shown"]!.GetValue<bool>());
        Assert.Equal((30.0, 1350.0, 1.5, 1.5, 0.0), Placement(chat));

        // Known by what it is, never by its name: the image named "Chatbox" and the chat highlight stay on TikTok.
        Assert.All(new[] { "Alert box", "Chatbox", "Chat highlight" }, name =>
        {
            Assert.True(items[name]["visible"]!.GetValue<bool>());
            Assert.NotNull(TikTokOf(items[name])!["transform"]);
            Assert.Null(TikTokOf(items[name])!["shown"]);
        });
        Assert.Single(conversion.Notes, n => n.Text.Contains("TikTok's rules", StringComparison.Ordinal));
        Assert.Contains(conversion.Notes, n => n.Kind == ObsImportNoteKind.Changed && n.Text == ChatBoxNote);
        Assert.DoesNotContain(conversion.Notes, n => n.Text.StartsWith("Some things showed only", StringComparison.Ordinal));
    }

    [Fact]
    public void AChatBoxMissingFromThePhoneLayoutIsHiddenOnTikTokToo()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = ChatBoxCollection();
        AddChatBox(collection, "Old chat", manager: "default", widgetType: null);
        AddChatBox(collection, "Spare chat");
        Nodes(collection).Add(Horizontal(Node("item-old-chat", "src-Old chat", x: 1500, y: 300)));
        var spare = Horizontal(Node("item-spare-chat", "src-Spare chat"));
        spare["visible"] = false;
        Nodes(collection).Add(spare);
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var items = SceneItemsOf(conversion).ToDictionary(ItemName);

        Assert.False(TikTokOf(items["Twitch chat"])!["shown"]!.GetValue<bool>());
        Assert.True(items["Old chat"]["visible"]!.GetValue<bool>());
        Assert.Equal("""{"shown":false}""", TikTokOf(items["Old chat"])!.ToJsonString());
        Assert.Equal("""{"shown":false}""", TikTokOf(items["Spare chat"])!.ToJsonString());
        Assert.Single(conversion.Notes, n => n.Text.Contains("TikTok's rules", StringComparison.Ordinal));
        Assert.Contains(conversion.Notes, n => n.Text == "“Twitch chat” and “Old chat” are hidden on TikTok, because TikTok's rules for going live don't allow chat from other sites. Nothing changes on Twitch.");
    }

    [Fact]
    public void ACollectionWithoutAPhoneLayoutSaysNothingAboutOne()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 2560, 1440);

        // Without a phone layout, TikTok shows what Twitch does, chat box and all.
        AddChatBox(collection, "Twitch chat");
        Nodes(collection).Add(Node("item-chat", "src-Twitch chat"));

        // Every Streamlabs collection has a node map, even with no vertical (phone) layout.
        collection["nodeMap"] = new JsonObject { ["schemaVersion"] = 1, ["nodeType"] = "NodeMapNode" };
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;

        Assert.Contains(SceneItemsOf(conversion), i => ItemName(i) == "Twitch chat");
        Assert.DoesNotContain(conversion.Notes, n => n.Text.Contains("vertical", StringComparison.Ordinal) || n.Text.Contains("TikTok", StringComparison.Ordinal));
        Assert.All(SceneItemsOf(conversion), i => Assert.Null(i["private_settings"]));
    }

    [Fact]
    public void ConvertsSceneItemEnumNumbersToObsStrings()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 1920, 1080);
        var item = collection["scenes"]!["items"]![0]!["sceneItems"]!["items"]![0]!.AsObject();
        item["scaleFilter"] = 4;
        item["blendingMode"] = 3;
        item["blendingMethod"] = 1;
        WriteCollection(slobs, "main", collection);

        var obsItem = Reader(slobs).Convert("main", 1920, 1080)!.ObsCollection["sources"]!.AsArray()
            .OfType<JsonObject>().Single(s => s["id"]!.GetValue<string>() == "scene")["settings"]!["items"]![0]!.AsObject();

        Assert.Equal("lanczos", obsItem["scale_filter"]!.GetValue<string>());
        Assert.Equal("screen", obsItem["blend_type"]!.GetValue<string>());
        Assert.Equal("srgb_off", obsItem["blend_method"]!.GetValue<string>());
    }

    [Fact]
    public void KeepsImportableFiltersAndDropsUnknownFilter()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 1920, 1080);
        var source = collection["sources"]!["items"]![0]!.AsObject();
        source["filters"] = new JsonObject
        {
            ["items"] = new JsonArray(
                Filter("Mask", "mask_filter_v2"),
                Filter("Luma", "luma_key_filter_v2"),
                Filter("Color key", "color_key_filter"),
                Filter("Unknown", "unknown_filter"))
        };
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;
        var filters = conversion.ObsCollection["sources"]!.AsArray().OfType<JsonObject>().Single(s => s["name"]!.GetValue<string>() == "Alert box")["filters"]!.AsArray();

        Assert.Equal(["mask_filter_v2", "luma_key_filter_v2", "color_key_filter"], filters.OfType<JsonObject>().Select(f => f["id"]!.GetValue<string>()).ToArray());
        Assert.Contains(conversion.Notes, n => n.Text.Contains("Unknown", StringComparison.Ordinal));
    }

    [Fact]
    public void CaptureCardAutoBufferingIsTurnedOffButExplicitOnStaysOn()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 1920, 1080);
        var sources = collection["sources"]!["items"]!.AsArray();
        sources.Add(Source("Card auto", "dshow_input", new JsonObject { ["video_device_id"] = "AVerMedia GC573:\\\\?\\usb#fake" }));
        sources.Add(Source("Card on", "dshow_input", new JsonObject { ["video_device_id"] = "AVerMedia GC573:\\\\?\\usb#fake", ["buffering"] = 1 }));
        WriteCollection(slobs, "main", collection);

        var converted = Reader(slobs).Convert("main", 1920, 1080)!.ObsCollection["sources"]!.AsArray().OfType<JsonObject>().ToDictionary(s => s["name"]!.GetValue<string>());

        Assert.Equal(2, converted["Card auto"]["settings"]!["buffering"]!.GetValue<int>());
        Assert.Equal(1, converted["Card on"]["settings"]!["buffering"]!.GetValue<int>());
    }

    [Fact]
    public void UsesStreamlabsBakFileWhenMainCollectionIsMissing()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        File.WriteAllText(Path.Combine(slobs, "SceneCollections", "main.json.bak"), Collection("Main", 1920, 1080).ToJsonString());

        var conversion = Reader(slobs).Convert("main", 1920, 1080);

        Assert.NotNull(conversion);
        Assert.Equal("Main", conversion.CollectionName);
    }

    [Fact]
    public void A_collection_that_cant_be_read_is_tried_five_times_with_a_short_pause_between()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var pauses = new List<TimeSpan>();
        var reader = new StreamlabsScenes(null, new StreamlabsScenesOptions { Environment = key => key == "STREAMSTUDIO_SLOBS_CONFIG_DIR" ? slobs : null, AppDataFolder = Path.Combine(_root, "no-real-appdata"), Sleep = pauses.Add });

        Assert.Null(reader.Convert("main", 1920, 1080));
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromMilliseconds(120), 4), pauses);

        pauses.Clear();
        File.WriteAllText(Path.Combine(slobs, "SceneCollections", "main.json"), "{ not json");
        Assert.Null(reader.Convert("main", 1920, 1080));

        // Once for the file itself and once more after no backup could be read.
        Assert.Equal(Enumerable.Repeat(TimeSpan.FromMilliseconds(120), 8), pauses);
    }

    [Fact]
    public void Scenes_and_sources_with_the_same_name_whatever_its_case_get_a_number()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 1920, 1080);
        var sources = collection["sources"]!["items"]!.AsArray();
        sources.Add(Source("Cam", "image_source", new JsonObject()));
        sources.Add(new JsonObject { ["id"] = "src-cam-lower", ["name"] = "cam", ["type"] = "image_source", ["settings"] = new JsonObject() });
        sources.Add(new JsonObject { ["id"] = "src-cam-again", ["name"] = "Cam", ["type"] = "image_source", ["settings"] = new JsonObject() });
        sources.Add(new JsonObject { ["id"] = "src-like-scene", ["name"] = "GAMEPLAY", ["type"] = "image_source", ["settings"] = new JsonObject() });
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;

        var names = conversion.ObsCollection["sources"]!.AsArray().OfType<JsonObject>().Select(s => s["name"]!.GetValue<string>()).ToList();
        Assert.Contains("Cam", names);
        Assert.Contains("cam (2)", names);
        Assert.Contains("Cam (3)", names);
        Assert.Contains("Gameplay", names);
        Assert.Contains("GAMEPLAY (2)", names);
    }

    [Fact]
    public void A_number_given_to_a_name_is_never_handed_out_twice()
    {
        var slobs = CreateRoot();
        WriteManifest(slobs, activeId: "main");
        var collection = Collection("Main", 1920, 1080);
        var sources = collection["sources"]!["items"]!.AsArray();
        sources.Add(new JsonObject { ["id"] = "src-cam-1", ["name"] = "Cam", ["type"] = "image_source", ["settings"] = new JsonObject() });
        sources.Add(new JsonObject { ["id"] = "src-cam-2", ["name"] = "Cam", ["type"] = "image_source", ["settings"] = new JsonObject() });
        sources.Add(new JsonObject { ["id"] = "src-cam-3", ["name"] = "Cam (2)", ["type"] = "image_source", ["settings"] = new JsonObject() });
        WriteCollection(slobs, "main", collection);

        var conversion = Reader(slobs).Convert("main", 1920, 1080)!;

        var names = conversion.ObsCollection["sources"]!.AsArray().OfType<JsonObject>().Select(s => s["name"]!.GetValue<string>()).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("Cam", names);
        Assert.Contains("Cam (2)", names);
        Assert.Contains("Cam (2) (2)", names);
    }

    private StreamlabsScenes Reader(string slobs) => new(null, new StreamlabsScenesOptions { Environment = key => key == "STREAMSTUDIO_SLOBS_CONFIG_DIR" ? slobs : null, AppDataFolder = Path.Combine(_root, "no-real-appdata"), Sleep = _ => { } });

    private string CreateRoot()
    {
        var slobs = Path.Combine(_root, "slobs-client");
        Directory.CreateDirectory(Path.Combine(slobs, "SceneCollections"));
        return slobs;
    }

    private static void WriteManifest(string slobs, string activeId, bool deletedActive = false, bool includeMain = true)
    {
        var collections = new JsonArray(
            new JsonObject { ["id"] = "old", ["name"] = "Old", ["deleted"] = deletedActive, ["modified"] = "2025-01-01T00:00:00Z" },
            new JsonObject { ["id"] = "new", ["name"] = "New", ["deleted"] = false, ["modified"] = "2025-02-01T00:00:00Z" });
        if (includeMain)
        {
            collections.Add(new JsonObject { ["id"] = "main", ["name"] = "Main", ["deleted"] = false, ["modified"] = "2025-03-01T00:00:00Z" });
        }

        var manifest = new JsonObject { ["activeId"] = activeId, ["collections"] = collections };
        File.WriteAllText(Path.Combine(slobs, "SceneCollections", "manifest.json"), manifest.ToJsonString());
    }

    private static void WriteCollection(string slobs, string id, JsonObject collection) =>
        File.WriteAllText(Path.Combine(slobs, "SceneCollections", id + ".json"), collection.ToJsonString());

    private static JsonObject Collection(string name, int width, int height) => new()
    {
        ["baseResolution"] = new JsonObject { ["baseWidth"] = width, ["baseHeight"] = height },
        ["sources"] = new JsonObject { ["items"] = new JsonArray(Source("Alert box", "browser_source", new JsonObject { ["url"] = "https://streamlabs.com/alert-box/v3/" + FakeToken, ["width"] = 800, ["height"] = 600 })) },
        ["scenes"] = new JsonObject { ["items"] = new JsonArray(new JsonObject
        {
            ["id"] = "scene-1",
            ["name"] = "Gameplay",
            ["sceneItems"] = new JsonObject { ["items"] = new JsonArray(new JsonObject { ["id"] = "item-1", ["sourceId"] = "src-Alert box", ["sceneNodeType"] = "item", ["x"] = 100, ["y"] = 200, ["scaleX"] = 1, ["scaleY"] = 1, ["visible"] = true }) }
        }) },
    };

    private static JsonObject Source(string name, string type, JsonObject settings) => new()
    {
        ["id"] = "src-" + name,
        ["name"] = name,
        ["type"] = type,
        ["settings"] = settings,
    };

    private static JsonObject Filter(string name, string type) => new()
    {
        ["name"] = name,
        ["type"] = type,
        ["settings"] = new JsonObject(),
        ["enabled"] = true,
    };

    // The scene items of the collection's first scene ("Gameplay").
    private static JsonArray Nodes(JsonObject collection) => collection["scenes"]!["items"]![0]!["sceneItems"]!["items"]!.AsArray();

    private static JsonObject Node(string id, string sourceId, double x = 0, double y = 0, double scale = 1) => new()
    {
        ["id"] = id,
        ["sourceId"] = sourceId,
        ["sceneNodeType"] = "item",
        ["x"] = x,
        ["y"] = y,
        ["scaleX"] = scale,
        ["scaleY"] = scale,
        ["visible"] = true,
    };

    // A folder as Streamlabs saves it: childrenIds run top to bottom, and parentId is null unless it's in a folder.
    private static JsonObject Folder(string id, string? parentId, bool visible, bool locked, params string[] childrenIds) => new()
    {
        ["id"] = id,
        ["name"] = id,
        ["sceneNodeType"] = "folder",
        ["parentId"] = parentId,
        ["visible"] = visible,
        ["locked"] = locked,
        ["childrenIds"] = new JsonArray([.. childrenIds.Select(c => (JsonNode?)c)]),
    };

    private static JsonObject Horizontal(JsonObject node)
    {
        node["display"] = "horizontal";
        return node;
    }

    private static JsonObject Vertical(JsonObject node)
    {
        node["display"] = "vertical";
        return node;
    }

    // Turns on the vertical (phone) layout, which Streamlabs keeps as a second canvas.
    private static void AddPhoneCanvas(JsonObject collection, int width = 720, int height = 1280) =>
        collection["baseResolutions"] = new JsonObject
        {
            ["horizontal"] = collection["baseResolution"]!.DeepClone(),
            ["vertical"] = new JsonObject { ["baseWidth"] = width, ["baseHeight"] = height },
        };

    // Pairs the first scene's horizontal nodes with their vertical twins, in the current or the older node map shape.
    private static void MapNodes(JsonObject collection, string shape, params (string Horizontal, string Vertical)[] pairs)
    {
        var map = new JsonObject();
        foreach (var (horizontal, vertical) in pairs)
        {
            map[horizontal] = vertical;
        }

        collection["nodeMap"] = shape == "older"
            ? new JsonObject { ["scene-1"] = map }
            : new JsonObject { ["schemaVersion"] = 1, ["nodeType"] = "NodeMapNode", ["sceneNodeMaps"] = new JsonObject { ["scene-1"] = map } };
    }

    private static void AddImages(JsonObject collection, params string[] names)
    {
        var sources = collection["sources"]!["items"]!.AsArray();
        foreach (var name in names)
        {
            sources.Add(Source(name, "image_source", new JsonObject { ["file"] = $"C:\\Fake\\{name}.png" }));
        }
    }

    private static void AddScene(JsonObject collection, string id, string name) =>
        collection["scenes"]!["items"]!.AsArray().Add(new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["sceneItems"] = new JsonObject { ["items"] = new JsonArray() },
        });

    // Streamlabs' chat box, saved as Streamlabs saves it unless told otherwise: a widget with its number and its page.
    private static void AddChatBox(JsonObject collection, string name, string? manager = "widget", string? widgetType = "6", bool chatBoxAddress = true)
    {
        var chat = Source(name, "browser_source", new JsonObject
        {
            ["url"] = chatBoxAddress ? "https://streamlabs.com/widgets/chat-box/v1/" + FakeToken : string.Empty,
            ["width"] = 400,
            ["height"] = 600,
        });
        chat["propertiesManager"] = manager;
        if (widgetType is not null)
        {
            chat["propertiesManagerSettings"] = new JsonObject { ["widgetType"] = JsonNode.Parse(widgetType) };
        }

        collection["sources"]!["items"]!.AsArray().Add(chat);
    }

    // A scene like five of hers: the chat box ("Twitch chat") on both layouts, next to the alert box, an image named
    // "Chatbox" and a chat highlight, which aren't chat boxes.
    private static JsonObject ChatBoxCollection(string? manager = "widget", string? widgetType = "6", bool chatBoxAddress = true)
    {
        var collection = Collection("Main", 2560, 1440);
        AddPhoneCanvas(collection);
        AddImages(collection, "Chatbox");
        AddChatBox(collection, "Twitch chat", manager, widgetType, chatBoxAddress);
        var highlight = Source("Chat highlight", "browser_source", new JsonObject { ["url"] = "https://streamlabs.com/widgets/chat-highlight?token=" + FakeToken, ["width"] = 400, ["height"] = 200 });
        highlight["propertiesManager"] = "widget";
        highlight["propertiesManagerSettings"] = new JsonObject { ["widgetType"] = 21 };
        collection["sources"]!["items"]!.AsArray().Add(highlight);
        var nodes = Nodes(collection);
        Horizontal(nodes[0]!.AsObject());
        foreach (var node in new[]
        {
            Horizontal(Node("item-chatbox", "src-Chatbox", x: 40, y: 40)),
            Horizontal(Node("item-chat", "src-Twitch chat", x: 1800, y: 300)),
            Horizontal(Node("item-highlight", "src-Chat highlight", x: 600, y: 900)),
            Vertical(Node("phone-alert", "src-Alert box", x: 60, y: 100)),
            Vertical(Node("phone-chatbox", "src-Chatbox", x: 10, y: 10)),
            Vertical(Node("phone-chat", "src-Twitch chat", x: 20, y: 900)),
            Vertical(Node("phone-highlight", "src-Chat highlight", x: 30, y: 400)),
        })
        {
            nodes.Add(node);
        }

        MapNodes(collection, "current", ("item-1", "phone-alert"), ("item-chatbox", "phone-chatbox"), ("item-chat", "phone-chat"), ("item-highlight", "phone-highlight"));
        return collection;
    }

    // A Streamlabs folder whose active collection, "main", is the chat box scene above.
    internal static void WriteChatBoxCollection(string slobs)
    {
        Directory.CreateDirectory(Path.Combine(slobs, "SceneCollections"));
        WriteManifest(slobs, activeId: "main");
        WriteCollection(slobs, "main", ChatBoxCollection());
    }

    private static List<JsonObject> SceneItemsOf(StreamlabsConversion conversion, string scene = "Gameplay") =>
        [.. conversion.ObsCollection["sources"]!.AsArray().OfType<JsonObject>()
            .Single(s => s["id"]!.GetValue<string>() == "scene" && s["name"]!.GetValue<string>() == scene)["settings"]!["items"]!.AsArray().OfType<JsonObject>()];

    private static string ItemName(JsonObject item) => item["name"]!.GetValue<string>();

    private static (int Left, int Top, int Right, int Bottom) Crop(JsonObject item) =>
        (item["crop_left"]!.GetValue<int>(), item["crop_top"]!.GetValue<int>(), item["crop_right"]!.GetValue<int>(), item["crop_bottom"]!.GetValue<int>());

    private static JsonObject? TikTokOf(JsonObject item) => item["private_settings"]?[EngineProtocol.TikTokArrangementKey]?.AsObject();

    // Where an item is on TikTok's picture.
    private static (double X, double Y, double ScaleX, double ScaleY, double Rotation) Placement(JsonObject item)
    {
        var transform = TikTokOf(item)!["transform"]!;
        return (transform["positionX"]!.GetValue<double>(), transform["positionY"]!.GetValue<double>(), transform["scaleX"]!.GetValue<double>(), transform["scaleY"]!.GetValue<double>(), transform["rotation"]!.GetValue<double>());
    }
}
