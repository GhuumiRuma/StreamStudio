using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Hotkeys;

public sealed class HotkeyBindingMapperTests
{
    [Fact]
    public void MapsStateAndSettingsToBindingsAndIgnoresEmptyHotkeys()
    {
        var sound = new SoundItem { Id = "snd", Name = "Air horn", Hotkey = "Ctrl+Alt+KeyA" };
        var state = new StudioState
        {
            Soundboards = [new Soundboard { Sounds = [sound, new SoundItem { Id = "ignored" }] }],
            Stickers = [new Sticker { Id = "st", Name = "Sticker", Hotkey = "F13" }],
            StickerGroups = [new StickerGroup { Id = "grp", Name = "Group", Hotkey = "Numpad1" }],
            Texts = [new TextItem { Id = "txt", Name = "Text", Hotkey = "Ctrl+Alt+KeyT" }],
            Screens = [new Screen { Id = "brb", Name = "BRB", Hotkey = "Ctrl+Alt+KeyB" }]
        };
        var settings = new HotkeySettings { StopAllSounds = "Ctrl+Alt+KeyS", ClearScreen = "Ctrl+Alt+KeyC", MuteMic = "Ctrl+Alt+KeyM" };

        var bindings = HotkeyBindingMapper.CreateBindings(state, settings);

        Assert.Equal(8, bindings.Count);
        Assert.Contains(bindings, b => b.Id == "sound:snd" && b.Intent.Kind == HotkeyIntentKind.PlaySound);
        Assert.Contains(bindings, b => b.Id == "app:stop-all-sounds" && b.Intent.Kind == HotkeyIntentKind.StopAllSounds);
        Assert.Contains(bindings, b => b.Id == "app:mute-mic" && b.Name == "Mute/unmute mic" && b.Intent.Kind == HotkeyIntentKind.ToggleMicMute);
        Assert.DoesNotContain(bindings, b => b.Id.Contains("ignored", StringComparison.Ordinal));
    }

    [Fact]
    public void DetectsDuplicatesInApp()
    {
        Assert.True(HotkeyGesture.TryParse("Ctrl+Alt+KeyS", out var gesture, out _));
        var statuses = HotkeyBindingMapper.MarkDuplicates([
            new HotkeyBinding("one", "One", gesture, new HotkeyIntent(HotkeyIntentKind.StopAllSounds)),
            new HotkeyBinding("two", "Two", gesture, new HotkeyIntent(HotkeyIntentKind.ClearScreen))
        ]);
        Assert.Equal(HotkeyStatusKind.Registered, statuses[0].Status.Status);
        Assert.Equal(HotkeyStatusKind.DuplicateInApp, statuses[1].Status.Status);
        Assert.Equal("one", statuses[1].Status.ConflictingBindingId);
    }

    [Fact]
    public void GoLiveAndStopStreamingHaveTheirOwnShortcuts()
    {
        var bindings = HotkeyBindingMapper.CreateBindings(new StudioState(), new HotkeySettings { GoLive = "F13", StopStreaming = "Ctrl+Alt+F13" });

        Assert.Collection(bindings,
            b =>
            {
                Assert.Equal(HotkeyBindingMapper.GoLiveId, b.Id);
                Assert.Equal("Go live", b.Name);
                Assert.Equal(new HotkeyIntent(HotkeyIntentKind.GoLive), b.Intent);
            },
            b =>
            {
                Assert.Equal(HotkeyBindingMapper.StopStreamingId, b.Id);
                Assert.Equal("Stop streaming", b.Name);
                Assert.Equal(new HotkeyIntent(HotkeyIntentKind.StopStreaming), b.Intent);
            });
    }

    [Fact]
    public void SceneAndSourceShortcutsOnlyWorkWhileTheEngineOrObsIsConnected()
    {
        var settings = new HotkeySettings
        {
            Scenes = Map(("Just Chatting", "F14")),
            Sources = new(StringComparer.Ordinal) { ["Just Chatting"] = Map(("Camera", "F15")) },
        };
        var scene = new ObsScene("Just Chatting", 0, [Item(1, "Camera")]);

        Assert.Empty(HotkeyBindingMapper.CreateBindings(new StudioState(), settings));
        Assert.Empty(HotkeyBindingMapper.CreateBindings(new StudioState(), settings, ObsStudioState.Disconnected("Overlay") with { Scenes = [scene] }));
        Assert.Collection(HotkeyBindingMapper.CreateBindings(new StudioState(), settings, Connected(scene)),
            b =>
            {
                Assert.Equal("scene:Just Chatting", b.Id);
                Assert.Equal("Switch to Just Chatting", b.Name);
                Assert.Equal(new HotkeyIntent(HotkeyIntentKind.SwitchScene, "Just Chatting"), b.Intent);
            },
            b =>
            {
                Assert.Equal(HotkeyBindingMapper.SourceBindingId("Just Chatting", "Camera"), b.Id);
                Assert.Equal("Show/hide Camera in Just Chatting", b.Name);
                Assert.Equal(new HotkeyIntent(HotkeyIntentKind.ToggleSource, "Just Chatting", SourceName: "Camera"), b.Intent);
            });
    }

