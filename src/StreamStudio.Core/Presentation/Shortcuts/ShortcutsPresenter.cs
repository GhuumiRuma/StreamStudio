using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Presentation.Shortcuts;

/// <summary>One shortcut on the Shortcuts page.</summary>
/// <param name="BindingId">The shortcut's id (see <see cref="HotkeyBindingMapper"/>), so the recorder can say whether it works.</param>
/// <param name="Target">The scene or source name the shortcut is saved under.</param>
public sealed record ShortcutRowView(string BindingId, string Target, string Label, string? Value);

/// <summary>The show/hide shortcuts for the sources in one scene.</summary>
/// <param name="Summary">How many sources there are and how many have a shortcut, for the line she clicks to open it.</param>
public sealed record ShortcutSourceGroupView(string Scene, string Summary, bool AnySet, IReadOnlyList<ShortcutRowView> Rows);

/// <summary>The scene and source shortcuts.</summary>
/// <param name="Empty">Why there's nothing to list yet, or null.</param>
public sealed record ShortcutScenesView(IReadOnlyList<ShortcutRowView> Scenes, IReadOnlyList<ShortcutSourceGroupView> Sources, string? Empty);

/// <summary>A shortcut set on a sound, sticker, text or screen, and the page where it's changed.</summary>
/// <param name="Problem">Why it doesn't work (another app has it, it's used twice...), or null.</param>
/// <param name="Note">
/// Something to know that isn't a problem, or null: a sound's key only works while she's live or testing her keys (0.10.0).
/// </param>
public sealed record OtherShortcutView(string Name, string Keys, string Where, string Href, string? Problem, string? Note = null);

/// <summary>The Shortcuts &amp; Stream Deck page, and what the go live and stop shortcuts check before they act.</summary>
public static class ShortcutsPresenter
{
    public const string StopNote = "Stop streaming stops straight away, without asking, so give it a key you won't press by mistake.";

    public const string MicNote = "The mic shortcut works anywhere, even while you're in a game. If you have more than one mic, choose which one it mutes in Studio, under Sound.";

    public const string ChatWindowNote = "The chat window shortcut works while the chat window is open: it unlocks it so you can move it, resize it or scroll back, and locks it again so clicks go through to your game. You can also lock and unlock it from the chat in Studio, the Chat overlay page or the tray.";

    /// <summary>Under the shortcuts set elsewhere, when some are sounds' keys (0.10.0).</summary>
    public const string SoundKeysNote = "Sound keys work while you're live, or while you test them with Test keys on the Soundboard page. The rest of the time, your game and other apps get those keys. Your other shortcuts work all the time.";

    public const string EngineNotReady = "The video engine isn't ready yet. Open Stream Studio to see why.";

    public const string ObsNotConnected = "Stream Studio isn't connected to OBS. Open Stream Studio and connect OBS first.";

    public const string NoMic = "There's no microphone to mute. Add one in Studio, under Sound.";

