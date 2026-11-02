using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Shortcuts;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Presentation.Shortcuts;

public sealed class ShortcutsPresenterTests
{
    private const string TurnOnControl = "Turn on \"Let Stream Studio start and stop streaming in OBS\" on the OBS page first.";

    private static readonly ToolsStatus Tools = new(ToolsState.Ready, "mediamtx", "ffmpeg", false, null) { EngineState = ToolsState.Ready, EngineVersion = "32.2.2" };
    private static readonly ObsStatus Connected = ObsStatus.Disconnected with { State = ObsConnectionState.Connected };
    private static readonly ObsStatus EngineRunning = Connected with { BuiltInEngine = true };

    [Fact]
    public void GoLiveWithTheEngineNeedsWhatTheGoLiveButtonNeedsAndARunningEngine()
    {
        var settings = ReadySettings(VideoEngineKind.BuiltIn);

        Assert.Null(ShortcutsPresenter.GoLiveBlocked(settings, Tools, EngineRunning, Key));
        Assert.Equal("Download the video engine first.", ShortcutsPresenter.GoLiveBlocked(settings, Tools with { EngineState = ToolsState.NotInstalled }, EngineRunning, Key));
        Assert.Equal("Turn on a platform and paste its stream key first.", ShortcutsPresenter.GoLiveBlocked(settings, Tools, EngineRunning, _ => null));
        Assert.Equal(ShortcutsPresenter.EngineNotReady, ShortcutsPresenter.GoLiveBlocked(settings, Tools, ObsStatus.Disconnected with { BuiltInEngine = true }, Key));
        // Still connected to her own OBS just after switching to the engine.
        Assert.Equal(ShortcutsPresenter.EngineNotReady, ShortcutsPresenter.GoLiveBlocked(settings, Tools, Connected, Key));
    }

    [Theory]
    [InlineData(VideoEngineKind.OwnObs)]
    [InlineData(null)]
    public void WithHerOwnObsTheShortcutsNeedObsAndHerPermission(VideoEngineKind? engine)
    {
        var settings = ReadySettings(engine);
        settings.Obs.ControlStreaming = false;

        Assert.Equal(ShortcutsPresenter.ObsNotConnected, ShortcutsPresenter.GoLiveBlocked(settings, Tools, ObsStatus.Disconnected, Key));
        Assert.Equal(ShortcutsPresenter.ObsNotConnected, ShortcutsPresenter.StopBlocked(settings, ObsStatus.Disconnected));
        Assert.Equal(TurnOnControl, ShortcutsPresenter.GoLiveBlocked(settings, Tools, Connected, Key));
        Assert.Equal(TurnOnControl, ShortcutsPresenter.StopBlocked(settings, Connected));

        settings.Obs.ControlStreaming = true;
        Assert.Null(ShortcutsPresenter.GoLiveBlocked(settings, Tools, Connected, Key));
        Assert.Null(ShortcutsPresenter.StopBlocked(settings, Connected));
    }

    [Fact]
    public void StoppingDoesntNeedKeysOrTools()
    {
        var settings = new AppSettings { VideoEngine = VideoEngineKind.BuiltIn };

        Assert.Null(ShortcutsPresenter.StopBlocked(settings, EngineRunning));
        Assert.Equal(ShortcutsPresenter.EngineNotReady, ShortcutsPresenter.StopBlocked(settings, ObsStatus.Disconnected with { BuiltInEngine = true }));
    }

    [Fact]
    public void ThePageSaysUpFrontWhenObsWontLetTheShortcutsStartTheStream()
    {
        Assert.Null(ShortcutsPresenter.StreamingNote(new AppSettings { VideoEngine = VideoEngineKind.BuiltIn, Obs = new ObsSettings { ControlStreaming = false } }));
        Assert.Null(ShortcutsPresenter.StreamingNote(new AppSettings { VideoEngine = VideoEngineKind.OwnObs, Obs = new ObsSettings { ControlStreaming = true } }));
        Assert.Contains("on the OBS page", ShortcutsPresenter.StreamingNote(new AppSettings { VideoEngine = VideoEngineKind.OwnObs, Obs = new ObsSettings { ControlStreaming = false } }));
        Assert.NotNull(ShortcutsPresenter.StreamingNote(new AppSettings { VideoEngine = null, Obs = new ObsSettings { ControlStreaming = false } }));
    }

