using StreamStudio.Core.Common;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Hotkeys;

/// <summary>
/// How a shortcut is doing. <see cref="Standby"/> (0.10.0) is a sound's key while she isn't live or testing her keys: it's
/// set and has no clash, but isn't registered, so her game and other apps get those keys. It isn't a problem.
/// </summary>
public enum HotkeyStatusKind { Registered, UsedByAnotherApp, DuplicateInApp, Invalid, NotSet, Standby }

public sealed record HotkeyCheckResult(HotkeyStatusKind Status, string? Message, string? ConflictingBindingId = null);

public enum HotkeyIntentKind { PlaySound, ToggleSticker, ToggleStickerGroup, ToggleText, ToggleScreen, StopAllSounds, ClearScreen, ToggleMicMute, GoLive, StopStreaming, SwitchScene, ToggleSource, ToggleChatWindow, ToggleRecording, PauseRecording, MarkMoment }

/// <summary>What a shortcut does. <see cref="TargetId"/> is the item id, or the scene name for scenes and sources.</summary>
public sealed record HotkeyIntent(HotkeyIntentKind Kind, string? TargetId = null, string Area = StudioAreas.All, string? SourceName = null);

public sealed record HotkeyBinding(string Id, string Name, HotkeyGesture Gesture, HotkeyIntent Intent)
{
    /// <summary>
    /// Kept in the list, so clashes with her other shortcuts still show, but not registered: a sound's key while she
    /// isn't live or testing her keys (see <see cref="ISoundKeys"/>).
    /// </summary>
    public bool Standby { get; init; }
}

public sealed record HotkeyBindingStatus(HotkeyBinding Binding, HotkeyCheckResult Status);

public interface IHotkeyService : IDisposable, INotifyChanged
{
    IReadOnlyList<HotkeyBindingStatus> Current { get; }
    HotkeyCheckResult Check(HotkeyGesture? gesture, string? ignoreBindingId = null);
    IDisposable SuspendAll();
}

public static class HotkeyBindingMapper
{
    public const string GoLiveId = "app:go-live";
    public const string StopStreamingId = "app:stop-streaming";
    public const string ToggleRecordingId = "app:toggle-recording";
    public const string PauseRecordingId = "app:pause-recording";
    public const string MarkMomentId = "app:mark-moment";
    public const string ChatWindowId = "app:chat-window";
    public const string ChatWindowName = "Lock/unlock chat window";
    public const string SoundIdPrefix = "sound:";

    /// <summary>What a sound's key says while it's waiting for her to go live or test her keys. Not a problem.</summary>
    public const string StandbyMessage = "Works while you're live, or while you test your keys.";

    public static string SoundBindingId(string soundId) => SoundIdPrefix + soundId;

    public static bool IsSoundBinding(string bindingId) => bindingId.StartsWith(SoundIdPrefix, StringComparison.Ordinal);

    public static string SceneBindingId(string sceneName) => "scene:" + sceneName;

    public static string SourceBindingId(string sceneName, string sourceName) => "source:" + sceneName + "\u001F" + sourceName;

