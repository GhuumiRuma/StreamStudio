using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Presentation.Tools;

/// <summary>The kinds of overlay items that have a position on the stage.</summary>
public enum StageItemKind { Sticker, Goal, Timer, Text, Chat }

/// <summary>Identifies one positioned item across kinds.</summary>
public readonly record struct StageItemRef(StageItemKind Kind, string Id);

/// <summary>A positioned overlay item as the stage editor sees it. <see cref="Box"/> is a copy; change the studio through <see cref="StageItems.SetBox"/>.</summary>
public sealed record StageItem(StageItemKind Kind, string Id, string Label, LayoutBox Box, bool Visible, bool LockAspect)
{
    public StageItemRef Ref => new(Kind, Id);
}

/// <summary>
/// Reads and changes the positions of stickers, goals, timers, texts and the chat box in a <see cref="StudioState"/>.
/// Stickers, goals, timers and texts share the overlay's item layer and are ordered by <see cref="LayoutBox.Z"/>;
/// the chat box is drawn on its own layer above them.
/// </summary>
public static class StageItems
{
    public const string ChatId = "chat";

    /// <summary>The studio area to pass to <see cref="IStudioService.Update"/> when changing an item of this kind.</summary>
    public static string AreaOf(StageItemKind kind) => kind switch
    {
        StageItemKind.Sticker => StudioAreas.Stickers,
        StageItemKind.Goal => StudioAreas.Goals,
        StageItemKind.Timer => StudioAreas.Timers,
        StageItemKind.Text => StudioAreas.Texts,
        StageItemKind.Chat => StudioAreas.Chat,
        _ => StudioAreas.All,
    };

    /// <summary>
    /// All positioned items, bottom to top as the overlay draws them. The chat box is included (last) only while the chat overlay is enabled.
    /// With a <paramref name="scene"/>, texts that don't belong to that scene are left out; null lists everything.
    /// </summary>
    public static IReadOnlyList<StageItem> FromStudio(StudioState state, string? scene = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        var items = LayerItems(state, scene).Select(entry => entry.Item).ToList();
        if (state.Chat.Enabled)
        {
            items.Add(ChatItem(state.Chat));
        }

        return items;
    }

    public static StageItem? Find(StudioState state, StageItemRef item, string? scene = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (item.Kind == StageItemKind.Chat)
        {
            return item.Id == ChatId ? ChatItem(state.Chat) : null;
        }

        return LayerItems(state, scene).Select(entry => entry.Item).FirstOrDefault(candidate => candidate.Ref == item);
    }

    /// <summary>Replaces an item's box. Call it on the mutable clone inside <see cref="IStudioService.Update"/>. Returns false when the item doesn't exist.</summary>
    public static bool SetBox(StudioState state, StageItemRef item, LayoutBox box)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(box);
        var copy = box.Clone();
        switch (item.Kind)
        {
            case StageItemKind.Sticker when state.Stickers.FirstOrDefault(s => s.Id == item.Id) is { } sticker:
                sticker.Box = copy;
                return true;
            case StageItemKind.Goal when state.Goals.FirstOrDefault(g => g.Id == item.Id) is { } goal:
                goal.Box = copy;
                return true;
            case StageItemKind.Timer when state.Timers.FirstOrDefault(t => t.Id == item.Id) is { } timer:
                timer.Box = copy;
                return true;
            case StageItemKind.Text when state.Texts.FirstOrDefault(t => t.Id == item.Id) is { } text:
                text.Box = copy;
                return true;
            case StageItemKind.Chat when item.Id == ChatId:
                state.Chat.Box = copy;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Moves an item up (positive <paramref name="steps"/>) or down among the items on the shared item layer and renumbers
    /// their Z values 0..n-1. Use int.MaxValue / int.MinValue for "bring to front" / "send to back". The chat box has its
    /// own layer and never moves. Returns false when the item's place didn't change. Call it inside
    /// <see cref="IStudioService.Update"/> with <see cref="StudioAreas.All"/>, because items of several kinds may be renumbered.
    /// </summary>
    public static bool MoveLayer(StudioState state, StageItemRef item, int steps)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (item.Kind == StageItemKind.Chat || steps == 0)
        {
            return false;
        }

        var ordered = LayerItems(state).ToList();
        var index = ordered.FindIndex(entry => entry.Item.Ref == item);
        if (index < 0)
        {
            return false;
        }

        var target = (int)Math.Clamp((long)index + steps, 0, ordered.Count - 1);
        if (target == index)
        {
            return false;
        }

        var moving = ordered[index];
        ordered.RemoveAt(index);
        ordered.Insert(target, moving);
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Box.Z = i;
        }