    [Fact]
    public void ShortcutsLeftBehindByDeletedScenesAndSourcesDontHoldOnToTheirKeys()
    {
        var settings = new HotkeySettings
        {
            Scenes = Map(("Gone", "F14"), ("Live", "F15")),
            Sources = new(StringComparer.Ordinal)
            {
                ["Gone"] = Map(("Camera", "F16")),
                ["Live"] = Map(("Removed", "F17"), ("Wizard helper", "F18"), ("Camera", "F19"), ("Bad", "not a key")),
            },
        };
        var state = Connected(new ObsScene("Live", 0, [Item(1, "Camera"), Item(2, "Wizard helper"), Item(3, "Bad")]))
            with { Drafts = new HashSet<string>(StringComparer.Ordinal) { "Wizard helper" } };

        var ids = HotkeyBindingMapper.CreateBindings(new StudioState(), settings, state).Select(b => b.Id).ToArray();

        Assert.Equal(["scene:Live", HotkeyBindingMapper.SourceBindingId("Live", "Camera")], ids);
    }

    [Fact]
    public void OlderKindsOfShortcutComeFirstSoTheyWinAClash()
    {
        var state = new StudioState { Stickers = [new Sticker { Id = "st", Name = "Sticker", Hotkey = "F20" }] };
        var settings = new HotkeySettings
        {
            MuteMic = "F13",
            GoLive = "F14",
            StopStreaming = "F15",
            Scenes = Map(("B", "F16"), ("A", "F17")),
            Sources = new(StringComparer.Ordinal) { ["A"] = Map(("Cam", "F18")) },
        };
        var scenes = Connected(new ObsScene("A", 0, [Item(1, "Cam")]), new ObsScene("B", 1, []));

        var ids = HotkeyBindingMapper.CreateBindings(state, settings, scenes).Select(b => b.Id).ToArray();

        Assert.Equal(["app:mute-mic", "sticker:st", "app:go-live", "app:stop-streaming", "scene:A", "scene:B", HotkeyBindingMapper.SourceBindingId("A", "Cam")], ids);
    }

    [Fact]
    public void ASourceShownTwiceInASceneGetsOneShortcutAndEachSceneHasItsOwn()
    {
        var settings = new HotkeySettings
        {
            Sources = new(StringComparer.Ordinal) { ["A"] = Map(("Cam", "F18")), ["B"] = Map(("Cam", "F19")) },
        };
        var scenes = Connected(new ObsScene("A", 0, [Item(1, "Cam"), Item(2, "Cam")]), new ObsScene("B", 1, [Item(1, "Cam")]));

        var ids = HotkeyBindingMapper.CreateBindings(new StudioState(), settings, scenes).Select(b => b.Id).ToArray();

        Assert.Equal([HotkeyBindingMapper.SourceBindingId("A", "Cam"), HotkeyBindingMapper.SourceBindingId("B", "Cam")], ids);
    }

    [Fact]
    public void SourceIdsDontMixUpSceneAndSourceNames() =>
        Assert.NotEqual(HotkeyBindingMapper.SourceBindingId("Just", "Chatting Camera"), HotkeyBindingMapper.SourceBindingId("Just Chatting", "Camera"));

    private static Dictionary<string, string> Map(params (string Name, string Keys)[] entries) =>
        entries.ToDictionary(e => e.Name, e => e.Keys, StringComparer.Ordinal);

    private static ObsSceneItem Item(int id, string source) =>
        new(id, source, "color_source_v3", ObsSourceKind.Color, 0, true, false, false, ObsTransform.Identity);

    private static ObsStudioState Connected(params ObsScene[] scenes) =>
        ObsStudioState.Disconnected("Overlay") with { Connected = true, Scenes = scenes };
}