    [Theory]
    [InlineData(VideoEngineKind.BuiltIn, true, ShortcutsPresenter.NoMic)]
    [InlineData(VideoEngineKind.OwnObs, true, ShortcutsPresenter.NoMic)]
    [InlineData(VideoEngineKind.BuiltIn, false, ShortcutsPresenter.EngineNotReady)]
    [InlineData(VideoEngineKind.OwnObs, false, ShortcutsPresenter.ObsNotConnected)]
    public void SaysWhyTheMicShortcutFoundNothingToMute(VideoEngineKind engine, bool connected, string expected) =>
        Assert.Equal(expected, ShortcutsPresenter.MicProblem(new AppSettings { VideoEngine = engine }, connected));

    [Theory]
    [InlineData(true, "Your scenes show up here while the video engine is running.")]
    [InlineData(false, "Your scenes show up here while Stream Studio is connected to OBS.")]
    public void ScenesWaitForTheEngineOrObs(bool builtIn, string expected)
    {
        var scene = new ObsScene("A", 0, [Item(1, "Cam")]);

        var disconnected = ShortcutsPresenter.Scenes(ObsStudioState.Disconnected("Overlay") with { Scenes = [scene] }, new HotkeySettings(), builtIn);

        Assert.Equal(expected, disconnected.Empty);
        Assert.Empty(disconnected.Scenes);
        Assert.Empty(disconnected.Sources);
        Assert.Equal(expected, ShortcutsPresenter.Scenes(ConnectedState(), new HotkeySettings(), builtIn).Empty);
    }

    [Fact]
    public void ListsEverySceneAndTheSourcesEachOneShows()
    {
        var hotkeys = new HotkeySettings
        {
            Scenes = Map(("Browser", "F13")),
            Sources = new(StringComparer.Ordinal) { ["Just Chatting"] = Map(("Camera", "F14")) },
        };
        var state = ConnectedState(
                new ObsScene("Just Chatting", 0, [Item(1, "Camera"), Item(2, "Sound Alerts"), Item(3, "Camera"), Item(4, "Wizard helper")]),
                new ObsScene("Browser", 1, [Item(1, "Brave")]),
                new ObsScene("Empty", 2, []))
            with { Drafts = new HashSet<string>(StringComparer.Ordinal) { "Wizard helper" } };

        var view = ShortcutsPresenter.Scenes(state, hotkeys, builtIn: true);

        Assert.Null(view.Empty);
        Assert.Equal(
            new[]
            {
                new ShortcutRowView("scene:Just Chatting", "Just Chatting", "Switch to Just Chatting", null),
                new ShortcutRowView("scene:Browser", "Browser", "Switch to Browser", "F13"),
                new ShortcutRowView("scene:Empty", "Empty", "Switch to Empty", null),
            },
            view.Scenes);
        Assert.Collection(view.Sources,
            group =>
            {
                Assert.Equal("Just Chatting", group.Scene);
                Assert.Equal("2 sources, 1 with a shortcut", group.Summary);
                Assert.True(group.AnySet);
                Assert.Equal(
                    new[]
                    {
                        new ShortcutRowView(HotkeyBindingMapper.SourceBindingId("Just Chatting", "Camera"), "Camera", "Camera", "F14"),
                        new ShortcutRowView(HotkeyBindingMapper.SourceBindingId("Just Chatting", "Sound Alerts"), "Sound Alerts", "Sound Alerts", null),
                    },
                    group.Rows);
            },
            group =>
            {
                Assert.Equal("Browser", group.Scene);
                Assert.Equal("1 source", group.Summary);
                Assert.False(group.AnySet);
            });
    }

