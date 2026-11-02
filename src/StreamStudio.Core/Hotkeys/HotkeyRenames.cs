using System.Text.Json;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Hotkeys;

public enum HotkeyRenameKind { Scene, Source }

/// <summary>A scene or source that was renamed.</summary>
public sealed record HotkeyRename(HotkeyRenameKind Kind, string OldName, string NewName);

/// <summary>
/// Keeps scene and source shortcuts working when a scene or source is renamed, in Stream Studio or in OBS while Stream
/// Studio is connected. They're saved by name, so they move to the new name when OBS (or the video engine) says so.
/// </summary>
public static class HotkeyRenames
{
    /// <summary>The rename an OBS event announces, or null for any other event.</summary>
    public static HotkeyRename? FromEvent(ObsEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var (kind, oldKey, newKey) = e.EventType switch
        {
            "SceneNameChanged" => (HotkeyRenameKind.Scene, "oldSceneName", "sceneName"),
            "InputNameChanged" => (HotkeyRenameKind.Source, "oldInputName", "inputName"),
            _ => (HotkeyRenameKind.Scene, null, null),
        };
        if (oldKey is null || newKey is null || e.EventData.ValueKind != JsonValueKind.Object) return null;
        var oldName = Name(e.EventData, oldKey);
        var newName = Name(e.EventData, newKey);
        return string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) || string.Equals(oldName, newName, StringComparison.Ordinal)
            ? null
            : new HotkeyRename(kind, oldName, newName);
    }

    private static string? Name(JsonElement data, string key) =>
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>True when <see cref="Apply"/> would move a shortcut, so settings are only saved when something moves.</summary>
    public static bool Affects(HotkeySettings settings, HotkeyRename rename)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rename);
        if (rename.Kind == HotkeyRenameKind.Scene && (settings.Scenes.ContainsKey(rename.OldName) || settings.Sources.ContainsKey(rename.OldName))) return true;
        return settings.Sources.Values.Any(s => s.ContainsKey(rename.OldName));
    }

    /// <summary>
    /// Moves the shortcuts to the new name. Names are unique in OBS, so anything already saved under the new name was
    /// left behind by a scene or source that's gone, and the renamed one's shortcut replaces it.
    /// </summary>
    public static void Apply(HotkeySettings settings, HotkeyRename rename)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(rename);
        if (rename.Kind == HotkeyRenameKind.Scene)
        {
            Move(settings.Scenes, rename.OldName, rename.NewName);
            Move(settings.Sources, rename.OldName, rename.NewName);
        }

        // A scene can also sit inside another scene, where it's shown and hidden like a source.
        foreach (var sources in settings.Sources.Values) Move(sources, rename.OldName, rename.NewName);
    }

    private static void Move<T>(Dictionary<string, T> map, string from, string to)
    {
        if (map.Remove(from, out var value)) map[to] = value;
    }
}
