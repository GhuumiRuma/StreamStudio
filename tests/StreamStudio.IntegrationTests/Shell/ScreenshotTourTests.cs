using System.Text.Json.Nodes;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in tour of the new screens, for the pull request, with made-up OBS and Streamlabs files (see
/// <see cref="StudioAppTestBase"/>). Nothing is ever added, brought over or copied: every window is closed instead. The
/// only change it makes is on TikTok's picture, where the green screen sample goes in the bottom half.
/// Pictures at 1280x800 and 1920x1080.
/// </summary>
public sealed class ScreenshotTourTests : StudioAppTestBase
{
    private const string CaptureCardId = @"Sample HDR capture card:\\?\fake#capture#0";
    private const string WebcamId = @"Sample webcam:\\?\fake#webcam#0";
    private const string GreenScreenItem = "Green screen sample";
    private const string TitleItem = "Title";
    private const string TwitchLayerLabel = "Move and resize on the picture";
    private const string TikTokLayerLabel = "Move and resize on TikTok's picture";

    /// <summary>Clicks a thing under "What's in this scene", with Ctrl held or not: a plain click selects only it.</summary>
    private const string PickItemScript = """
        ([name, ctrl]) => {
            for (const li of document.querySelectorAll('li.item')) {
                if (li.querySelector('span.item-name')?.textContent.trim() !== name) continue;
                const main = li.querySelector('button.item-main');
                if (!main) return false;
                main.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, view: window, ctrlKey: !!ctrl }));
                return true;
            }
            return false;
        }
        """;

    private const string LayerLabelScript = """
        label => document.querySelector('.arrange-layer')?.getAttribute('aria-label') === label
        """;

    /// <summary>Whether these things, and only these, are selected on the picture.</summary>
    private const string PickedOnPictureScript = """
        names => {
            const labels = [...document.querySelectorAll('.arrange-layer button.arrange-box[aria-pressed="true"]')].map(el => el.getAttribute('aria-label') || '');
            return labels.length === names.length && names.every(name => labels.some(label => label.startsWith(name + ',')));
        }
        """;

    private const string PanelTitleScript = """
        text => (document.querySelector('section.arrange-tools .arrange-title')?.textContent || '').trim() === text
        """;

    private const string ToolReadyScript = """
        text => [...(document.querySelector('section.arrange-tools')?.querySelectorAll('button') ?? [])].some(el =>
            (el.getAttribute('aria-label') || (el.textContent || '').replace(/\s+/g, ' ').trim()) === text && el.getAttribute('aria-disabled') !== 'true')
        """;

    private const string ClickToolScript = """
        text => {
            const panel = document.querySelector('section.arrange-tools');
            if (!panel) return false;
            for (const el of panel.querySelectorAll('button')) {
                const label = el.getAttribute('aria-label') || (el.textContent || '').replace(/\s+/g, ' ').trim();
                if (label !== text || el.getAttribute('aria-disabled') === 'true') continue;
                el.click();
                return true;
            }
            return false;
        }
        """;

    /// <summary>Whether a thing's box starts halfway down the picture (the page draws boxes in % of the picture).</summary>
    private const string InBottomHalfScript = """
        name => [...document.querySelectorAll('.arrange-layer button.arrange-box')].some(el =>
            (el.getAttribute('aria-label') || '').startsWith(name + ',') && Math.abs(parseFloat(el.style.top) - 50) < 1)
        """;

    /// <summary>Right-clicks the middle of a thing's box on the picture, where it is on screen now.</summary>
    private const string RightClickBoxScript = """
        name => {
            for (const el of document.querySelectorAll('.arrange-layer button.arrange-box')) {
                if (!(el.getAttribute('aria-label') || '').startsWith(name + ',')) continue;
                const r = el.getBoundingClientRect();
                el.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, view: window, button: 2, clientX: r.left + r.width / 2, clientY: r.top + r.height / 2 }));
                return true;
            }
            return false;
        }
        """;

    private const string MenuOpenScript = """
        () => [...document.querySelectorAll('.ss-menu')].some(el => { try { return el.matches(':popover-open'); } catch { return false; } })
        """;

    private const string CloseMenusScript = """
        () => {
            for (const el of document.querySelectorAll('.ss-menu')) {
                try { if (el.matches(':popover-open')) el.hidePopover(); } catch { }
            }
            return true;
        }
        """;

    private const string OpenSectionScript = """
        ([text, open]) => {
            const section = [...document.querySelectorAll('section.arrange-tools details.arrange-section')]
                .find(el => el.querySelector('summary')?.textContent.trim() === text);
            if (!section) return false;
            section.open = open;
            return true;
        }
        """;

    private const string TileReadyScript = """
        title => [...document.querySelectorAll('button.add-source-tile[aria-disabled="false"] .add-source-tile-title')].some(el => el.textContent.trim() === title)
        """;

    private const string ClickTileScript = """
        title => {
            for (const tile of document.querySelectorAll('button.add-source-tile[aria-disabled="false"]')) {
                if (tile.querySelector('.add-source-tile-title')?.textContent.trim() !== title) continue;
                tile.click();
                return true;
            }
            return false;
        }
        """;

    private const string GameFormReadyScript = """
        () => {
            const form = document.querySelector('form.add-source-form');
            return !!form && !!form.querySelector('.device-select') && !form.querySelector('.device-select-loading');
        }
        """;

    private const string CameraFormReadyScript = """
        () => {
            const form = document.querySelector('form.add-source-form');
            if (!form || form.querySelector('.device-select-loading')) return false;
            const size = form.querySelector('select[id$="-camera-size"]');
            return !!form.querySelector('fieldset.add-source-device') && !!size && !size.disabled && size.options.length > 1;
        }
        """;

    private const string BringOverSettledScript = """
        () => {
            const heading = document.querySelector('h2.engine-setup-title');
            if (!heading) return false;
            const text = heading.textContent.trim();
            return text.length > 0 && !text.endsWith('…');
        }
        """;

    private const string WelcomeOfferScript = """
        () => {
            if (!document.querySelector('.welcome-engine-note')) return false;
            const labels = [...document.querySelectorAll('fluent-button, button')].map(el => (el.textContent || '').replace(/\s+/g, ' ').trim());
            return labels.includes('Copy my scenes from OBS') && labels.includes('Copy my scenes from Streamlabs');
        }
        """;

    protected override string RootPrefix => "ss040-shots-";

    [Fact(Timeout = 900000)]
    public Task TakesPicturesOfTheNewScreens() => RunAppAsync("Set STREAMSTUDIO_INTEGRATION=1 to take the pictures of the new screens.", () =>
    {
        WriteSettings();
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, ObsCollection("Stream Studio", "Welcome in!", withGaming: false).ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
        WriteFakeObs();
        WriteFakeStreamlabs();
    }, TourAsync, TestContext.Current.CancellationToken);

    private async Task TourAsync(CancellationToken ct)
    {
        await NavigateAsync("/studio");
        await WaitForAsync("() => !!document.querySelector('.studio-layout')", TimeSpan.FromSeconds(60), "the Studio page", ct);
        await WaitForAsync(ItemShownScript, TimeSpan.FromSeconds(90), "the scene to load", ct, GreenScreenItem);
        if (await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-overlay-offer", "Not now", false })) Log("Said “Not now” to the overlay offer.");
        await WaitQuietlyAsync("() => !!document.querySelector('canvas.live-picture-canvas.has-frame')", TimeSpan.FromSeconds(60), "the live picture", ct);
        await Task.Delay(1500, ct);
        await ShootAsync("01-studio", ct, settle: "() => !!document.querySelector('canvas.live-picture-canvas.has-frame')");
        await LayoutEditorShotsAsync(ct);

        Assert.True(await Page.EvaluateAsync<bool>(SelectItemScript, GreenScreenItem), "Couldn't select the green screen sample.");
        await WaitForAsync(ItemSelectedScript, TimeSpan.FromSeconds(15), "the green screen sample to be selected", ct, GreenScreenItem);
        Assert.True(await Page.EvaluateAsync<bool>(ClickItemActionScript, new object?[] { GreenScreenItem, "Effects" }), "Couldn't open Effects.");
        await WaitForAsync("() => !!document.querySelector('#effects-editor-title') && !document.querySelector('.source-settings-loading')", TimeSpan.FromSeconds(30), "the Effects window", ct);
        await Task.Delay(800, ct);
        await ShootAsync("02-effects-green-screen", ct);
        await CloseDialogAsync(ct);

        await NavigateAsync("/settings");
        await WaitForAsync("() => !!document.querySelector('article.engine-card')", TimeSpan.FromSeconds(30), "Settings → Video engine", ct);
        await Task.Delay(800, ct);
        await ShootAsync("05-settings-video-engine", ct, scrollTo: "article.engine-card");

        await NavigateAsync("/bring-over?source=obs");
        await WaitForBringOverAsync("OBS", ct);
        await ShootAsync("06-bring-over-from-obs", ct);

        await NavigateAsync("/studio");
        await WaitForAsync(ItemShownScript, TimeSpan.FromSeconds(60), "the Studio page", ct, GreenScreenItem);
        await NavigateAsync("/bring-over?source=streamlabs");
        await WaitForBringOverAsync("Streamlabs", ct);
        await ShootAsync("07-copy-from-streamlabs", ct);

        await NavigateAsync("/welcome?step=engine");
        await WaitForAsync(WelcomeOfferScript, TimeSpan.FromSeconds(30), "Welcome's offer to copy scenes", ct);
        await Task.Delay(800, ct);
        await ShootAsync("08-welcome", ct, scrollTo: ".welcome-engine-note");

        await NavigateAsync("/studio");
        await WaitForAsync(ItemShownScript, TimeSpan.FromSeconds(60), "the Studio page", ct, GreenScreenItem);
        await OpenAddDialogAsync("Game", ct);
        await WaitForAsync(GameFormReadyScript, TimeSpan.FromSeconds(30), "the list of games", ct);
        await Task.Delay(800, ct);
        await ShootAsync("03-add-game", ct);
        await CloseDialogAsync(ct);

        await OpenAddDialogAsync("Camera", ct);
        await WaitForAsync(CameraFormReadyScript, TimeSpan.FromSeconds(30), "the camera's settings", ct);
        await Task.Delay(800, ct);
        // The camera's box is taller than the window, so line up its bottom edge: that keeps "Which camera" above it in the picture.
        await ShootAsync("04-add-camera", ct, scrollTo: "form.add-source-form fieldset.add-source-device", scrollBlock: "end");
        await CloseDialogAsync(ct);
        Log("The tour is done.");
    }

    /// <summary>
    /// The layout editor: one thing selected with its handles and the panel, the panel's exact numbers, two things
    /// selected, the right-click menu, and TikTok's own picture with the sample moved to its bottom half.
    /// </summary>
    private async Task LayoutEditorShotsAsync(CancellationToken ct)
    {
        const string Settled = "() => !!document.querySelector('canvas.live-picture-canvas.has-frame')";
        Assert.True(await Page.EvaluateAsync<bool>(PickItemScript, new object?[] { GreenScreenItem, false }), "Couldn't select the green screen sample.");
        await WaitForAsync(LayerLabelScript, TimeSpan.FromSeconds(30), "the picture editor", ct, TwitchLayerLabel);
        await WaitForAsync(PickedOnPictureScript, TimeSpan.FromSeconds(15), "the green screen sample, selected on the picture", ct, new[] { GreenScreenItem });
        await WaitForAsync(PanelTitleScript, TimeSpan.FromSeconds(15), "the panel for the green screen sample", ct, $"Arrange “{GreenScreenItem}”");
        await Task.Delay(800, ct);
        await ShootAsync("09-move-and-resize", ct, scrollTo: ".studio-picture", settle: Settled, scrollBlock: "start");
        Assert.True(await Page.EvaluateAsync<bool>(OpenSectionScript, new object?[] { "Exact position and size", true }), "Couldn't open “Exact position and size”.");
        await Task.Delay(300, ct);
        await ShootAsync("10-exact-numbers", ct, scrollTo: "section.arrange-tools", scrollBlock: "end");
        await Page.EvaluateAsync<bool>(OpenSectionScript, new object?[] { "Exact position and size", false });

        Assert.True(await Page.EvaluateAsync<bool>(PickItemScript, new object?[] { TitleItem, true }), "Couldn't Ctrl+click the title.");
        await WaitForAsync(PickedOnPictureScript, TimeSpan.FromSeconds(15), "the sample and the title, both selected on the picture", ct, new[] { GreenScreenItem, TitleItem });
        await WaitForAsync(PanelTitleScript, TimeSpan.FromSeconds(15), "the panel for both", ct, "2 things selected");
        await Task.Delay(800, ct);
        await ShootAsync("11-several-selected", ct, scrollTo: ".studio-picture", settle: Settled, scrollBlock: "start");

        // The menu opens where the mouse is, so it's opened again at each size.
        await ShootAsync("12-right-click-menu", ct, scrollTo: ".studio-picture", settle: Settled, scrollBlock: "start", stage: async () =>
        {
            Assert.True(await Page.EvaluateAsync<bool>(RightClickBoxScript, GreenScreenItem), "Couldn't right-click the green screen sample.");
            await WaitForAsync(MenuOpenScript, TimeSpan.FromSeconds(10), "the right-click menu", ct);
            await Task.Delay(400, ct);
        });
        await Page.EvaluateAsync<bool>(CloseMenusScript);
        await WaitForAsync("() => !(" + MenuOpenScript + ")()", TimeSpan.FromSeconds(10), "the menu to close", ct);

        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-picture-choice", "TikTok", false }), "Couldn't switch to TikTok's picture.");
        await WaitForAsync(LayerLabelScript, TimeSpan.FromSeconds(30), "TikTok's picture", ct, TikTokLayerLabel);
        Assert.True(await Page.EvaluateAsync<bool>(PickItemScript, new object?[] { GreenScreenItem, false }), "Couldn't select only the green screen sample.");
        await WaitForAsync(PanelTitleScript, TimeSpan.FromSeconds(15), "the TikTok panel for the green screen sample", ct, $"Arrange “{GreenScreenItem}” for TikTok");
        await WaitForAsync(ToolReadyScript, TimeSpan.FromSeconds(30), "“Bottom half”", ct, "Bottom half");
        Assert.True(await Page.EvaluateAsync<bool>(ClickToolScript, "Bottom half"), "Couldn't use “Bottom half”.");
        await WaitForAsync(InBottomHalfScript, TimeSpan.FromSeconds(15), "the sample in the bottom half of TikTok's picture", ct, GreenScreenItem);
        await Task.Delay(1500, ct);
        await ShootAsync("13-tiktok-picture", ct, scrollTo: ".studio-picture", settle: Settled, scrollBlock: "start");

        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-picture-choice", "Twitch", false }), "Couldn't switch back to Twitch's picture.");
        await WaitForAsync(LayerLabelScript, TimeSpan.FromSeconds(30), "Twitch's picture", ct, TwitchLayerLabel);
    }

    private async Task OpenAddDialogAsync(string tile, CancellationToken ct)
    {
        await WaitForAsync("() => !document.querySelector('button.studio-dialog-close')", TimeSpan.FromSeconds(15), "the last window to close", ct);
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".scene-items-add", "Add a source", false }), "Couldn't click “Add a source”.");
        await WaitForAsync(TileReadyScript, TimeSpan.FromSeconds(30), $"the “{tile}” choice", ct, tile);
        Assert.True(await Page.EvaluateAsync<bool>(ClickTileScript, tile), $"Couldn't pick “{tile}”.");
        await WaitForAsync("() => !!document.querySelector('form.add-source-form')", TimeSpan.FromSeconds(30), $"the “{tile}” settings", ct);
    }

    private async Task WaitForBringOverAsync(string from, CancellationToken ct)
    {
        await WaitForAsync(BringOverSettledScript, TimeSpan.FromSeconds(60), $"the list of things from {from}", ct);
        var heading = await Page.EvaluateAsync<string>("() => document.querySelector('h2.engine-setup-title')?.textContent.trim() ?? ''");
        if (heading != "Choose what to bring over")
        {
            var problem = await Page.EvaluateAsync<string>("() => [...document.querySelectorAll('.ss-problem, [role=alert]')].map(e => e.textContent.trim()).join(' | ').slice(0, 400)");
            Assert.Fail($"Bringing things over from {from} stopped at “{heading}”. {problem}");
        }

        await WaitForAsync("() => document.querySelectorAll('.bring-change').length > 0", TimeSpan.FromSeconds(15), $"the changes from {from}", ct);
        await Task.Delay(800, ct);
    }

    /// <summary>A made-up OBS install: one scene collection with Stream Studio's two scenes (one title changed) and a new "Gaming" scene.</summary>
    private void WriteFakeObs()
    {
        var scenes = Path.Combine(FakeObsFolder, "basic", "scenes");
        var profile = Path.Combine(FakeObsFolder, "basic", "profiles", "Streaming");
        Directory.CreateDirectory(scenes);
        Directory.CreateDirectory(profile);
        const string Basic = "[Basic]\r\nProfile=Streaming\r\nProfileDir=Streaming\r\nSceneCollection=My scenes\r\nSceneCollectionFile=My_scenes\r\n";
        File.WriteAllText(Path.Combine(FakeObsFolder, "global.ini"), Basic);
        File.WriteAllText(Path.Combine(FakeObsFolder, "user.ini"), Basic);
        File.WriteAllText(Path.Combine(profile, "basic.ini"), "[General]\r\nName=Streaming\r\n\r\n[Video]\r\nBaseCX=1920\r\nBaseCY=1080\r\nOutputCX=1920\r\nOutputCY=1080\r\nFPSType=0\r\nFPSCommon=30\r\n");
        File.WriteAllText(Path.Combine(scenes, "My_scenes.json"), ObsCollection("My scenes", "Welcome in, friends!", withGaming: true).ToJsonString(Indented));
    }

    /// <summary>A made-up Streamlabs collection on a 2560x1440 canvas, with widgets (made-up token), a vertical-layout copy and sound channels.</summary>
    private void WriteFakeStreamlabs()
    {
        var folder = Path.Combine(FakeStreamlabsFolder, "SceneCollections");
        Directory.CreateDirectory(folder);
        var manifest = new JsonObject
        {
            ["activeId"] = "main",
            ["collections"] = new JsonArray(new JsonObject { ["id"] = "main", ["name"] = "Main", ["deleted"] = false, ["modified"] = "2026-02-01T00:00:00Z" }),
        };
        File.WriteAllText(Path.Combine(folder, "manifest.json"), manifest.ToJsonString(Indented));
        File.WriteAllText(Path.Combine(folder, "main.json"), StreamlabsCollection().ToJsonString(Indented));
    }

    private JsonObject ObsCollection(string name, string title, bool withGaming)
    {
        static JsonObject Item(string source, int id, double x, double y, double scale = 1.0) => new()
        {
            ["name"] = source,
            ["id"] = id,
            ["visible"] = true,
            ["locked"] = false,
            ["pos"] = new JsonObject { ["x"] = x, ["y"] = y },
            ["scale"] = new JsonObject { ["x"] = scale, ["y"] = scale },
            ["rot"] = 0.0,
            ["align"] = 5,
            ["bounds_type"] = 0,
            ["bounds_align"] = 0,
            ["bounds"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
        };

        static JsonObject Source(string id, string versionedId, string name, JsonObject settings) => new()
        {
            ["id"] = id,
            ["versioned_id"] = versionedId,
            ["name"] = name,
            ["enabled"] = true,
            ["settings"] = settings,
        };

        static JsonObject Scene(string name, params JsonObject[] items) =>
            Source("scene", "scene", name, new JsonObject { ["id_counter"] = items.Length, ["custom_size"] = false, ["items"] = new JsonArray(items) });

        static JsonObject Font() => new() { ["face"] = "Segoe UI", ["size"] = 96, ["style"] = "Bold", ["flags"] = 1 };

        var greenScreen = Source("image_source", "image_source", GreenScreenItem, new JsonObject { ["file"] = Path.Combine(MediaFolder, "green-screen-sample.png") });
        greenScreen["filters"] = new JsonArray(new JsonObject
        {
            ["id"] = "chroma_key_filter",
            ["versioned_id"] = "chroma_key_filter_v2",
            ["name"] = "Green screen",
            ["enabled"] = true,
            ["settings"] = new JsonObject { ["key_color_type"] = "green", ["similarity"] = 420, ["smoothness"] = 60, ["spill"] = 100 },
        });

        var sources = new JsonArray(
            Source("color_source", "color_source_v3", "Background", new JsonObject { ["color"] = 0xFF401C24L, ["width"] = 1920, ["height"] = 1080 }),
            greenScreen,
            Source("text_gdiplus", "text_gdiplus_v3", "Title", new JsonObject { ["text"] = title, ["font"] = Font() }),
            Source("text_gdiplus", "text_gdiplus_v3", "Starting soon text", new JsonObject { ["text"] = "Starting soon", ["font"] = Font() }),
            Source("ffmpeg_source", "ffmpeg_source", "Music", new JsonObject { ["local_file"] = Path.Combine(MediaFolder, "music.wav"), ["is_local_file"] = true, ["looping"] = true }),
            Scene("Just chatting", Item("Background", 1, 0, 0), Item(GreenScreenItem, 2, 1180, 360), Item("Title", 3, 80, 80), Item("Music", 4, 0, 0)),
            Scene("Starting soon", Item("Background", 1, 0, 0), Item("Starting soon text", 2, 80, 460)));
        var order = new JsonArray(new JsonObject { ["name"] = "Just chatting" }, new JsonObject { ["name"] = "Starting soon" });
        var collection = new JsonObject
        {
            ["name"] = name,
            ["current_scene"] = "Just chatting",
            ["current_program_scene"] = "Just chatting",
            ["current_transition"] = "Fade",
            ["transition_duration"] = 300,
            ["scene_order"] = order,
            ["groups"] = new JsonArray(),
            ["sources"] = sources,
        };

        if (withGaming)
        {
            sources.Add(Source("game_capture", "game_capture", "Game", new JsonObject { ["capture_mode"] = "window", ["window"] = "Sample Game:SampleGameWindow:samplegame.exe", ["priority"] = 2 }));
            sources.Add(Source("dshow_input", "dshow_input", "Capture card", new JsonObject { ["video_device_id"] = CaptureCardId, ["audio_output_mode"] = 0 }));
            sources.Add(Source("dshow_input", "dshow_input", "Webcam", new JsonObject { ["video_device_id"] = WebcamId }));
            sources.Add(Scene("Gaming", Item("Game", 1, 0, 0), Item("Capture card", 2, 0, 0), Item("Webcam", 3, 1440, 810, 0.25)));
            order.Add(new JsonObject { ["name"] = "Gaming" });
            collection["DesktopAudioDevice1"] = Source("wasapi_output_capture", "wasapi_output_capture", "Desktop Audio", new JsonObject { ["device_id"] = "default" });
            var mic = Source("wasapi_input_capture", "wasapi_input_capture", "Mic/Aux", new JsonObject { ["device_id"] = "default" });
            mic["filters"] = new JsonArray(new JsonObject
            {
                ["id"] = "noise_suppress_filter",
                ["versioned_id"] = "noise_suppress_filter_v2",
                ["name"] = "Noise suppression",
                ["enabled"] = true,
                ["settings"] = new JsonObject(),
            });
            collection["AuxAudioDevice1"] = mic;
        }

        return collection;
    }

    private JsonObject StreamlabsCollection()
    {
        static JsonObject Source(string name, string type, JsonObject settings, int? widgetType = null, int? channel = null, JsonObject[]? filters = null)
        {
            var source = new JsonObject { ["id"] = "src-" + name, ["name"] = name, ["type"] = type, ["settings"] = settings };
            if (channel is { } c) source["channel"] = c;
            if (widgetType is { } w) source["propertiesManagerSettings"] = new JsonObject { ["widgetType"] = w };
            if (filters is not null) source["filters"] = new JsonObject { ["items"] = new JsonArray(filters) };
            return source;
        }

        static JsonObject Filter(string name, string type, JsonObject settings) => new() { ["name"] = name, ["type"] = type, ["settings"] = settings, ["enabled"] = true };

        static JsonObject Node(string id, string source, double x, double y, double scale = 1.0, string? display = null)
        {
            var node = new JsonObject { ["id"] = id, ["sourceId"] = "src-" + source, ["sceneNodeType"] = "item", ["x"] = x, ["y"] = y, ["scaleX"] = scale, ["scaleY"] = scale, ["visible"] = true, ["locked"] = false };
            if (display is not null) node["display"] = display;
            return node;
        }

        static JsonObject Scene(string id, string name, params JsonObject[] nodes) => new() { ["id"] = id, ["name"] = name, ["sceneItems"] = new JsonObject { ["items"] = new JsonArray(nodes) } };

        return new JsonObject
        {
            ["baseResolution"] = new JsonObject { ["baseWidth"] = 2560, ["baseHeight"] = 1440 },
            ["nodeMap"] = new JsonObject { ["scene-1"] = new JsonObject { ["item-alert"] = "item-alert-v" } },
            ["sources"] = new JsonObject
            {
                ["items"] = new JsonArray(
                    Source("Alert box", "browser_source", new JsonObject { ["url"] = "https://streamlabs.com/alert-box/v3/" + FakeToken, ["width"] = 800, ["height"] = 600 }, widgetType: 0),
                    Source("Chat box", "browser_source", new JsonObject { ["url"] = "https://streamlabs.com/widgets/chat-box/v1/" + FakeToken, ["width"] = 600, ["height"] = 900 }, widgetType: 6),
                    Source("Viewer count", "browser_source", new JsonObject { ["url"] = "https://streamlabs.com/widgets/viewer-count?token=" + FakeToken, ["width"] = 400, ["height"] = 100 }, widgetType: 9),
                    Source("Emote wall", "browser_source", new JsonObject { ["url"] = "https://streamlabs.com/widgets/emote-wall?token=" + FakeToken, ["width"] = 2560, ["height"] = 1440 }, widgetType: 16),
                    Source("Game", "screen_capture", new JsonObject { ["capture_source_list"] = "game:1" }),
                    Source("Capture card", "dshow_input", new JsonObject { ["video_device_id"] = CaptureCardId, ["audio_output_mode"] = 0 }),
                    Source("Webcam", "dshow_input", new JsonObject { ["video_device_id"] = WebcamId }, filters:
                    [
                        Filter("Green screen", "chroma_key_filter_v2", new JsonObject { ["key_color_type"] = "green" }),
                        Filter("Crop", "crop_filter", new JsonObject { ["left"] = 80, ["right"] = 80 }),
                    ]),
                    Source("Color", "color_source_v3", new JsonObject { ["color"] = 0xFF336699L, ["width"] = 2560, ["height"] = 1440 }),
                    Source("BRB text", "text_gdiplus_v3", new JsonObject { ["text"] = "Be right back" }),
                    Source("Logo", "image_source", new JsonObject { ["file"] = Path.Combine(MediaFolder, "logo.png") }),
                    Source("Desktop Audio", "wasapi_output_capture", new JsonObject { ["device_id"] = "default" }, channel: 1),
                    Source("Mic", "wasapi_input_capture", new JsonObject { ["device_id"] = "{0.0.1.00000000}.{fake-mic}" }, channel: 3, filters: [Filter("Noise suppression", "noise_suppress_filter_v2", new JsonObject())])),
            },
            ["scenes"] = new JsonObject
            {
                ["items"] = new JsonArray(
                    Scene("scene-1", "Gaming",
                        Node("item-game", "Game", 0, 0),
                        Node("item-cam", "Webcam", 2040, 1130, 0.25),
                        Node("item-alert", "Alert box", 880, 100),
                        Node("item-chat", "Chat box", 1940, 80),
                        Node("item-viewers", "Viewer count", 40, 40),
                        Node("item-emotes", "Emote wall", 0, 0),
                        Node("item-alert-v", "Alert box", 0, 0, display: "vertical")),
                    Scene("scene-2", "Console",
                        Node("item-card", "Capture card", 0, 0, 4.0 / 3.0),
                        Node("item-cam2", "Webcam", 2040, 1130, 0.25)),
                    Scene("scene-3", "Be right back",
                        Node("item-color", "Color", 0, 0),
                        Node("item-brb", "BRB text", 880, 640),
                        Node("item-logo", "Logo", 1216, 400))),
            },
        };
    }
}