        return true;
    }

    /// <summary>The Z for a new item so it appears in front of everything already on the item layer.</summary>
    public static int NextZ(StudioState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var boxes = LayerItems(state).Select(entry => entry.Box).ToList();
        return boxes.Count == 0 ? 0 : boxes.Max(box => box.Z) + 1;
    }

    // Live boxes (not copies) of the item-layer entries, in draw order: by Z, then kind (sticker, goal, timer, text,
    // matching the renderer's DOM order for equal Z), then list order. With a scene, texts of other scenes are skipped.
    private static IEnumerable<(StageItem Item, LayoutBox Box)> LayerItems(StudioState state, string? scene = null)
    {
        var entries = new List<(StageItem Item, LayoutBox Box, int KindOrder, int Index)>();
        for (var i = 0; i < state.Stickers.Count; i++)
        {
            var s = state.Stickers[i];
            entries.Add((new StageItem(StageItemKind.Sticker, s.Id, Label(s.Name, "Sticker"), s.Box.Clone(), s.Visible, s.LockAspect), s.Box, 0, i));
        }

        for (var i = 0; i < state.Goals.Count; i++)
        {
            var g = state.Goals[i];
            entries.Add((new StageItem(StageItemKind.Goal, g.Id, Label(g.Title, "Goal"), g.Box.Clone(), g.Visible, false), g.Box, 1, i));
        }

        for (var i = 0; i < state.Timers.Count; i++)
        {
            var t = state.Timers[i];
            entries.Add((new StageItem(StageItemKind.Timer, t.Id, Label(t.Name, "Timer"), t.Box.Clone(), t.Visible, false), t.Box, 2, i));
        }

        for (var i = 0; i < state.Texts.Count; i++)
        {
            var t = state.Texts[i];
            if (scene is not null && !SceneVisibility.IsShownIn(t, scene))
            {
                continue;
            }

            entries.Add((new StageItem(StageItemKind.Text, t.Id, Label(t.Name, "Text"), t.Box.Clone(), t.Visible, false), t.Box, 3, i));
        }

        return entries
            .OrderBy(entry => entry.Box.Z)
            .ThenBy(entry => entry.KindOrder)
            .ThenBy(entry => entry.Index)
            .Select(entry => (entry.Item, entry.Box));
    }

    private static StageItem ChatItem(ChatOverlaySettings chat) =>
        new(StageItemKind.Chat, ChatId, "Chat", chat.Box.Clone(), chat.Enabled && chat.Visible, false);

    private static string Label(string? name, string fallback) => string.IsNullOrWhiteSpace(name) ? fallback : name.Trim();
}

/// <summary>The vertical safe zone: the centre 9:16 strip of the 1920x1080 stage that Vertical (crop) keeps.</summary>
public static class SafeZone
{
    /// <summary>True when an enabled platform uses Vertical (crop), so editors should show the safe zone.</summary>
    public static bool ShouldShow(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Destinations.Any(d => d.Enabled && d.Mode == DestinationMode.Vertical);
    }

    /// <summary>True when the box (including its rotation) lies horizontally inside the safe zone, so it appears on vertical streams too.</summary>
    public static bool Contains(LayoutBox box)
    {
        ArgumentNullException.ThrowIfNull(box);
        var radians = box.Rotation * Math.PI / 180.0;
        var halfWidth = (Math.Abs(box.Width * Math.Cos(radians)) + Math.Abs(box.Height * Math.Sin(radians))) / 2.0;
        var centre = box.X + box.Width / 2.0;
        const double tolerance = 0.5;
        return centre - halfWidth >= Stage.VerticalSafeLeft - tolerance && centre + halfWidth <= Stage.VerticalSafeRight + tolerance;
    }

    /// <summary>True when any part of the box (including its rotation) lies horizontally inside the safe zone, so a vertical crop shows it.</summary>
    public static bool Overlaps(LayoutBox box)
    {
        ArgumentNullException.ThrowIfNull(box);
        var radians = box.Rotation * Math.PI / 180.0;
        var halfWidth = (Math.Abs(box.Width * Math.Cos(radians)) + Math.Abs(box.Height * Math.Sin(radians))) / 2.0;
        var centre = box.X + box.Width / 2.0;
        const double tolerance = 0.5;
        return centre + halfWidth > Stage.VerticalSafeLeft + tolerance && centre - halfWidth < Stage.VerticalSafeRight - tolerance;
    }
}
