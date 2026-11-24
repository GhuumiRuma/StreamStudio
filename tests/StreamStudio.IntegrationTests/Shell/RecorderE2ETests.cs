using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using StreamStudio.Core.Audio;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core;
using StreamStudio.Core.Presentation.Recording;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Opt-in end-to-end test of the sound recorder (0.13.0), in the real, built app on the test's hidden desktop (see
/// <see cref="StudioAppTestBase"/>). The test copy of Stream Studio listens to made-up devices that play steady tones
/// (440 Hz for the microphone, 880 Hz for the speakers) and never opens the real microphone or speakers, so nothing real
/// is ever heard or recorded. It checks that the Record button next to “Add sounds” opens the recorder window, always on
/// top and fully on its screen, and that pressing it again doesn't open a second one; that Esc closes the window before
/// anything is recorded and nothing is added; that a recording made with the keyboard can be named and saved, and shows
/// up as a sound button; that the saved file holds both tones and no other sound; that nothing is left in the recordings
/// folder; that the name she typed never reaches the log; and that quitting Stream Studio while it records closes the
/// recorder without asking about the recording. A third test visits every place that adds a sound (the Soundboard's
/// “Add sounds” and “Replace file”, the Alerts, Goals, Timers and Screens) and the places that add pictures: only the
/// sound zones have a Record button and a My recordings button (0.14.0), and they sit next to Browse inside the zone at
/// the window's smallest size and at two bigger ones. The recording made in the first test must also be kept in My
/// recordings under the name she typed, and the My recordings button must count it.
/// </summary>
public sealed class RecorderE2ETests : StudioAppTestBase
{
    private const string SkipReason = "Set STREAMSTUDIO_INTEGRATION=1 to test the sound recorder in the real app.";

    /// <summary>Makes the test copy use made-up devices (see FakeAudioDevices in the app, which only obeys it in a copy with its own data root).</summary>
    private const string FakeAudioVariable = "STREAMSTUDIO_TEST_FAKE_AUDIO";

    private const string FakeDevicesLogLine = "The recorder is using made-up test devices, not the real microphone or speakers.";

    /// <summary>Only ever in the name typed for the recording, so finding it in the log means a sound's name was logged.</summary>
    private const string TypedName = "Zebraclip";

    private const string DropZoneScope = ".ss-dropzone";

    // The pitches the made-up devices play (FakeAudioDevices is internal to the app).
    private const double MicrophoneHertz = 440;
    private const double SecondMicrophoneHertz = 660;
    private const double SpeakersHertz = 880;

    private const string ButtonShownScript = """
        ([scope, text]) => {
            const root = scope ? document.querySelector(scope) : document;
            if (!root) return false;
            return [...root.querySelectorAll('fluent-button, button')].some(el => {
                if ((el.textContent || '').replace(/\s+/g, ' ').trim() !== text) return false;
                const box = el.getBoundingClientRect();
                return box.width > 0 && box.height > 0;
            });
        }
        """;

    /// <summary>The hover text of a button, or null when it has none.</summary>
    private const string ButtonTitleScript = """
        ([scope, text]) => {
            const root = scope ? document.querySelector(scope) : document;
            if (!root) return null;
            for (const el of root.querySelectorAll('fluent-button, button')) {
                if ((el.textContent || '').replace(/\s+/g, ' ').trim() !== text) continue;
                return el.getAttribute('title');
            }
            return null;
        }
        """;

    private const string TileShownScript = """
        name => [...document.querySelectorAll('section.sound-grid button.sound-tile strong')].some(el => el.textContent.trim() === name)
        """;

    private const string TileCountScript = "() => document.querySelectorAll('section.sound-grid button.sound-tile').length";

    /// <summary>The layout's “Something went wrong on this page.”</summary>
    private const string ErrorPageScript = "() => !!document.querySelector('section.page-error')";

    /// <summary>True once a drop zone whose id starts with the text is showing, with a button in it.</summary>
    private const string ZoneShownScript = """
        prefix => [...document.querySelectorAll('.ss-dropzone')].some(zone =>
            (zone.getAttribute('data-drop-zone') || '').startsWith(prefix)
            && [...zone.querySelectorAll('fluent-button, button')].some(el => el.getBoundingClientRect().width > 0))
        """;

    /// <summary>Opens the editor of the first sound button, which has the “Replace file” zone.</summary>
    private const string EditFirstSoundScript = """
        () => {
            const button = document.querySelector('button.sound-edit');
            if (!button) return false;
            button.click();
            return true;
        }
        """;

    /// <summary>Every drop zone on the page, as JSON: where it is and where its showing buttons are, in page pixels.</summary>
    private const string ZonesScript = """
        () => {
            const words = el => (el.textContent || '').replace(/\s+/g, ' ').trim();
            const box = el => { const r = el.getBoundingClientRect(); return { left: r.left, top: r.top, right: r.right, bottom: r.bottom }; };
            const zones = [...document.querySelectorAll('.ss-dropzone')].map(zone => {
                const card = zone.closest('.ss-card');
                const buttons = [...zone.querySelectorAll('fluent-button, button')]
                    .filter(el => el.getBoundingClientRect().width > 0 && el.getBoundingClientRect().height > 0)
                    .map(el => ({ text: words(el), box: box(el), disabled: el.disabled === true || el.hasAttribute('disabled') || el.getAttribute('aria-disabled') === 'true' }));
                return { id: zone.getAttribute('data-drop-zone') || '', box: box(zone), card: card ? box(card) : null, spills: zone.scrollWidth > zone.clientWidth + 1, buttons };
            });
            return JSON.stringify({ width: document.documentElement.clientWidth, zones });
        }
        """;

