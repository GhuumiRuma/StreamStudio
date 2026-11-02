using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using StreamStudio.Core.Obs;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end test of Stream quality on the Settings page, in the real, built app with the built-in engine (see
/// <see cref="StudioAppTestBase"/>). It checks the four choices in order; that Sharp and smooth (1080p at 60 frames a
/// second, 6000 kbps) is marked "Best fit" when a graphics card makes the video and "Your PC may not keep up" when the
/// processor (x264) does; that nothing changes until she agrees to the list of changes; that the engine really switches
/// to 60 frames a second (and back); that there are no "OBS" words; and that no page says "Something went wrong".
/// Nothing goes live: no stream starts, and the engine's graphics-card encoder plugin is stubbed.
/// </summary>
public sealed class StreamQualityE2ETests : StudioAppTestBase
{
    private const string SkipReason = "Set STREAMSTUDIO_INTEGRATION=1 to test Stream quality in the real app.";
    private const string TwitchNote = "Every platform gets this same video. Twitch's rules say Twitch must get the same or better quality, so Stream Studio passes it through unchanged.";
    private const string CautionChip = "Your PC may not keep up";
    private const string BestFitChip = "Best fit";
    private const string InUseChip = "In use";

    /// <summary>Everything the Stream quality panel shows, as JSON, or '' when it isn't on the page.</summary>
    private const string PanelScript = """
        () => {
            const panel = document.querySelector('section.quality-panel');
            if (!panel) return '';
            const text = el => (el?.textContent || '').replace(/\s+/g, ' ').trim();
            const own = el => [...(el?.childNodes || [])].filter(n => n.nodeType === Node.TEXT_NODE).map(n => n.textContent).join(' ').replace(/\s+/g, ' ').trim();
            const message = panel.querySelector('[role=alert]');
            return JSON.stringify({
                now: [...panel.querySelectorAll('ul.quality-now > li')].map(text),
                warnings: [...panel.querySelectorAll('.ss-warning')].map(text),
                presets: [...panel.querySelectorAll('button.quality-preset')].map(b => ({
                    title: own(b.querySelector('.quality-preset-title')),
                    inUse: b.classList.contains('in-use'),
                    pressed: b.getAttribute('aria-pressed') || '',
                    disabled: b.disabled,
                    chips: [...b.querySelectorAll('.quality-preset-title > span')].map(text),
                    short: text(b.querySelector('.quality-preset-short')),
                    description: text(b.querySelector('.quality-preset-desc')),
                })),
                message: text(message?.querySelector('span')),
                messageOk: !!message && message.classList.contains('ss-note'),
                busy: !!panel.querySelector('p.quality-loading'),
                all: text(panel),
            });
        }
        """;

    /// <summary>The open window's title, words, list of changes, notes and buttons, as JSON, or '' when none is open.</summary>
    private const string DialogScript = """
        () => {
            const dialog = document.querySelector('.studio-dialog-inner');
            if (!dialog) return '';
            const text = el => (el?.textContent || '').replace(/\s+/g, ' ').trim();
            return JSON.stringify({
                title: text(dialog.querySelector('.studio-dialog-title')),
                intro: text(dialog.querySelector('.studio-dialog-body p:not(.ss-field-hint)')),
                changes: [...dialog.querySelectorAll('ul.quality-changes > li')].map(text),
                notes: [...dialog.querySelectorAll('.studio-dialog-body p.ss-field-hint')].map(text),
                buttons: [...dialog.querySelectorAll('.studio-dialog-foot fluent-button, .studio-dialog-foot button')].map(text),
                all: text(dialog),
            });
        }
        """;

    private const string ChoosePresetScript = """
        title => {
            for (const b of document.querySelectorAll('section.quality-panel button.quality-preset')) {
                const own = [...b.querySelector('.quality-preset-title').childNodes].filter(n => n.nodeType === Node.TEXT_NODE).map(n => n.textContent).join(' ').replace(/\s+/g, ' ').trim();
                if (own !== title || b.disabled) continue;
                b.click();
                return true;
            }
            return false;
        }
        """;

    /// <summary>The layout's “Something went wrong on this page.”</summary>
    private const string ErrorPageScript = "() => !!document.querySelector('section.page-error')";

    private const string PresetsSelector = "section.quality-panel ul.quality-presets";

    private static readonly string[] Titles = [ObsQualityPreset.Recommended.Title, ObsQualityPreset.SharpSmooth.Title, ObsQualityPreset.Smooth.Title, ObsQualityPreset.Light.Title];
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    protected override string RootPrefix => "ss070-quality-";

    /// <summary>Her PC: the engine's own settings (1080p at 30, 6000 kbps) and a graphics card (NVIDIA) making the video.</summary>
    [Fact(Timeout = 600000)]
    public async Task GraphicsCardMarksSharpAndSmoothBestFitAndSwitchesTo60FramesASecond()
    {
        await RunAppAsync(SkipReason, () => Prepare(EngineSettings("nvenc", null)), BestFitAsync, TestContext.Current.CancellationToken);
    }

    /// <summary>The processor (x264) making the video, at 1080p at 30 and 2500 kbps (no preset in use).</summary>
    [Fact(Timeout = 600000)]
    public async Task ProcessorEncoderGetsThePlainCaution()
    {
        await RunAppAsync(SkipReason, () => Prepare(EngineSettings("x264", 2500), relayKbps: 2500), CautionAsync, TestContext.Current.CancellationToken);
    }

    private async Task BestFitAsync(CancellationToken ct)
    {
        var panel = await OpenPanelAsync(ct);
        AssertPresets(panel);
        AssertInUse(panel, ObsQualityPreset.Recommended);
        Assert.Contains(panel.Now, line => line.StartsWith("Picture:", StringComparison.Ordinal) && line.EndsWith("30 frames a second", StringComparison.Ordinal));
        Assert.Contains("Encoder: ", string.Join('\n', panel.Now), StringComparison.Ordinal);
        Assert.Equal([BestFitChip], Preset(panel, ObsQualityPreset.SharpSmooth).Chips);
        Assert.Empty(Preset(panel, ObsQualityPreset.Smooth).Chips);
        Assert.Empty(Preset(panel, ObsQualityPreset.Light).Chips);
        Assert.Empty(panel.Warnings);
        Assert.DoesNotContain(CautionChip, panel.All, StringComparison.Ordinal);
        AssertNoObsWords(panel.All, "the Stream quality panel");
        Log("Recommended is in use, and Sharp and smooth is marked Best fit with no caution.");
        await ShootAsync("070-01-stream-quality-best-fit", ct, scrollTo: PresetsSelector);

        // Nothing changes until she agrees: Cancel leaves the engine at 30 frames a second.
        var plan = await ChooseAsync(ObsQualityPreset.SharpSmooth, ct);
        Assert.Equal("Use Sharp and smooth?", plan.Title);
        Assert.Equal($"Stream Studio will send {ObsQualityPreset.SharpSmooth.Short} with a keyframe every 2 seconds. Here's what changes:", plan.Intro);
        Assert.Equal(["Frames a second: 30 → 60"], plan.Changes);
        Assert.Equal([TwitchNote], plan.Notes);
        Assert.Equal(["Cancel", "Apply"], plan.Buttons);
        AssertNoObsWords(plan.All, "the list of changes");
        await ShootAsync("070-02-sharp-and-smooth-plan", ct);
        await ClickDialogButtonAsync("Cancel", ct);
        panel = await WaitForPanelAsync(p => !p.Busy, "the panel after Cancel", ct);
        AssertInUse(panel, ObsQualityPreset.Recommended);
        Assert.Equal(30, EngineFps(ReadJson(Paths.EngineSettingsFile)) ?? 30);
        Log("Cancel changed nothing.");

        // Agreeing switches the engine to 60 frames a second; the bitrate stays 6000 kbps.
        panel = await ApplyAsync(ObsQualityPreset.SharpSmooth, ct);
        Assert.Equal([InUseChip], Preset(panel, ObsQualityPreset.SharpSmooth).Chips);
        Assert.Empty(Preset(panel, ObsQualityPreset.Recommended).Chips);
        Assert.Contains(panel.Now, line => line.StartsWith("Picture:", StringComparison.Ordinal) && line.EndsWith("60 frames a second", StringComparison.Ordinal));
        Assert.Empty(panel.Warnings);
        AssertNoObsWords(panel.All, "the Stream quality panel");
        var engine = await WaitForEngineAsync(e => EngineFps(e) == 60, "the engine to save 60 frames a second", ct);
        AssertVideo(engine, 1920, 1080);
        Assert.Equal(6000, EngineKbps(engine) ?? 6000);
        Assert.Equal(6000, await WaitForRelayKbpsAsync(6000, ct));
        await ShootAsync("070-03-sharp-and-smooth-in-use", ct, scrollTo: PresetsSelector);

        // Going back is the same few clicks.
        plan = await ChooseAsync(ObsQualityPreset.Recommended, ct);
        Assert.Equal(["Frames a second: 60 → 30"], plan.Changes);
        Assert.Equal([TwitchNote], plan.Notes);
        panel = await ConfirmAsync(ObsQualityPreset.Recommended, ct);
        Assert.Equal([BestFitChip], Preset(panel, ObsQualityPreset.SharpSmooth).Chips);
        engine = await WaitForEngineAsync(e => EngineFps(e) == 30, "the engine to save 30 frames a second", ct);
        AssertVideo(engine, 1920, 1080);
        Assert.Equal(6000, await WaitForRelayKbpsAsync(6000, ct));
        Log("Recommended put the engine back to 30 frames a second.");
        await AssertNoPageErrorsAsync();
    }

    private async Task CautionAsync(CancellationToken ct)
    {
        var caution = ObsQuality.ProcessorCaution(ObsQuality.PictureText(1920, 1080, 60));
        var panel = await OpenPanelAsync(ct);
        AssertPresets(panel);
        Assert.DoesNotContain(panel.Presets, p => p.InUse);
        Assert.Equal([CautionChip], Preset(panel, ObsQualityPreset.SharpSmooth).Chips);
        Assert.Empty(Preset(panel, ObsQualityPreset.Recommended).Chips);
        Assert.Empty(Preset(panel, ObsQualityPreset.Smooth).Chips);
        Assert.Empty(Preset(panel, ObsQualityPreset.Light).Chips);
        Assert.DoesNotContain(BestFitChip, panel.All, StringComparison.Ordinal);
        Assert.Empty(panel.Warnings);
        AssertNoObsWords(panel.All, "the Stream quality panel");
        Log("With the processor making the video, only Sharp and smooth says “Your PC may not keep up”.");
        await ShootAsync("070-04-processor-caution", ct, scrollTo: PresetsSelector);

        var plan = await ChooseAsync(ObsQualityPreset.SharpSmooth, ct);
        Assert.Equal(["Frames a second: 30 → 60", "Bitrate: 2500 kbps → 6000 kbps"], plan.Changes);
        Assert.Equal([caution, TwitchNote], plan.Notes);
        AssertNoObsWords(plan.All, "the list of changes");
        await ShootAsync("070-05-processor-plan", ct);

        panel = await ConfirmAsync(ObsQualityPreset.SharpSmooth, ct);
        Assert.Equal([InUseChip, CautionChip], Preset(panel, ObsQualityPreset.SharpSmooth).Chips);
        Assert.Equal([caution], panel.Warnings);
        AssertNoObsWords(panel.All, "the Stream quality panel");
        var engine = await WaitForEngineAsync(e => EngineFps(e) == 60 && EngineKbps(e) == 6000, "the engine to save 60 frames a second and 6000 kbps", ct);
        AssertVideo(engine, 1920, 1080);
        Assert.Equal("x264", ProfileValue(engine, "SimpleOutput", "StreamEncoder"));
        Assert.Equal(6000, await WaitForRelayKbpsAsync(6000, ct));
        Log("Sharp and smooth is in use with the plain caution; the engine sends 60 frames a second at 6000 kbps and still uses x264.");
        await ShootAsync("070-06-processor-in-use", ct, scrollTo: "section.quality-panel");

        // Smooth motion (720p at 60) is no more work than 1080p at 30, so the caution goes away.
        panel = await ApplyAsync(ObsQualityPreset.Smooth, ct);
        Assert.Empty(panel.Warnings);
        Assert.Equal([CautionChip], Preset(panel, ObsQualityPreset.SharpSmooth).Chips);
        engine = await WaitForEngineAsync(e => EngineFps(e) == 60 && EngineKbps(e) == 4500, "the engine to save 720p at 60 and 4500 kbps", ct);
        AssertVideo(engine, 1280, 720);
        Assert.Equal(4500, await WaitForRelayKbpsAsync(4500, ct));
        await AssertNoPageErrorsAsync();
    }

    private void Prepare(JsonObject engineSettings, int? relayKbps = null)
    {
        WriteSettings(s =>
        {
            if (relayKbps is { } kbps) s.Relay.ObsVideoBitrateKbps = kbps;
        });
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, engineSettings.ToJsonString(Indented));
    }

    /// <summary>
    /// The engine's settings with only the encoder (and maybe the bitrate) set, so the picture is the engine's own default
    /// (1920 × 1080 at 30) when there's no bitrate, like a PC that hasn't changed anything.
    /// </summary>
    private static JsonObject EngineSettings(string encoder, int? kbps)
    {
        var simple = new JsonObject { ["StreamEncoder"] = encoder };
        var settings = new JsonObject
        {
            ["version"] = 1,
            ["profile"] = new JsonObject { ["Output"] = new JsonObject { ["Mode"] = "Simple" }, ["SimpleOutput"] = simple },
            ["studioMode"] = false,
        };
        if (kbps is { } value)
        {
            simple["VBitrate"] = value.ToString(CultureInfo.InvariantCulture);
            settings["video"] = new JsonObject { ["baseWidth"] = 1920, ["baseHeight"] = 1080, ["outputWidth"] = 1920, ["outputHeight"] = 1080, ["fpsNumerator"] = 30, ["fpsDenominator"] = 1 };
        }

        return settings;
    }

    private async Task<PanelView> OpenPanelAsync(CancellationToken ct)
    {
        await NavigateAsync("/settings");
        return await WaitForPanelAsync(
            p => p.Now.Length > 0 && p.Presets.Length == Titles.Length && p.Presets.All(b => !b.Disabled) && !p.Busy,
            "Stream quality to read the engine's settings",
            ct,
            TimeSpan.FromSeconds(120));
    }

    private async Task<DialogView> ChooseAsync(ObsQualityPreset preset, CancellationToken ct)
    {
        Assert.True(await Page.EvaluateAsync<bool>(ChoosePresetScript, preset.Title), $"Couldn't pick {preset.Title}.");
        var dialog = await WaitForDialogAsync(d => d.Buttons.Length > 0, $"the list of changes for {preset.Title}", ct);
        Log($"Picked {preset.Title}: {string.Join("; ", dialog.Changes)}");
        return dialog;
    }

    private async Task<PanelView> ApplyAsync(ObsQualityPreset preset, CancellationToken ct)
    {
        await ChooseAsync(preset, ct);
        return await ConfirmAsync(preset, ct);
    }

    private async Task<PanelView> ConfirmAsync(ObsQualityPreset preset, CancellationToken ct)
    {
        await ClickDialogButtonAsync("Apply", ct);
        var panel = await WaitForPanelAsync(p => !p.Busy && p.Message.Length > 0, $"{preset.Title} to be set up", ct, TimeSpan.FromSeconds(60));
        Assert.True(panel.MessageOk, $"Setting up {preset.Title} failed: {panel.Message}");
        Assert.Equal($"Done. Stream Studio now sends {preset.Short} with a keyframe every 2 seconds. Twitch gets this quality unchanged.", panel.Message);
        AssertInUse(panel, preset);
        Log($"{preset.Title} is in use.");
        return panel;
    }

    private async Task ClickDialogButtonAsync(string text, CancellationToken ct)
    {
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, new object?[] { ".studio-dialog-foot", text, false }), $"Couldn't press {text}.");
        await WaitForAsync("() => !document.querySelector('.studio-dialog-inner')", TimeSpan.FromSeconds(15), "the window to close", ct);
    }

    private static void AssertPresets(PanelView panel)
    {
        Assert.Equal(Titles, panel.Presets.Select(p => p.Title));
        var sharp = Preset(panel, ObsQualityPreset.SharpSmooth);
        Assert.Equal("1080p · 60 fps · 6000 kbps", sharp.Short);
        Assert.Equal("1080p, 60 frames a second, 6000 kbps. Sharp and smooth for games. Best with a graphics card.", sharp.Description);
    }

    private static void AssertInUse(PanelView panel, ObsQualityPreset preset)
    {
        Assert.Equal([preset.Title], panel.Presets.Where(p => p.InUse).Select(p => p.Title));
        Assert.Equal([preset.Title], panel.Presets.Where(p => p.Pressed == "true").Select(p => p.Title));
        Assert.Contains(InUseChip, Preset(panel, preset).Chips);
    }

    private static PresetView Preset(PanelView panel, ObsQualityPreset preset) => panel.Presets.Single(p => p.Title == preset.Title);

    private static void AssertNoObsWords(string text, string where) =>
        Assert.False(Regex.IsMatch(text, @"\bOBS\b"), $"{where} says “OBS” with the built-in engine.");

    private async Task<PanelView> WaitForPanelAsync(Func<PanelView, bool> done, string what, CancellationToken ct, TimeSpan? timeout = null)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var json = await Page.EvaluateAsync<string>(PanelScript);
            var panel = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<PanelView>(json, Web);
            if (panel is not null && done(panel)) return panel;
            if (watch.Elapsed > (timeout ?? TimeSpan.FromSeconds(20)))
            {
                throw new TimeoutException($"Timed out waiting for {what}. The panel: {(panel is null ? "not on the page" : json)}\n{AppLogTail(15)}");
            }

            await Task.Delay(200, ct);
        }
    }

    private async Task<DialogView> WaitForDialogAsync(Func<DialogView, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var json = await Page.EvaluateAsync<string>(DialogScript);
            var dialog = string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<DialogView>(json, Web);
            if (dialog is not null && done(dialog)) return dialog;
            if (watch.Elapsed > TimeSpan.FromSeconds(15))
            {
                throw new TimeoutException($"Timed out waiting for {what}. The window: {(dialog is null ? "not open" : json)}\n{AppLogTail(15)}");
            }

            await Task.Delay(200, ct);
        }
    }

    private async Task<JsonObject> WaitForEngineAsync(Func<JsonObject, bool> done, string what, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var engine = ReadJson(Paths.EngineSettingsFile);
            if (engine is not null && done(engine)) return engine;
            if (watch.Elapsed > TimeSpan.FromSeconds(15))
            {
                throw new TimeoutException($"Timed out waiting for {what}. The engine's picture: {engine?["video"]?.ToJsonString() ?? "none"}, bitrate: {(engine is null ? null : EngineKbps(engine))}");
            }

            await Task.Delay(200, ct);
        }
    }

    /// <summary>The bitrate Stream Studio keeps for the relay (TikTok's picture never gets more than this).</summary>
    private async Task<int?> WaitForRelayKbpsAsync(int expected, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var settings = ReadJson(Paths.SettingsFile);
            var relay = settings is null ? null : Property(settings, "Relay") as JsonObject;
            var kbps = relay is not null && Property(relay, "ObsVideoBitrateKbps") is JsonValue value && value.TryGetValue(out int number) ? number : (int?)null;
            if (kbps == expected || watch.Elapsed > TimeSpan.FromSeconds(10)) return kbps;
            await Task.Delay(200, ct);
        }
    }

    private static JsonObject? ReadJson(string path)
    {
        try
        {
            return File.Exists(path) ? JsonNode.Parse(QuitPathsFixture.ReadShared(path)) as JsonObject : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }

    private static JsonNode? Property(JsonObject obj, string name) =>
        obj.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static string? ProfileValue(JsonObject engine, string category, string name) =>
        engine["profile"]?[category]?[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static int? EngineKbps(JsonObject engine) =>
        int.TryParse(ProfileValue(engine, "SimpleOutput", "VBitrate"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var kbps) ? kbps : null;

    private static int? EngineFps(JsonObject? engine) =>
        engine?["video"] is JsonObject video && video["fpsNumerator"]?.GetValue<int>() is { } numerator && video["fpsDenominator"]?.GetValue<int>() is { } denominator && denominator > 0
            ? numerator / denominator
            : null;

    private static void AssertVideo(JsonObject engine, int width, int height)
    {
        var video = Assert.IsType<JsonObject>(engine["video"]);
        Assert.Equal(1920, video["baseWidth"]?.GetValue<int>());
        Assert.Equal(1080, video["baseHeight"]?.GetValue<int>());
        Assert.Equal(width, video["outputWidth"]?.GetValue<int>());
        Assert.Equal(height, video["outputHeight"]?.GetValue<int>());
    }

    private async Task AssertNoPageErrorsAsync()
    {
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), "“Something went wrong on this page.” is showing.\n" + AppLogTail(15));
        var logs = new DirectoryInfo(Paths.LogsDir);
        var errors = logs.Exists
            ? logs.GetFiles().SelectMany(f => QuitPathsFixture.ReadShared(f.FullName).Split('\n'))
                .Where(line => line.Contains(" ERR ", StringComparison.Ordinal) && line.Contains("ErrorBoundary", StringComparison.Ordinal))
                .ToArray()
            : [];
        Assert.Empty(errors);
        Log("No page said “Something went wrong”.");
    }

    /// <summary>The engine's scene: one scene with a coloured background.</summary>
    private static JsonObject Collection() => new()
    {
        ["name"] = "Stream Studio",
        ["current_scene"] = "Just chatting",
        ["current_program_scene"] = "Just chatting",
        ["current_transition"] = "Fade",
        ["transition_duration"] = 300,
        ["scene_order"] = new JsonArray(new JsonObject { ["name"] = "Just chatting" }),
        ["groups"] = new JsonArray(),
        ["sources"] = new JsonArray(
            new JsonObject
            {
                ["id"] = "color_source",
                ["versioned_id"] = "color_source_v3",
                ["name"] = "Background",
                ["enabled"] = true,
                ["settings"] = new JsonObject { ["color"] = 0xFF401C24L, ["width"] = 1920, ["height"] = 1080 },
            },
            new JsonObject
            {
                ["id"] = "scene",
                ["versioned_id"] = "scene",
                ["name"] = "Just chatting",
                ["enabled"] = true,
                ["settings"] = new JsonObject
                {
                    ["id_counter"] = 1,
                    ["custom_size"] = false,
                    ["items"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "Background",
                        ["id"] = 1,
                        ["visible"] = true,
                        ["locked"] = true,
                        ["pos"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
                        ["scale"] = new JsonObject { ["x"] = 1.0, ["y"] = 1.0 },
                        ["rot"] = 0.0,
                        ["align"] = 5,
                        ["bounds_type"] = 0,
                        ["bounds_align"] = 0,
                        ["bounds"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0 },
                    }),
                },
            }),
    };

    private sealed record PanelView(string[] Now, string[] Warnings, PresetView[] Presets, string Message, bool MessageOk, bool Busy, string All);

    private sealed record PresetView(string Title, bool InUse, string Pressed, bool Disabled, string[] Chips, string Short, string Description);

    private sealed record DialogView(string Title, string Intro, string[] Changes, string[] Notes, string[] Buttons, string All);
}