    /// <summary>Why the go live shortcut can't go live right now, or null when it can.</summary>
    public static string? GoLiveBlocked(AppSettings settings, ToolsStatus tools, ObsStatus obs, Func<string, string?> getKey)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(getKey);
        return GoLivePresenter.DisabledReason(settings, tools, getKey) ?? ControlBlocked(settings, obs);
    }

    /// <summary>Why the stop shortcut can't stop the stream, or null when it can.</summary>
    public static string? StopBlocked(AppSettings settings, ObsStatus obs)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(obs);
        return ControlBlocked(settings, obs);
    }

    /// <summary>
    /// With her own OBS, Stream Studio only starts and stops the stream when she's allowed it, the same as the Go live
    /// button. Said up front on the page, rather than only when a key does nothing.
    /// </summary>
    public static string? StreamingNote(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.UsesBuiltInEngine() || settings.Obs.ControlStreaming
            ? null
            : "These two work once \"Let Stream Studio start and stop streaming in OBS\" is turned on, on the OBS page.";
    }

    /// <summary>Why the mic shortcut found nothing to mute: the engine or OBS isn't there, or there's no mic.</summary>
    public static string MicProblem(AppSettings settings, bool connected)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (connected) return NoMic;
        return settings.UsesBuiltInEngine() ? EngineNotReady : ObsNotConnected;
    }

    /// <summary>The same rule as the Go live button: the engine is running, or her own OBS is connected and she's let Stream Studio control it.</summary>
    private static string? ControlBlocked(AppSettings settings, ObsStatus obs)
    {
        if (settings.UsesBuiltInEngine())
        {
            return obs.State == ObsConnectionState.Connected && obs.BuiltInEngine ? null : EngineNotReady;
        }

        if (obs.State != ObsConnectionState.Connected) return ObsNotConnected;
        return settings.Obs.ControlStreaming ? null : "Turn on \"Let Stream Studio start and stop streaming in OBS\" on the OBS page first.";
    }

    public static ShortcutScenesView Scenes(ObsStudioState state, HotkeySettings hotkeys, bool builtIn)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(hotkeys);
        if (!state.Connected || state.Scenes.Count == 0)
        {
            var empty = builtIn
                ? "Your scenes show up here while the video engine is running."
                : "Your scenes show up here while Stream Studio is connected to OBS.";
            return new ShortcutScenesView([], [], empty);
        }

        var scenes = state.Scenes
            .Select(s => new ShortcutRowView(HotkeyBindingMapper.SceneBindingId(s.Name), s.Name, "Switch to " + s.Name, hotkeys.Scenes.GetValueOrDefault(s.Name)))
            .ToList();
        var groups = new List<ShortcutSourceGroupView>();
        foreach (var scene in state.Scenes)
        {
            var shortcuts = hotkeys.Sources.GetValueOrDefault(scene.Name);
            var rows = state.ItemsShown(scene)
                .Select(i => i.SourceName)
                .Distinct(StringComparer.Ordinal)
                .Select(name => new ShortcutRowView(HotkeyBindingMapper.SourceBindingId(scene.Name, name), name, name, shortcuts?.GetValueOrDefault(name)))
                .ToList();
            if (rows.Count == 0) continue;
            var set = rows.Count(r => !string.IsNullOrWhiteSpace(r.Value));
            groups.Add(new ShortcutSourceGroupView(scene.Name, SourceSummary(rows.Count, set), set > 0, rows));
        }

        return new ShortcutScenesView(scenes, groups, null);
    }

    public static string SourceSummary(int sources, int withShortcut) =>
        (sources == 1 ? "1 source" : $"{sources} sources")
        + (withShortcut == 0 ? string.Empty : withShortcut == 1 ? ", 1 with a shortcut" : $", {withShortcut} with shortcuts");

    /// <summary>Sets or clears (null or blank) the shortcut that switches to a scene.</summary>
    public static void SetScene(HotkeySettings hotkeys, string scene, string? value)
    {
        ArgumentNullException.ThrowIfNull(hotkeys);
        ArgumentException.ThrowIfNullOrEmpty(scene);
        if (string.IsNullOrWhiteSpace(value)) hotkeys.Scenes.Remove(scene);
        else hotkeys.Scenes[scene] = value.Trim();
    }

    /// <summary>Sets or clears (null or blank) the shortcut that shows or hides a source in a scene.</summary>
    public static void SetSource(HotkeySettings hotkeys, string scene, string source, string? value)
    {
        ArgumentNullException.ThrowIfNull(hotkeys);
        ArgumentException.ThrowIfNullOrEmpty(scene);
        ArgumentException.ThrowIfNullOrEmpty(source);
        if (string.IsNullOrWhiteSpace(value))
        {
            if (!hotkeys.Sources.TryGetValue(scene, out var current)) return;
            current.Remove(source);
            if (current.Count == 0) hotkeys.Sources.Remove(scene);
            return;
        }

        if (!hotkeys.Sources.TryGetValue(scene, out var sources))
        {
            sources = new Dictionary<string, string>(StringComparer.Ordinal);
            hotkeys.Sources[scene] = sources;
        }

        sources[source] = value.Trim();
    }

    /// <summary>The shortcuts set on sounds, stickers, texts and screens, in the order they're checked.</summary>
    public static IReadOnlyList<OtherShortcutView> Others(IEnumerable<HotkeyBindingStatus> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var list = new List<OtherShortcutView>();
        foreach (var status in current)
        {
            var place = Place(status.Binding.Id);
            if (place is null) continue;
            var problem = status.Status.Status is HotkeyStatusKind.Invalid or HotkeyStatusKind.DuplicateInApp or HotkeyStatusKind.UsedByAnotherApp
                ? status.Status.Message
                : null;

            // A sound's key waiting for her to go live or test her keys is fine, so it's a note, not a problem.
            var note = status.Status.Status is HotkeyStatusKind.Standby ? HotkeyBindingMapper.StandbyMessage : null;
            list.Add(new OtherShortcutView(status.Binding.Name, status.Binding.Gesture.ToFriendlyString(), place.Value.Where, place.Value.Href, problem, note));
        }

        return list;
    }

    /// <summary>Whether any of the shortcuts set elsewhere is a sound's key, for <see cref="SoundKeysNote"/>.</summary>
    public static bool AnySoundKeys(IReadOnlyList<OtherShortcutView> others)
    {
        ArgumentNullException.ThrowIfNull(others);
        return others.Any(o => o.Href == SoundboardHref);
    }

    private const string SoundboardHref = "/soundboard";

    private static (string Where, string Href)? Place(string bindingId)
    {
        if (HotkeyBindingMapper.IsSoundBinding(bindingId)) return ("Soundboard", SoundboardHref);
        if (bindingId.StartsWith("sticker:", StringComparison.Ordinal) || bindingId.StartsWith("sticker-group:", StringComparison.Ordinal)) return ("Stickers", "/stickers");
        if (bindingId.StartsWith("text:", StringComparison.Ordinal)) return ("Text & banners", "/text");
        if (bindingId.StartsWith("screen:", StringComparison.Ordinal)) return ("Screens", "/screens");
        return null;
    }
}