    [Theory]
    [InlineData(1, 0, "1 source")]
    [InlineData(2, 0, "2 sources")]
    [InlineData(2, 1, "2 sources, 1 with a shortcut")]
    [InlineData(3, 2, "3 sources, 2 with shortcuts")]
    public void SummarisesASceneInOneLine(int sources, int withShortcut, string expected) =>
        Assert.Equal(expected, ShortcutsPresenter.SourceSummary(sources, withShortcut));

    [Fact]
    public void SettingAndClearingASceneShortcut()
    {
        var hotkeys = new HotkeySettings();

        ShortcutsPresenter.SetScene(hotkeys, "Just Chatting", " F13 ");
        Assert.Equal(Map(("Just Chatting", "F13")), hotkeys.Scenes);

        ShortcutsPresenter.SetScene(hotkeys, "Just Chatting", " ");
        ShortcutsPresenter.SetScene(hotkeys, "Never set", null);
        Assert.Empty(hotkeys.Scenes);
    }

    [Fact]
    public void ClearingASceneLastSourceShortcutLeavesNothingBehind()
    {
        var hotkeys = new HotkeySettings();

        ShortcutsPresenter.SetSource(hotkeys, "A", "Cam", "F13");
        ShortcutsPresenter.SetSource(hotkeys, "A", "Mic", " F14 ");
        Assert.Equal(Map(("Cam", "F13"), ("Mic", "F14")), hotkeys.Sources["A"]);

        ShortcutsPresenter.SetSource(hotkeys, "A", "Cam", null);
        Assert.Equal(Map(("Mic", "F14")), hotkeys.Sources["A"]);

        ShortcutsPresenter.SetSource(hotkeys, "A", "Mic", "");
        ShortcutsPresenter.SetSource(hotkeys, "B", "Cam", null);
        Assert.Empty(hotkeys.Sources);
    }

    [Fact]
    public void ListsShortcutsSetOnOtherPagesWithWhereToChangeThemAndWhatsWrong()
    {
        var statuses = new[]
        {
            Status("app:mute-mic", "Mute/unmute mic", "F13", HotkeyStatusKind.Registered),
            Status("sound:1", "Air horn", "Ctrl+Alt+KeyA", HotkeyStatusKind.Registered),
            Status("sticker:2", "Heart", "F15", HotkeyStatusKind.UsedByAnotherApp, "Another app is using this shortcut."),
            Status("sticker-group:3", "Hearts", "F16", HotkeyStatusKind.DuplicateInApp, "Already used by Heart."),
            Status("text:4", "Banner", "F17", HotkeyStatusKind.Invalid, "Add a letter."),
            Status("screen:5", "BRB", "F18", HotkeyStatusKind.Registered),
            Status("scene:Live", "Switch to Live", "F19", HotkeyStatusKind.Registered),
            Status(HotkeyBindingMapper.SourceBindingId("Live", "Cam"), "Show/hide Cam in Live", "F20", HotkeyStatusKind.Registered),
        };

        Assert.Equal(
            new[]
            {
                new OtherShortcutView("Air horn", "Ctrl + Alt + A", "Soundboard", "/soundboard", null),
                new OtherShortcutView("Heart", "F15", "Stickers", "/stickers", "Another app is using this shortcut."),
                new OtherShortcutView("Hearts", "F16", "Stickers", "/stickers", "Already used by Heart."),
                new OtherShortcutView("Banner", "F17", "Text & banners", "/text", "Add a letter."),
                new OtherShortcutView("BRB", "F18", "Screens", "/screens", null),
            },
            ShortcutsPresenter.Others(statuses));
    }

