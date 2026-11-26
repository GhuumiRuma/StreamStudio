using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Common;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Layouts;

/// <summary>
/// TikTok's own tall picture (built-in engine only): where each item goes in it, and whether it shows there. An item
/// with no place of its own follows the normal picture, so TikTok shows the middle of it.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when <see cref="Editing"/>, <see cref="View"/> or
/// <see cref="Problem"/> changes.
/// </summary>
public interface ITikTokLayout : INotifyChanged
{
    /// <summary>The scene whose TikTok picture she's arranging (the live picture shows it), or null.</summary>
    string? Editing { get; }

    /// <summary>That scene's TikTok picture as last read, or null while it loads or when it couldn't be read.</summary>
    TikTokLayoutView? View { get; }

    /// <summary>Why the TikTok picture couldn't be read or shown, in plain words, or null.</summary>
    string? Problem { get; }

    /// <summary>
    /// Starts arranging a scene's TikTok picture: the live picture shows it and <see cref="View"/> keeps up with it.
    /// Null stops, and the live picture goes back to normal.
    /// </summary>
    Task EditAsync(string? sceneName, CancellationToken cancellationToken = default);

    /// <summary>A scene's TikTok picture as it is now, or null when the scene isn't there. Other failures are thrown.</summary>
    Task<TikTokLayoutView?> GetAsync(string sceneName, CancellationToken cancellationToken = default);

    /// <summary>Changes items in a scene's TikTok picture, all or nothing. A failure is thrown, in plain words.</summary>
    Task ApplyAsync(string sceneName, IReadOnlyList<TikTokItemChange> changes, CancellationToken cancellationToken = default);
}

/// <summary>
/// A change to one item in TikTok's picture: <see cref="Reset"/> (follow the normal picture again), then
/// <see cref="Shown"/>, then <see cref="Transform"/> (its own place there).
/// </summary>
public sealed record TikTokItemChange(int Id)
{
    public ObsTransform? Transform { get; init; }

    public bool? Shown { get; init; }

    public bool Reset { get; init; }

    public JsonObject ToJson()
    {
        var json = new JsonObject { ["sceneItemId"] = Id };
        if (Reset) json["reset"] = true;
        if (Shown is bool shown) json["shown"] = shown;
        if (Transform is { } transform) json["sceneItemTransform"] = transform.ToRequestJson();
        return json;
    }
}

/// <summary>
/// A scene's TikTok picture. <see cref="Scene"/> lists its items top first, like the normal picture's, with where each
/// one is in TikTok's picture; <see cref="ObsSceneItem.Enabled"/> is false for items that don't show there.
/// </summary>
public sealed record TikTokLayoutView(string SceneName, int Width, int Height, bool WholePicture, ObsScene Scene, IReadOnlySet<int> Hidden, IReadOnlySet<int> Following)
{
    /// <summary>True when the item is hidden on TikTok only (it may still show on Twitch).</summary>
    public bool IsHidden(int id) => Hidden.Contains(id);

    /// <summary>True when the item has no place of its own in TikTok's picture.</summary>
    public bool Follows(int id) => Following.Contains(id);

    /// <summary>Items that are chat boxes from another site (Twitch chat). They stay off TikTok unless she shows them there.</summary>
    public IReadOnlySet<int> ChatBoxes { get; init; } = new HashSet<int>();

    /// <summary>True when the item is a chat box from another site.</summary>
    public bool IsChatBox(int id) => ChatBoxes.Contains(id);

    public bool SameAs(TikTokLayoutView? other) =>
        other is not null
        && string.Equals(SceneName, other.SceneName, StringComparison.Ordinal)
        && Width == other.Width
        && Height == other.Height
        && WholePicture == other.WholePicture
        && Scene.Items.SequenceEqual(other.Scene.Items)
        && Hidden.SetEquals(other.Hidden)
        && Following.SetEquals(other.Following)
        && ChatBoxes.SetEquals(other.ChatBoxes);

    /// <summary>
    /// Reads EngineGetTikTokLayout's answer (items bottom first). The rest of what an item is (its kind, whether it's
    /// locked or a group, its place in the stack) comes from <paramref name="main"/>, the scene's normal picture.
    /// </summary>
    public static TikTokLayoutView FromJson(string sceneName, JsonElement answer, ObsScene? main)
    {
        ArgumentNullException.ThrowIfNull(sceneName);
        var width = Int(answer, "canvasWidth", ObsVerticalLayout.CanvasWidth);
        var height = Int(answer, "canvasHeight", ObsVerticalLayout.CanvasHeight);
        var wholePicture = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("wholePicture", out var whole) && whole.ValueKind == JsonValueKind.True;
        var mainItems = new Dictionary<int, ObsSceneItem>();
        foreach (var item in main?.Items ?? [])
        {
            mainItems[item.Id] = item;
        }

        var items = new List<ObsSceneItem>();
        var hidden = new HashSet<int>();
        var following = new HashSet<int>();
        var chatBoxes = new HashSet<int>();
        if (answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            var position = 0;
            foreach (var entry in list.EnumerateArray())
            {
                var bottomFirst = position++;
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var id = Int(entry, "sceneItemId", -1);
                if (id < 0) continue;
                var name = entry.TryGetProperty("sourceName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                var enabled = !entry.TryGetProperty("sceneItemEnabled", out var e) || e.ValueKind != JsonValueKind.False;
                var shown = !entry.TryGetProperty("shown", out var s) || s.ValueKind != JsonValueKind.False;
                var custom = entry.TryGetProperty("custom", out var c) && c.ValueKind == JsonValueKind.True;
                var chat = entry.TryGetProperty("chat", out var ch) && ch.ValueKind == JsonValueKind.True;
                var transform = entry.TryGetProperty("sceneItemTransform", out var t) && t.ValueKind == JsonValueKind.Object ? ObsTransform.FromJson(t) : ObsTransform.Identity;
                if (!shown) hidden.Add(id);
                if (!custom) following.Add(id);
                if (chat) chatBoxes.Add(id);
                mainItems.TryGetValue(id, out var twin);
                items.Add(new ObsSceneItem(
                    id,
                    name,
                    twin?.InputKind,
                    twin?.Kind ?? ObsSourceKind.Other,
                    twin?.Index ?? bottomFirst,
                    enabled && shown,
                    twin?.Locked ?? false,
                    twin?.IsGroup ?? false,
                    transform));
            }
        }

        items.Reverse();
        return new TikTokLayoutView(sceneName, width, height, wholePicture, new ObsScene(sceneName, main?.Index ?? 0, items), hidden, following)
        {
            ChatBoxes = chatBoxes,
        };
    }

    private static int Int(JsonElement e, string name, int fallback) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : fallback;
}