    private static readonly object?[] ShownArgs = [DropZoneScope, RecorderPresenter.ButtonLabel];

    private static readonly object?[] ClickArgs = [DropZoneScope, RecorderPresenter.ButtonLabel, false];

    /// <summary>The smallest the window goes (about 940 x 590 inside its frame), and two bigger sizes.</summary>
    private static readonly (int Width, int Height)[] SizesToCheck = [(940, 590), (1280, 800), (1920, 1080)];

    /// <summary>The drop zones that take a sound, by the start of their ids: each has a Record button, and no other zone has one.</summary>
    private static readonly string[] SoundZones = ["sounds:", "replace:", "alert-sound-", "goal-audio-", "timer-audio-", "screen-music:"];

    /// <summary>
    /// Where sounds and pictures are added, with the zones that have to be showing on each (the first one is in the picture).
    /// The pages for pictures are in the list too, to show that their zones were left alone.
    /// </summary>
    private static readonly Place[] Places =
    [
        new("soundboard", "/soundboard", ["sounds:"]),
        new("alerts", "/alerts", ["alert-sound-", "alert-picture-"]),
        new("goals", "/goals", ["goal-audio-"]),
        new("timers", "/timers", ["timer-audio-"]),
        new("screens", "/screens", ["screen-music:", "screen-bg:"]),
        new("stickers", "/stickers", ["stickers:"]),
    ];

    /// <summary>“Replace file” only shows once a sound's editor is open, on the Soundboard.</summary>
    private static readonly Place ReplacePlace = new("soundboard-replace", null, ["replace:", "sounds:"]);

    private const string SeededSoundName = "Test sound";

    private static readonly JsonSerializerOptions PageJson = new(JsonSerializerDefaults.Web);

    protected override string RootPrefix => "ss0130-recorder-e2e-";

    /// <summary>Each test copy of Stream Studio is ended this long after it starts: a slower test fails.</summary>
    protected override TimeSpan? AppTimeLimit => TimeSpan.FromSeconds(150);

    [Fact(Timeout = 600000)]
    public async Task RecordsFromTheSoundboardClosesWithEscAndSavesTheRecording()
    {
        await RunAppAsync(SkipReason, () => Prepare(), RecordAndSaveAsync, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 600000)]
    public async Task ClickingASoundButtonOnTheSoundboardPlaysItWithoutAnyProblem()
    {
        await RunAppAsync(SkipReason, () => Prepare(SeedEveryPlace), ClickTileAsync, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 600000)]
    public async Task ADeletedRecordingComesBackWithUndoAfterTheNoteHasClosedAndStillPlays()
    {
        await RunAppAsync(SkipReason, () =>
        {
            Prepare();
            Directory.CreateDirectory(Paths.RecordingLibraryDir);
            File.WriteAllBytes(Path.Combine(Paths.RecordingLibraryDir, Guid.NewGuid().ToString("N") + ".wav"), WavFile.Render(new float[2 * 24000], 0, 24000));
        }, UndoDeletedRecordingAsync, TestContext.Current.CancellationToken);
    }