    [Fact]
    public void A_sound_key_waiting_for_her_to_go_live_shows_a_note_not_a_problem()
    {
        var statuses = new[]
        {
            Status("app:mute-mic", "Mute/unmute mic", "Ctrl+KeyM", HotkeyStatusKind.Registered),
            Status("sound:1", "Air horn", "Ctrl+Alt+Digit1", HotkeyStatusKind.Standby, HotkeyBindingMapper.StandbyMessage),
            Status("sound:2", "Applause", "Ctrl+KeyM", HotkeyStatusKind.DuplicateInApp, "Already used by Mute/unmute mic."),
            Status("sound:3", "Drum roll", "F14", HotkeyStatusKind.Registered),
            Status("sticker:4", "Heart", "F15", HotkeyStatusKind.Registered),
        };

        var others = ShortcutsPresenter.Others(statuses);

        Assert.Equal(
            new[]
            {
                new OtherShortcutView("Air horn", "Ctrl + Alt + 1", "Soundboard", "/soundboard", null, HotkeyBindingMapper.StandbyMessage),
                // A clash still shows while her sound keys are off, so she can fix it before she goes live.
                new OtherShortcutView("Applause", "Ctrl + M", "Soundboard", "/soundboard", "Already used by Mute/unmute mic.", null),
                // While her sound keys are on, there's nothing to say.
                new OtherShortcutView("Drum roll", "F14", "Soundboard", "/soundboard", null, null),
                new OtherShortcutView("Heart", "F15", "Stickers", "/stickers", null, null),
            },
            others);
        Assert.Equal("Works while you're live, or while you test your keys.", HotkeyBindingMapper.StandbyMessage);
    }

    [Fact]
    public void The_sound_keys_note_shows_only_when_a_sound_has_a_key()
    {
        var withSound = ShortcutsPresenter.Others([Status("sound:1", "Air horn", "Ctrl+Alt+Digit1", HotkeyStatusKind.Standby, HotkeyBindingMapper.StandbyMessage)]);
        var withoutSound = ShortcutsPresenter.Others(
        [
            Status("app:mute-mic", "Mute/unmute mic", "Ctrl+KeyM", HotkeyStatusKind.Registered),
            Status("sticker:2", "Heart", "F15", HotkeyStatusKind.Registered),
            Status("text:3", "Banner", "F17", HotkeyStatusKind.Registered),
            Status("screen:4", "BRB", "F18", HotkeyStatusKind.Registered),
        ]);

        Assert.True(ShortcutsPresenter.AnySoundKeys(withSound));
        Assert.False(ShortcutsPresenter.AnySoundKeys(withoutSound));
        Assert.False(ShortcutsPresenter.AnySoundKeys([]));
        Assert.Throws<ArgumentNullException>(() => ShortcutsPresenter.AnySoundKeys(null!));
        Assert.Contains("while you're live", ShortcutsPresenter.SoundKeysNote, StringComparison.Ordinal);
        Assert.Contains("Test keys", ShortcutsPresenter.SoundKeysNote, StringComparison.Ordinal);
        Assert.Contains("Your other shortcuts work all the time.", ShortcutsPresenter.SoundKeysNote, StringComparison.Ordinal);
    }

    private static AppSettings ReadySettings(VideoEngineKind? engine)
    {
        var settings = new AppSettings { VideoEngine = engine };
        var twitch = settings.Destinations.First(d => d.Id == DestinationSettings.TwitchId);
        twitch.Enabled = true;
        twitch.ServerUrl = DestinationSettings.TwitchDefaultServer;
        return settings;
    }

    private static string? Key(string id) => id == DestinationSettings.TwitchId ? "live_123" : null;

    private static Dictionary<string, string> Map(params (string Name, string Keys)[] entries) =>
        entries.ToDictionary(e => e.Name, e => e.Keys, StringComparer.Ordinal);

    private static ObsSceneItem Item(int id, string source) =>
        new(id, source, "color_source_v3", ObsSourceKind.Color, 0, true, false, false, ObsTransform.Identity);

    private static ObsStudioState ConnectedState(params ObsScene[] scenes) =>
        ObsStudioState.Disconnected("Overlay") with { Connected = true, Scenes = scenes };

    private static HotkeyBindingStatus Status(string id, string name, string keys, HotkeyStatusKind kind, string? message = "Ready.")
    {
        Assert.True(HotkeyGesture.TryParse(keys, out var gesture, out _));
        return new HotkeyBindingStatus(new HotkeyBinding(id, name, gesture, new HotkeyIntent(HotkeyIntentKind.PlaySound)), new HotkeyCheckResult(kind, message));
    }
}