    /// <summary>
    /// Every shortcut that's set. Scene and source shortcuts are only made for scenes and sources that exist right now
    /// (<paramref name="scenes"/>), so one left behind by a deleted scene doesn't hold on to its keys. The chat window's
    /// shortcut is only made while the window is open (<paramref name="chatWindowOpen"/>): it only locks and unlocks the
    /// open window, so its keys aren't held while she doesn't use it. Sounds' keys are always made, but stand by (see
    /// <see cref="HotkeyBinding.Standby"/>) unless <paramref name="soundKeysOn"/>: they only take their keys while she's
    /// live or testing them (0.10.0), and clashes still show while they wait. Shortcuts that were there first win a clash,
    /// so the problem shows next to the one just recorded.
    /// </summary>
    public static IReadOnlyList<HotkeyBinding> CreateBindings(StudioState state, HotkeySettings settings, ObsStudioState? scenes = null, bool chatWindowOpen = false, bool soundKeysOn = false)
    {
        var bindings = new List<HotkeyBinding>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        Add(settings.StopAllSounds, "app:stop-all-sounds", "Stop all sounds", new HotkeyIntent(HotkeyIntentKind.StopAllSounds));
        Add(settings.ClearScreen, "app:clear-screen", "Clear screen", new HotkeyIntent(HotkeyIntentKind.ClearScreen, Area: StudioAreas.Screens));
        Add(settings.MuteMic, "app:mute-mic", "Mute/unmute mic", new HotkeyIntent(HotkeyIntentKind.ToggleMicMute));

        foreach (var sound in state.Soundboards.SelectMany(b => b.Sounds))
            Add(sound.Hotkey, SoundBindingId(sound.Id), string.IsNullOrWhiteSpace(sound.Name) ? "Sound" : sound.Name, new HotkeyIntent(HotkeyIntentKind.PlaySound, sound.Id), standby: !soundKeysOn);
        foreach (var sticker in state.Stickers)
            Add(sticker.Hotkey, "sticker:" + sticker.Id, string.IsNullOrWhiteSpace(sticker.Name) ? "Sticker" : sticker.Name, new HotkeyIntent(HotkeyIntentKind.ToggleSticker, sticker.Id, StudioAreas.Stickers));
        foreach (var group in state.StickerGroups)
            Add(group.Hotkey, "sticker-group:" + group.Id, string.IsNullOrWhiteSpace(group.Name) ? "Sticker group" : group.Name, new HotkeyIntent(HotkeyIntentKind.ToggleStickerGroup, group.Id, StudioAreas.Stickers));
        foreach (var text in state.Texts)
            Add(text.Hotkey, "text:" + text.Id, string.IsNullOrWhiteSpace(text.Name) ? "Text" : text.Name, new HotkeyIntent(HotkeyIntentKind.ToggleText, text.Id, StudioAreas.Texts));
        foreach (var screen in state.Screens)
            Add(screen.Hotkey, "screen:" + screen.Id, string.IsNullOrWhiteSpace(screen.Name) ? "Screen" : screen.Name, new HotkeyIntent(HotkeyIntentKind.ToggleScreen, screen.Id, StudioAreas.Screens));

        Add(settings.GoLive, GoLiveId, "Go live", new HotkeyIntent(HotkeyIntentKind.GoLive));
        Add(settings.StopStreaming, StopStreamingId, "Stop streaming", new HotkeyIntent(HotkeyIntentKind.StopStreaming));
        Add(settings.ToggleRecording, ToggleRecordingId, "Start/stop recording", new HotkeyIntent(HotkeyIntentKind.ToggleRecording));
        Add(settings.PauseRecording, PauseRecordingId, "Pause/resume recording", new HotkeyIntent(HotkeyIntentKind.PauseRecording));
        Add(settings.MarkMoment, MarkMomentId, "Mark this moment", new HotkeyIntent(HotkeyIntentKind.MarkMoment));
        if (scenes is { Connected: true })
        {
            foreach (var scene in scenes.Scenes)
            {
                if (settings.Scenes.TryGetValue(scene.Name, out var shortcut))
                    Add(shortcut, SceneBindingId(scene.Name), "Switch to " + scene.Name, new HotkeyIntent(HotkeyIntentKind.SwitchScene, scene.Name));
            }

            foreach (var scene in scenes.Scenes)
            {
                if (!settings.Sources.TryGetValue(scene.Name, out var sources)) continue;
                foreach (var item in scenes.ItemsShown(scene))
                {
                    if (sources.TryGetValue(item.SourceName, out var shortcut))
                        Add(shortcut, SourceBindingId(scene.Name, item.SourceName), $"Show/hide {item.SourceName} in {scene.Name}", new HotkeyIntent(HotkeyIntentKind.ToggleSource, scene.Name, SourceName: item.SourceName));
                }
            }
        }

        // Last, so a shortcut she already had keeps its keys if it's the same as the chat window's (Ctrl+Alt+C at first).
        if (chatWindowOpen) Add(settings.ChatWindow, ChatWindowId, ChatWindowName, new HotkeyIntent(HotkeyIntentKind.ToggleChatWindow));
        return bindings;

        void Add(string? text, string id, string name, HotkeyIntent intent, bool standby = false)
        {
            if (HotkeyGesture.TryParse(text, out var gesture, out _) && ids.Add(id)) bindings.Add(new HotkeyBinding(id, name, gesture, intent) { Standby = standby });
        }
    }

    /// <summary>
    /// The first shortcut with some keys gets them; later ones with the same keys are duplicates. A shortcut standing by
    /// still wins its keys (so which one wins doesn't change when she goes live), and is marked
    /// <see cref="HotkeyStatusKind.Standby"/> instead of ready.
    /// </summary>
    public static IReadOnlyList<HotkeyBindingStatus> MarkDuplicates(IEnumerable<HotkeyBinding> bindings)
    {
        var list = bindings.ToList();
        var firstByGesture = new Dictionary<string, HotkeyBinding>(StringComparer.Ordinal);
        var statuses = new List<HotkeyBindingStatus>(list.Count);
        foreach (var binding in list)
        {
            var key = binding.Gesture.ToCanonicalString();
            if (firstByGesture.TryGetValue(key, out var other))
            {
                statuses.Add(new HotkeyBindingStatus(binding, new HotkeyCheckResult(HotkeyStatusKind.DuplicateInApp, $"Already used by {other.Name}.", other.Id)));
            }
            else
            {
                firstByGesture[key] = binding;
                statuses.Add(new HotkeyBindingStatus(binding, binding.Standby
                    ? new HotkeyCheckResult(HotkeyStatusKind.Standby, StandbyMessage)
                    : new HotkeyCheckResult(HotkeyStatusKind.Registered, "Ready.")));
            }
        }
        return statuses;
    }
}