    private async Task UndoDeletedRecordingAsync(CancellationToken ct)
    {
        await NavigateAsync("/soundboard");
        var open = new object?[] { DropZoneScope, RecordingsPickerPresenter.ButtonText(1), false };
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(30), "the My recordings button counting one sound", ct, new object?[] { DropZoneScope, RecordingsPickerPresenter.ButtonText(1) });
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, open), "Couldn't open My recordings.");
        await WaitForAsync("() => document.querySelectorAll('.rp-item').length === 1", TimeSpan.FromSeconds(20), "the recording in the list", ct);

        await Page.Locator("[id^=rp-delete-]").ClickAsync();
        await Page.Locator(".rp-btn-danger").ClickAsync();
        await WaitForAsync("() => document.querySelectorAll('.rp-item').length === 0", TimeSpan.FromSeconds(20), "the list to be empty", ct);
        Assert.Empty(Directory.GetFiles(Paths.RecordingLibraryDir, "*.wav"));
        Assert.Single(Directory.GetFiles(Path.Combine(Paths.RecordingLibraryDir, "trash"), "*.wav"));

        await Page.Keyboard.PressAsync("Escape");
        await WaitForAsync("() => !document.querySelector('.rp')", TimeSpan.FromSeconds(10), "My recordings to close", ct);
        var bar = Page.Locator("[data-testid=change-bar]");
        if (await bar.CountAsync() > 0)
        {
            await Page.Locator(".ss-undo-close").First.ClickAsync();
        }

        await WaitForAsync("() => !document.querySelector('[data-testid=change-bar]')", TimeSpan.FromSeconds(10), "the note to close", ct);
        await WaitForAsync("() => { const b = document.querySelector('[data-testid=undo-button]'); return !!b && !b.disabled; }", TimeSpan.FromSeconds(20), "Undo in the header", ct);
        Assert.True(await Page.EvaluateAsync<bool>("() => { document.querySelector('[data-testid=undo-button]').click(); return true; }"));

        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(30), "the My recordings button counting one sound again", ct, new object?[] { DropZoneScope, RecordingsPickerPresenter.ButtonText(1) });
        Assert.Single(Directory.GetFiles(Paths.RecordingLibraryDir, "*.wav"));
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, open), "Couldn't open My recordings again.");
        await WaitForAsync("() => document.querySelectorAll('.rp-item').length === 1", TimeSpan.FromSeconds(20), "the recording back in the list", ct);
        await Page.Locator(".rp-item .rp-actions .rp-btn").First.ClickAsync();
        await WaitForAsync("() => !!document.querySelector('.rp-item.is-playing')", TimeSpan.FromSeconds(10), "the recording playing", ct);
        Assert.Empty(PageErrors());
        Log("A deleted recording was undone after the note had closed, and it plays.");
    }

    private async Task ClickTileAsync(CancellationToken ct)
    {
        await NavigateAsync("/soundboard");
        await WaitForAsync(TileShownScript, TimeSpan.FromSeconds(30), "the test sound's button", ct, SeededSoundName);
        await Page.Locator("section.sound-grid button.sound-tile").First.ClickAsync();
        await WaitForAsync("() => !!document.querySelector('section.sound-grid button.sound-tile.playing')", TimeSpan.FromSeconds(10), "the button showing that it is playing", ct);
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), "“Something went wrong on this page.” is showing after pressing a sound.\n" + AppLogTail(15));
        Assert.Empty(PageErrors());
        Log("Pressing a sound button on the Soundboard page played it, with no problem on the page.");
    }

    [Fact(Timeout = 600000)]
    public async Task QuitsWhileRecordingWithoutAskingAndLeavesNothingBehind()
    {
        await RunAppAsync(SkipReason, () => Prepare(), QuitWhileRecordingAsync, TestContext.Current.CancellationToken);
    }

    [Fact(Timeout = 600000)]
    public async Task OffersTheRecordButtonWhereverASoundIsAddedAndNowhereElse()
    {
        await RunAppAsync(SkipReason, () => Prepare(SeedEveryPlace), CheckEveryPlaceAsync, TestContext.Current.CancellationToken);
    }

    private async Task RecordAndSaveAsync(CancellationToken ct)
    {
        await NavigateAsync("/soundboard");
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(30), "the “Record” button next to “Add sounds”", ct, ShownArgs);
        Assert.Empty(await RecorderWindowsAsync());
        Assert.Equal(0, await Page.EvaluateAsync<int>(TileCountScript));
        var idleTitle = await Page.EvaluateAsync<string?>(ButtonTitleScript, ShownArgs);

        // The window opens, on top and on its screen.
        var handle = await OpenRecorderAsync(1, ct);
        var window = await ReadWindowAsync(handle);
        Log($"The recorder window opened: {window}.");
        Assert.True((window.ExStyle & E2ENative.WsExTopmost) != 0, "The recorder window should stay on top.");
        Assert.True(window.Screen.Contains(window.Box), $"The recorder window ({window.Box}) should be all on its screen ({window.Screen}).");
        await LogKeyboardAsync(handle, "after it opened");
        await CheckClickLeavesTheKeyboardAsync(handle, true, "while it waits for her");

        // Left out of screen captures, so viewers never see it, as far as Windows allows on the hidden desktop.
        var captureLog = await WaitForLogAsync(text => Regex.IsMatch(text, "[Rr]ecorder window.*screen captures"), "the recorder window's screen-capture line in the log", TimeSpan.FromSeconds(10), ct);
        var keptOut = captureLog.Contains("Recorder window is left out of screen captures and screenshots.", StringComparison.Ordinal);
        var desktop = Desktop;
        var affinity = await desktop.RunAsync(() => E2ENative.DisplayAffinity(handle));
        if (keptOut && affinity is { } value)
        {
            Assert.Equal(E2ENative.WdaExcludeFromCapture, value);
        }

        Log($"On the hidden desktop it's {(keptOut ? "left out of screen captures" : "not left out of screen captures")}; its display affinity reads {(affinity is { } read ? $"0x{read:X}" : "unknown")}.");

        // The page's button says it's open, and pressing it again brings the same window forward rather than opening another.
        if (idleTitle is null)
        {
            Log("The Record button has no hover text in the page, so its hover text isn't checked.");
        }
        else
        {
            Assert.Equal(RecorderPresenter.ButtonHint, idleTitle);
            await WaitForAsync($"([scope, text, want]) => (({ButtonTitleScript})([scope, text])) === want", TimeSpan.FromSeconds(10), "the Record button to say the recorder is open", ct, new object?[] { DropZoneScope, RecorderPresenter.ButtonLabel, RecorderPresenter.ButtonBusyHint });
        }

        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, ClickArgs), "Couldn't press “Record” while the recorder was open.");
        await Task.Delay(1000, ct);
        Assert.Equal(handle, Assert.Single(await RecorderWindowsAsync()));
        Assert.Equal(1, Count(AppLogText(), "Recorder opened"));

        // Esc closes it before anything is recorded: nothing is added.
        await PressUntilAsync(handle, E2ENative.VkEscape, "Esc", async () => (await RecorderWindowsAsync()).Length == 0, ct);
        await WaitForLogAsync(text => Count(text, "Recorder closed") >= 1, "the recorder to say it closed", TimeSpan.FromSeconds(10), ct);
        Assert.Equal(0, await Page.EvaluateAsync<int>(TileCountScript));
        if (idleTitle is not null)
        {
            await WaitForAsync($"([scope, text, want]) => (({ButtonTitleScript})([scope, text])) === want", TimeSpan.FromSeconds(10), "the Record button to say what it does again", ct, new object?[] { DropZoneScope, RecorderPresenter.ButtonLabel, RecorderPresenter.ButtonHint });
        }

        Log("Esc closed the recorder and nothing was added.");

        // The second time: both made-up devices are recorded, named and saved.
        handle = await OpenRecorderAsync(2, ct);
        await Task.Delay(2000, ct);
        await PressUntilAsync(handle, E2ENative.VkSpace, "Space (start recording)", () => Task.FromResult(Phases(AppLogText(), "Recording") >= 1), ct);
        var recording = Stopwatch.StartNew();
        await CheckClickLeavesTheKeyboardAsync(handle, true, "while it records");
        await Task.Delay(2600, ct);
        await PressUntilAsync(handle, E2ENative.VkSpace, "Space (stop recording)", () => Task.FromResult(Phases(AppLogText(), "Review") >= 1), ct);
        Log($"Recorded for about {recording.Elapsed.TotalSeconds:0.0} s.");
        await CheckClickLeavesTheKeyboardAsync(handle, false, "while she checks the recording");

        // In the review, the keyboard starts on Play; one Tab reaches the name, which is all selected, so the typing replaces it.
        await Task.Delay(300, ct);
        await TabToTheNameAsync(handle, ct);
        Assert.True(await PostAsync(() => E2ENative.PostText(handle, TypedName)), "Couldn't type the name into the recorder window.");
        await Task.Delay(300, ct);
        var doneBefore = Phases(AppLogText(), "Done");
        await PressUntilAsync(handle, E2ENative.VkReturn, "Enter (save)", () =>
        {
            var text = AppLogText();
            return Task.FromResult(Phases(text, "Saving") >= 1 || Phases(text, "Done") > doneBefore);
        }, ct);
        await WaitForNoWindowAsync(ct);
        await WaitForLogAsync(text => Count(text, "Recorder closed") >= 2, "the recorder to say it closed the second time", TimeSpan.FromSeconds(10), ct);

        // It's a sound on the board, with the name she typed.
        var sound = await WaitForSoundAsync(ct);
        Assert.True(sound.Name == TypedName, $"The sound should be called “{TypedName}”, but it's called “{sound.Name}”.\n{AppLogTail(15)}");
        await WaitForAsync(TileShownScript, TimeSpan.FromSeconds(20), "the new sound button", ct, TypedName);
        Assert.Equal(1, await Page.EvaluateAsync<int>(TileCountScript));
        Log($"The recorded sound is on the board as “{sound.Name}”.");

        // The file holds both devices' tones, and no other sound.
        var wav = ReadWav(Path.Combine(Paths.MediaDir, sound.MediaId));
        Assert.Equal(1, wav.Format);
        Assert.Equal(2, wav.Channels);
        Assert.Equal(48000, wav.Rate);
        Assert.Equal(16, wav.Bits);
        var seconds = wav.Left.Length / (double)wav.Rate;
        var from = wav.Left.Length * 3 / 10;
        var to = wav.Left.Length * 9 / 10;
        var microphone = ToneLevel(wav.Left, from, to, MicrophoneHertz, wav.Rate);
        var speakers = ToneLevel(wav.Left, from, to, SpeakersHertz, wav.Rate);
        var other = ToneLevel(wav.Left, from, to, SecondMicrophoneHertz, wav.Rate);
        var peak = wav.Left.Skip(from).Take(to - from).Max(sample => Math.Abs(sample));
        Log(string.Create(CultureInfo.InvariantCulture, $"The saved sound is {seconds:0.00} s long; its middle holds {MicrophoneHertz} Hz at {microphone:0.000}, {SpeakersHertz} Hz at {speakers:0.000} and {SecondMicrophoneHertz} Hz at {other:0.000} (each device plays 0.250); its loudest point is {peak:0.000}."));
        Assert.InRange(seconds, 1.8, 4.0);
        Assert.InRange(microphone, 0.20, 0.30);
        Assert.InRange(speakers, 0.20, 0.30);
        Assert.InRange(other, 0.0, 0.02);
        Assert.InRange(peak, 0.3, 0.6);

        // Nothing is left behind in the recordings folder, and what she chose is still chosen.
        await WaitForNoRecordingsAsync(ct);
        var settings = ReadShared<AppSettings>(Paths.SettingsFile);
        Assert.True(settings.Recorder.UseMicrophone && settings.Recorder.UseSpeakers, "Both devices should still be on.");
        Log("The recordings folder is empty: the recording was copied into the sounds, then thrown away.");

        // It's kept in My recordings too, under the name she typed, and the button beside Record counts it.
        Assert.Single(Directory.GetFiles(Paths.RecordingLibraryDir, "*.wav"));
        Assert.Contains(TypedName, QuitPathsFixture.ReadShared(Paths.RecordingLibraryIndexFile), StringComparison.Ordinal);
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(20), "the My recordings button to count the new recording", ct, new object?[] { DropZoneScope, RecordingsPickerPresenter.ButtonText(1) });
        Log("The recording is in My recordings too, and the button beside Record counts it.");

        // The log says what the recorder did, never a name, and nothing went wrong.
        var log = AppLogText();
        Assert.Contains(FakeDevicesLogLine, log, StringComparison.Ordinal);
        Assert.Equal(2, Count(log, "Recorder opened"));
        Assert.Equal(2, Count(log, "Recorder closed"));
        Assert.DoesNotContain(TypedName, log, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(RecorderProblems(log));
        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), "“Something went wrong on this page.” is showing.\n" + AppLogTail(15));
        Assert.Empty(PageErrors());
        Log($"Stream Studio and everything it started used {AppCpuTime.TotalSeconds:0.0} s of processor time in all.");
    }

    private async Task QuitWhileRecordingAsync(CancellationToken ct)
    {
        await NavigateAsync("/soundboard");
        await WaitForAsync(ButtonShownScript, TimeSpan.FromSeconds(30), "the “Record” button next to “Add sounds”", ct, ShownArgs);
        var handle = await OpenRecorderAsync(1, ct);
        await Task.Delay(2000, ct);
        await PressUntilAsync(handle, E2ENative.VkSpace, "Space (start recording)", () => Task.FromResult(Phases(AppLogText(), "Recording") >= 1), ct);

        // Longer than the second after which closing a recording asks first: quitting must not wait for an answer.
        await Task.Delay(1500, ct);
        Log("Recording; her X now quits Stream Studio.");
        await CloseAppAsync(TimeSpan.FromSeconds(30), ct);
        var log = AppLogText();
        Assert.Contains("Recorder closed", log, StringComparison.Ordinal);
        Assert.Empty(RecorderProblems(log));
        Assert.DoesNotContain("Recorder phase: Saving", log, StringComparison.Ordinal);
        Assert.Empty(RecordingLeftovers());
        Assert.Empty(PageErrors());
        Log("Stream Studio quit with the recorder recording; the recorder closed and left nothing behind.");
    }

    private async Task CheckEveryPlaceAsync(CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var place in Places)
        {
            await NavigateAsync(place.Route!);
            await CheckPlaceAsync(place, problems, ct);
        }

        await NavigateAsync("/soundboard");
        await WaitForAsync(TileShownScript, TimeSpan.FromSeconds(30), "the test sound's button", ct, SeededSoundName);
        Assert.True(await Page.EvaluateAsync<bool>(EditFirstSoundScript), "Couldn't open the test sound's editor.");
        await CheckPlaceAsync(ReplacePlace, problems, ct);

        Assert.True(problems.Count == 0, "The drop zones aren't right:\n" + string.Join('\n', problems));

        // Nothing was pressed: the recorder never opened, and nothing went wrong on any page.
        var log = AppLogText();
        Assert.Empty(await RecorderWindowsAsync());
        Assert.Equal(0, Count(log, "Recorder opened"));
        Assert.Empty(RecorderProblems(log));
        Assert.Empty(PageErrors());
        Log($"Every place that adds a sound has a Record button and a My recordings button next to its Browse button, at {SizesToCheck.Length} window sizes; no place for pictures has either.");
    }

    /// <summary>Waits for the zones on a page, then measures them and takes the pictures at each size.</summary>
    private async Task CheckPlaceAsync(Place place, List<string> problems, CancellationToken ct)
    {
        foreach (var prefix in place.Shown)
        {
            await WaitForAsync(ZoneShownScript, TimeSpan.FromSeconds(30), $"the drop zone “{prefix}…” on {place.Name}", ct, prefix);
        }

        Assert.False(await Page.EvaluateAsync<bool>(ErrorPageScript), $"“Something went wrong on this page.” is showing on {place.Name}.\n{AppLogTail(15)}");
        await ShootAsync(place.Name, ct, scrollTo: $"[data-drop-zone^=\"{place.Shown[0]}\"]", sizes: SizesToCheck, stage: async () =>
        {
            var page = JsonSerializer.Deserialize<ZoneList>(await Page.EvaluateAsync<string>(ZonesScript), PageJson)
                ?? throw new InvalidDataException("The page's drop zones came back empty.");
            var sounds = page.Zones.Where(IsSoundZone).ToArray();
            var stacked = sounds.Count(zone => zone.Buttons.Length == 3 && zone.Buttons[1].Box.Top >= zone.Buttons[0].Box.Bottom - 1);
            Log($"{place.Name} at {page.Width:0} px wide: {sounds.Length} zone(s) for sounds and {page.Zones.Length - sounds.Length} for other files; Record sits beside Browse in {sounds.Length - stacked} and under it in {stacked}.");
            problems.AddRange(ZoneProblems(page, place).Select(problem => $"{place.Name} at {page.Width:0} px wide: {problem}"));
        });
    }

    private static bool IsSoundZone(Zone zone) => SoundZones.Any(prefix => zone.Id.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>What's wrong with the drop zones on a page as it looks now (nothing, when every one is right).</summary>
    private static List<string> ZoneProblems(ZoneList page, Place place)
    {
        var problems = new List<string>();
        foreach (var prefix in place.Shown.Where(prefix => !page.Zones.Any(zone => zone.Id.StartsWith(prefix, StringComparison.Ordinal))))
        {
            problems.Add($"no drop zone “{prefix}…” is showing");
        }

        foreach (var zone in page.Zones)
        {
            var records = zone.Buttons.Count(button => button.Text == RecorderPresenter.ButtonLabel);
            var libraries = zone.Buttons.Count(IsMyRecordings);
            if (!IsSoundZone(zone))
            {
                if (records > 0) problems.Add($"“{zone.Id}” takes no sound, but has a Record button");
                if (libraries > 0) problems.Add($"“{zone.Id}” takes no sound, but has a My recordings button");
                continue;
            }

            if (zone.Buttons.Length != 3 || records != 1 || libraries != 1 || zone.Buttons[1].Text != RecorderPresenter.ButtonLabel || !IsMyRecordings(zone.Buttons[2]))
            {
                problems.Add($"“{zone.Id}” should have Browse, then Record, then My recordings, but has: {string.Join(", ", zone.Buttons.Select(button => $"“{button.Text}”"))}");
                continue;
            }

            var (browse, record, mine) = (zone.Buttons[0], zone.Buttons[1], zone.Buttons[2]);
            foreach (var button in zone.Buttons)
            {
                if (button.Disabled) problems.Add($"“{zone.Id}”: “{button.Text}” is turned off");
                if (!zone.Box.Holds(button.Box)) problems.Add($"“{zone.Id}”: “{button.Text}” sticks out of its drop zone");
                if (button.Box.Width < 24 || button.Box.Height < 24) problems.Add($"“{zone.Id}”: “{button.Text}” is too small to press ({button.Box.Width:0} x {button.Box.Height:0})");
            }

            if (browse.Box.Overlaps(record.Box)) problems.Add($"“{zone.Id}”: Browse and Record are on top of each other");
            if (mine.Box.Overlaps(browse.Box) || mine.Box.Overlaps(record.Box)) problems.Add($"“{zone.Id}”: My recordings is on top of another button");
            if (record.Box.Top < browse.Box.Top - 1 || (record.Box.Top <= browse.Box.Top + 1 && record.Box.Left <= browse.Box.Left)) problems.Add($"“{zone.Id}”: Record comes before Browse");
            if (mine.Box.Top < record.Box.Top - 1 || (mine.Box.Top <= record.Box.Top + 1 && mine.Box.Left <= record.Box.Left)) problems.Add($"“{zone.Id}”: My recordings comes before Record");
            if (zone.Spills) problems.Add($"“{zone.Id}” holds more than fits in it");
            if (zone.Box.Left < -1 || zone.Box.Right > page.Width + 1) problems.Add($"“{zone.Id}” sticks out of the window");
            if (zone.Card is { } card && !card.Holds(zone.Box)) problems.Add($"“{zone.Id}” sticks out of its card");
        }

        return problems;
    }

    /// <summary>The button that opens My recordings says so, with the number of recordings after it once there are some.</summary>
    private static bool IsMyRecordings(ZoneButton button) => button.Text.StartsWith(RecordingsPickerPresenter.Title, StringComparison.Ordinal);

    /// <summary>The test's settings, a scene and an empty Soundboard, and the made-up devices. <paramref name="seed"/> adds to what she has.</summary>
    private void Prepare(Action<StudioState>? seed = null)
    {
        AppEnvironment[FakeAudioVariable] = "1";
        WriteSettings();
        WriteScene();
        Directory.CreateDirectory(Paths.MediaDir);
        var state = StudioState.CreateDefault();
        state.SoundsOnStream = false;
        state.MasterVolume = 0;
        seed?.Invoke(state);
        JsonFile.Save(Paths.StudioFile, state);
    }

    /// <summary>A silent sound (so its editor, with “Replace file”, can open), a goal and a timer: each page that takes a sound then has a zone for it.</summary>
    private void SeedEveryPlace(StudioState state)
    {
        var mediaId = MediaIds.New(".wav");
        File.WriteAllBytes(Path.Combine(Paths.MediaDir, mediaId), WavFile.Render(new float[2 * 24000], 0, 24000));
        state.Soundboards[0].Sounds.Add(new SoundItem { Name = SeededSoundName, MediaId = mediaId, Volume = 0 });
        state.Goals.Add(new Goal { Title = "Followers", Kind = GoalKind.Followers, Target = 50, Current = 12 });
        state.Timers.Add(new StreamTimer { Name = "Countdown" });
    }

    private void WriteScene()
    {
        Directory.CreateDirectory(Paths.EngineDir);
        File.WriteAllText(Paths.EngineScenesFile, ChatPanelE2ETests.Collection().ToJsonString(Indented));
        File.WriteAllText(Paths.EngineSettingsFile, EngineSettingsJson);
    }

    /// <summary>Presses “Record” on the Soundboard page, and waits for the window to show and be ready; it's the <paramref name="times"/>. time.</summary>
    private async Task<nint> OpenRecorderAsync(int times, CancellationToken ct)
    {
        Assert.True(await Page.EvaluateAsync<bool>(ClickButtonScript, ClickArgs), "Couldn't press “Record”.");
        var handle = await WaitForWindowAsync(TimeSpan.FromSeconds(20), ct);
        await WaitForLogAsync(text => Phases(text, "Ready") >= times, $"the recorder to be ready ({times}. time)", TimeSpan.FromSeconds(10), ct);
        return handle;
    }

    /// <summary>Tabs until the name field has the keyboard: under load the window may not have put it on Play yet, so the first Tab can land elsewhere.</summary>
    private async Task TabToTheNameAsync(nint handle, CancellationToken ct)
    {
        var before = Count(AppLogText(), "Recorder name field has the keyboard");
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            Assert.True(await PostAsync(() => E2ENative.PostKey(handle, E2ENative.VkTab)), "Couldn't post Tab to the recorder window.");
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(2))
            {
                if (Count(AppLogText(), "Recorder name field has the keyboard") > before)
                {
                    return;
                }

                await Task.Delay(100, ct);
            }
        }

        Assert.Fail($"The name field never got the keyboard.\n{AppLogTail(20)}");
    }

    private Task<bool> PostAsync(Func<bool> post) => Desktop.RunAsync(post);

    /// <summary>Presses a key in the recorder window, and again if it hasn't done what the key does after a few seconds.</summary>
    private async Task PressUntilAsync(nint handle, nint key, string name, Func<Task<bool>> done, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            Assert.True(await PostAsync(() => E2ENative.PostKey(handle, key)), $"Couldn't post {name} to the recorder window.");
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(3))
            {
                if (await done())
                {
                    Log(attempt == 1 ? $"{name} worked." : $"{name} worked the {attempt}. time.");
                    return;
                }

                await Task.Delay(100, ct);
            }

            await LogKeyboardAsync(handle, $"after {name} didn't work the {attempt}. time");
            Assert.True(attempt < 3, $"The recorder window didn't react to {name}.\n{AppLogTail(20)}");
        }
    }

    /// <summary>
    /// What a click on the window would do to the keyboard. While it waits and records, a click must leave the keyboard with
    /// her game (a game that pauses when it loses the keyboard would stop); while she checks and names the recording, the
    /// recorder is an ordinary window and a click makes it the active one.
    /// </summary>
    private async Task CheckClickLeavesTheKeyboardAsync(nint handle, bool leavesIt, string when)
    {
        var desktop = Desktop;
        var answer = await desktop.RunAsync(() => E2ENative.MouseActivateAnswer(handle));
        Assert.True(answer is not null, $"The recorder window didn't answer a click {when}.");
        var leaves = answer == E2ENative.MaNoActivate;
        Log($"A click on the recorder {when} answers {answer}: it {(leaves ? "leaves the keyboard where it is" : "takes the keyboard")}.");
        Assert.True(leaves == leavesIt, $"A click on the recorder {when} should {(leavesIt ? "leave the keyboard where it is" : "make it the active window")}, but it answered {answer}.");
    }

    /// <summary>Who holds the keyboard on the hidden desktop, to tell why a key did nothing.</summary>
    private async Task LogKeyboardAsync(nint handle, string when)
    {
        var desktop = Desktop;
        var owners = await desktop.RunAsync(() => E2ENative.InputOwnersOf(handle));
        Log($"Keyboard {when}: foreground window 0x{owners.Foreground:X}, the app's active window 0x{owners.Active:X}, its focus 0x{owners.Focus:X}; the recorder window is 0x{handle:X}.");
    }

    /// <summary>The app's recorder windows showing on the hidden desktop (there should never be more than one).</summary>
    private Task<nint[]> RecorderWindowsAsync()
    {
        var desktop = Desktop;
        var processId = AppProcessId;
        return desktop.RunAsync(() => desktop.Windows()
            .Where(handle => E2ENative.ProcessIdOf(handle) == processId
                && E2ENative.IsWindowVisible(handle)
                && string.Equals(E2ENative.Title(handle), RecorderPresenter.Title, StringComparison.Ordinal)
                && E2ENative.ClassName(handle).StartsWith("HwndWrapper[", StringComparison.Ordinal))
            .ToArray());
    }

    private async Task<nint> WaitForWindowAsync(TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var windows = await RecorderWindowsAsync();
            Assert.True(windows.Length <= 1, $"{windows.Length} recorder windows are showing; there should only ever be one.");
            if (windows.Length == 1) return windows[0];
            if (watch.Elapsed > timeout) throw new TimeoutException($"The recorder window didn't show within {timeout.TotalSeconds:0} s.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    private async Task WaitForNoWindowAsync(CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while ((await RecorderWindowsAsync()).Length > 0)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException($"The recorder window didn't close.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>How the window is set up and where it is, in screen pixels.</summary>
    private Task<WindowFacts> ReadWindowAsync(nint handle)
    {
        var desktop = Desktop;
        return desktop.RunAsync(() => E2ENative.InScreenPixels(() => new WindowFacts(E2ENative.ExStyle(handle), E2ENative.WindowBox(handle), E2ENative.ScreenOf(handle))));
    }

    /// <summary>Everything in the app's logs.</summary>
    private string AppLogText()
    {
        var logs = new DirectoryInfo(Paths.LogsDir);
        return logs.Exists
            ? string.Join('\n', logs.GetFiles().OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => QuitPathsFixture.ReadShared(f.FullName)))
            : string.Empty;
    }

    private async Task<string> WaitForLogAsync(Func<string, bool> done, string what, TimeSpan timeout, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var text = AppLogText();
            if (done(text)) return text;
            if (watch.Elapsed > timeout) throw new TimeoutException($"Timed out waiting for {what}.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    private static int Count(string text, string needle) => Regex.Count(text, Regex.Escape(needle));

    /// <summary>How many times the recorder window has logged <paramref name="phase"/> (Ready, Recording, Review, Saving or Done).</summary>
    private static int Phases(string text, string phase) => Count(text, "Recorder phase: " + phase);

    /// <summary>Warnings and errors about the recorder in the log (the screen-capture one depends on the hidden desktop).</summary>
    private static string[] RecorderProblems(string log) => log.Split('\n')
        .Select(line => line.Trim())
        .Where(line => (line.Contains(" WRN ", StringComparison.Ordinal) || line.Contains(" ERR ", StringComparison.Ordinal))
            && (line.Contains("ecorder", StringComparison.Ordinal) || line.Contains(".Recording.", StringComparison.Ordinal))
            && !line.Contains("out of screen captures", StringComparison.Ordinal))
        .ToArray();

    /// <summary>Errors that pages caught, from the app's log (each shows “Something went wrong on this page.”).</summary>
    private string[] PageErrors() => AppLogText().Split('\n')
        .Where(line => line.Contains(" ERR ", StringComparison.Ordinal) && line.Contains("ErrorBoundary", StringComparison.Ordinal))
        .Select(line => line.Trim())
        .ToArray();

    /// <summary>The recordings the recorder is holding, in its folder in the app's temporary files.</summary>
    private string[] RecordingLeftovers()
    {
        var folder = Path.Combine(Paths.RuntimeDir, "recordings");
        return Directory.Exists(folder) ? Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).ToArray() : [];
    }

    private async Task WaitForNoRecordingsAsync(CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var left = RecordingLeftovers();
            if (left.Length == 0) return;
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException($"The recordings folder still holds: {string.Join(", ", left.Select(Path.GetFileName))}.\n{AppLogTail(15)}");
            await Task.Delay(200, ct);
        }
    }

    /// <summary>The one sound on her boards, once it's saved.</summary>
    private async Task<SoundItem> WaitForSoundAsync(CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var sounds = ReadShared<StudioState>(Paths.StudioFile).Soundboards.SelectMany(board => board.Sounds).ToArray();
            if (sounds.Length > 0) return Assert.Single(sounds);
            if (watch.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException($"The recorded sound wasn't added to the Soundboard.\n{AppLogTail(20)}");
            await Task.Delay(200, ct);
        }
    }

    private static T ReadShared<T>(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return JsonSerializer.Deserialize<T>(QuitPathsFixture.ReadShared(path), StudioJson.File)
                    ?? throw new InvalidDataException($"{Path.GetFileName(path)} is empty.");
            }
            catch (Exception ex) when (attempt < 30 && ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Stream Studio is saving it right now.
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>A WAV file's format and its first channel, as numbers between -1 and 1.</summary>
    private static Wav ReadWav(string path)
    {
        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var memory = new MemoryStream())
        {
            stream.CopyTo(memory);
            bytes = memory.ToArray();
        }

        Assert.True(bytes.Length > 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8), "The saved sound isn't a WAV file.");
        int format = 0, channels = 0, rate = 0, bits = 0, dataStart = -1, dataLength = 0;
        for (var at = 12; at + 8 <= bytes.Length;)
        {
            var size = BitConverter.ToInt32(bytes, at + 4);
            var body = at + 8;
            if (bytes.AsSpan(at, 4).SequenceEqual("fmt "u8) && body + 16 <= bytes.Length)
            {
                format = BitConverter.ToInt16(bytes, body);
                channels = BitConverter.ToInt16(bytes, body + 2);
                rate = BitConverter.ToInt32(bytes, body + 4);
                bits = BitConverter.ToInt16(bytes, body + 14);
            }
            else if (bytes.AsSpan(at, 4).SequenceEqual("data"u8))
            {
                dataStart = body;
                dataLength = Math.Min(size, bytes.Length - body);
                break;
            }

            at = body + size + (size & 1);
        }

        Assert.True(dataStart >= 0 && channels > 0 && bits == 16, $"The saved sound should hold 16-bit samples ({channels} channels, {bits} bits).");
        var frames = dataLength / (channels * 2);
        var left = new float[frames];
        for (var i = 0; i < frames; i++)
        {
            left[i] = BitConverter.ToInt16(bytes, dataStart + i * channels * 2) / 32768f;
        }

        return new Wav(format, channels, rate, bits, left);
    }

    /// <summary>How loud a steady tone of <paramref name="hertz"/> is in part of a recording, as the size of the sine wave (Goertzel's method).</summary>
    private static double ToneLevel(float[] samples, int from, int to, double hertz, int rate)
    {
        var coefficient = 2 * Math.Cos(2 * Math.PI * hertz / rate);
        double previous = 0, beforePrevious = 0;
        for (var i = from; i < to; i++)
        {
            var current = samples[i] + coefficient * previous - beforePrevious;
            beforePrevious = previous;
            previous = current;
        }

        var power = previous * previous + beforePrevious * beforePrevious - coefficient * previous * beforePrevious;
        return 2 * Math.Sqrt(Math.Max(0, power)) / (to - from);
    }

    private sealed record Wav(int Format, int Channels, int Rate, int Bits, float[] Left);

    /// <summary>A page, or an editor open on one, and the drop zones that must be showing on it (by the start of their ids).</summary>
    private sealed record Place(string Name, string? Route, string[] Shown);

    /// <summary>A box on the page in pixels.</summary>
    private sealed record Rect(double Left, double Top, double Right, double Bottom)
    {
        public double Width => Right - Left;

        public double Height => Bottom - Top;

        /// <summary>Whether <paramref name="inner"/> is inside this one, give or take a pixel.</summary>
        public bool Holds(Rect inner) => inner.Left >= Left - 1 && inner.Right <= Right + 1 && inner.Top >= Top - 1 && inner.Bottom <= Bottom + 1;

        public bool Overlaps(Rect other) => Left < other.Right - 1 && other.Left < Right - 1 && Top < other.Bottom - 1 && other.Top < Bottom - 1;
    }

    private sealed record ZoneButton(string Text, Rect Box, bool Disabled);

    /// <summary>A drop zone: its id, where it is, the card around it (if any), whether it holds more than fits, and its showing buttons in order.</summary>
    private sealed record Zone(string Id, Rect Box, Rect? Card, bool Spills, ZoneButton[] Buttons);

    private sealed record ZoneList(double Width, Zone[] Zones);

    private sealed record WindowFacts(long ExStyle, E2ENative.Box Box, E2ENative.Box Screen)
    {
        public override string ToString() => $"{Box} on a {Screen.Width}x{Screen.Height} screen, extended style 0x{ExStyle:X8}";
    }
}
