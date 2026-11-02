using StreamStudio.Core.Layouts;
using StreamStudio.Core.Obs;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>What "Move and resize" can do to the picked things, from its panel, its right-click menu and the keyboard.</summary>
public enum ArrangeCommand
{
    FitToPicture,
    StretchToPicture,
    Center,
    Reset,
    TurnRight,
    TurnLeft,
    TurnAround,
    FlipHorizontally,
    FlipVertically,
    BringToFront,
    BringForward,
    SendBackward,
    SendToBack,
    LineUpLeft,
    LineUpCenters,
    LineUpRight,
    LineUpTops,
    LineUpMiddles,
    LineUpBottoms,
    SpreadAcross,
    SpreadDown,
    FreeSize,
    FitInBox,
    FillBox,
    StretchInBox,
    RemoveCrop,

    /// <summary>TikTok's picture only: the picked things go back to where they are on Twitch (TikTok shows its middle).</summary>
    MatchMain,

    // These don't change the layout, so the editor handles them itself.
    SelectAll,
    Unselect,
    Unlock,
    ToggleSnap,

    /// <summary>TikTok's picture only: hides the picked things there, or shows them again. Twitch keeps them.</summary>
    ToggleTikTok,
}

/// <summary>What the commands need to know: the picture's size and the video engine's quirks.</summary>
/// <param name="BoxFlipStaysInPlace">False for OBS 29 and older, which draw a flipped picture outside its box.</param>
/// <param name="StayOnTop">The alerts overlay's item: things brought to the front stay under it.</param>
public sealed record ArrangeContext(double CanvasWidth, double CanvasHeight, bool BoxFlipStaysInPlace = true, int? StayOnTop = null);

/// <summary>Hiding things on TikTok's picture, or showing them there again (see <see cref="ArrangePresenter.PlanTikTokToggle"/>).</summary>
public sealed record TikTokToggle(string SceneName, bool Show, IReadOnlyList<TikTokItemChange> Changes, string Description);

/// <summary>A line in the right-click menu. <see cref="Checked"/> is null for plain actions.</summary>
public sealed record ArrangeMenuItem(ArrangeCommand Command, string Label, string? Shortcut = null, bool Enabled = true, bool? Checked = null);

/// <summary>One of the ways a picture can sit in its box, in plain words.</summary>
public sealed record FitModeChoice(ObsFitMode Mode, ArrangeCommand Command, string Label, string Description);

/// <summary>
/// Turns the editor's commands into layout changes for <see cref="ILayoutHistory.ChangeAsync"/>, so every one of them can
/// be undone, and builds its right-click menu. Locked things are never moved (but can still change places front to back).
/// </summary>
public static class ArrangePresenter
{
    public const double SmallNudge = 1;
    public const double BigNudge = 10;

    public static IReadOnlyList<FitModeChoice> FitModes { get; } =
    [
        new(ObsFitMode.Free, ArrangeCommand.FreeSize, "Free", "No box: resizing changes the picture itself."),
        new(ObsFitMode.Fit, ArrangeCommand.FitInBox, "Fit", "All of the picture shows inside its box, keeping its shape."),
        new(ObsFitMode.Fill, ArrangeCommand.FillBox, "Fill", "The picture covers its whole box, keeping its shape. Edges that spill over are cut off."),
        new(ObsFitMode.Stretch, ArrangeCommand.StretchInBox, "Stretch", "The picture is stretched to fill its box exactly."),
    ];

    /// <summary>
    /// What the commands need for a scene: the picture's size (1920x1080 until known), whether a flipped boxed picture
    /// stays in its box (OBS 30 and later, and the built-in engine), and the alerts overlay that stays on top.
    /// </summary>
    public static ArrangeContext ContextFor(ObsStudioState state, ObsScene? scene, bool keepOverlayOnTop = true)
    {
        ArgumentNullException.ThrowIfNull(state);
        var (width, height) = state.Video is { BaseWidth: > 0, BaseHeight: > 0 } video ? (video.BaseWidth, video.BaseHeight) : (1920, 1080);
        var overlay = keepOverlayOnTop && scene is not null && !string.IsNullOrEmpty(state.OverlaySourceName)
            ? scene.Items.FirstOrDefault(i => string.Equals(i.SourceName, state.OverlaySourceName, StringComparison.Ordinal))?.Id
            : null;
        return new ArrangeContext(width, height, state.Capabilities.ObsAtLeast(30), overlay);
    }

    /// <summary>The change a command makes to the picked things, or null when it changes nothing (or isn't a layout change).</summary>
    public static LayoutChange? Plan(ArrangeCommand command, ObsScene? scene, LayoutSelection? selection, ArrangeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TryPick(scene, selection, out var picked)) return null;
        var movable = picked.Where(i => !i.Locked).ToList();
        var w = context.CanvasWidth;
        var h = context.CanvasHeight;
        switch (command)
        {
            case ArrangeCommand.BringToFront:
            case ArrangeCommand.BringForward:
            case ArrangeCommand.SendBackward:
            case ArrangeCommand.SendToBack:
            {
                var bottomFirst = BottomFirst(scene!);
                var move = command switch
                {
                    ArrangeCommand.BringToFront => ObsStackMove.ToFront,
                    ArrangeCommand.BringForward => ObsStackMove.Forward,
                    ArrangeCommand.SendBackward => ObsStackMove.Backward,
                    _ => ObsStackMove.ToBack,
                };
                var order = ObsArrange.Restack(bottomFirst, picked.Select(i => i.Id).ToArray(), move, context.StayOnTop);
                if (order.SequenceEqual(bottomFirst)) return null;
                var subject = Subject(picked);
                var description = command switch
                {
                    ArrangeCommand.BringToFront => $"Bring {subject} to the front",
                    ArrangeCommand.BringForward => $"Bring {subject} forward",
                    ArrangeCommand.SendBackward => $"Send {subject} backward",
                    _ => $"Send {subject} to the back",
                };
                return new LayoutChange(scene!.Name, description) { BottomFirst = order };
            }

            case ArrangeCommand.LineUpLeft:
            case ArrangeCommand.LineUpCenters:
            case ArrangeCommand.LineUpRight:
            case ArrangeCommand.LineUpTops:
            case ArrangeCommand.LineUpMiddles:
            case ArrangeCommand.LineUpBottoms:
            {
                var edge = command switch
                {
                    ArrangeCommand.LineUpLeft => ObsAlignEdge.Left,
                    ArrangeCommand.LineUpCenters => ObsAlignEdge.CenterHorizontally,
                    ArrangeCommand.LineUpRight => ObsAlignEdge.Right,
                    ArrangeCommand.LineUpTops => ObsAlignEdge.Top,
                    ArrangeCommand.LineUpMiddles => ObsAlignEdge.CenterVertically,
                    _ => ObsAlignEdge.Bottom,
                };
                // Locked things don't move, but still count towards the group's outline that the others line up with.
                var moved = ObsArrange.Align(Transforms(picked), edge, w, h).Where(m => movable.Exists(i => i.Id == m.Id)).ToArray();
                var description = picked.Count == 1
                    ? $"Move {Subject(picked)} to the {EdgeWord(edge)}"
                    : $"Line up {Subject(picked)}";
                return Change(scene!, description, moved);
            }

            case ArrangeCommand.SpreadAcross:
            case ArrangeCommand.SpreadDown:
                return movable.Count < 3 ? null : Change(scene!, $"Spread out {Subject(movable)}", ObsArrange.Distribute(Transforms(movable), command == ArrangeCommand.SpreadAcross));

            case ArrangeCommand.Center:
                return Change(scene!, $"Center {Subject(movable)}", ObsArrange.CenterOnCanvas(Transforms(movable), w, h));

            case ArrangeCommand.MatchMain:
                return movable.Count == 0 ? null : new LayoutChange(scene!.Name, $"Match Twitch: {Subject(movable)}") { MatchMain = movable.Select(i => i.Id).ToArray() };
        }

        Func<ObsTransform, ObsTransform>? edit = command switch
        {
            ArrangeCommand.FitToPicture => t => ObsLayoutMath.ApplyPreset(t, ObsLayoutPreset.Fit, w, h),
            ArrangeCommand.StretchToPicture => t => ObsLayoutMath.ApplyPreset(t, ObsLayoutPreset.Stretch, w, h),
            ArrangeCommand.Reset => t => ObsLayoutMath.Reset(t, w, h),
            ArrangeCommand.TurnRight => t => ObsLayoutMath.RotateBy(t, 90),
            ArrangeCommand.TurnLeft => t => ObsLayoutMath.RotateBy(t, -90),
            ArrangeCommand.TurnAround => t => ObsLayoutMath.RotateBy(t, 180),
            ArrangeCommand.FlipHorizontally => t => ObsLayoutMath.Flip(t, horizontal: true, context.BoxFlipStaysInPlace),
            ArrangeCommand.FlipVertically => t => ObsLayoutMath.Flip(t, horizontal: false, context.BoxFlipStaysInPlace),
            ArrangeCommand.FreeSize => t => ObsLayoutMath.WithFitMode(t, ObsFitMode.Free, w, h),
            ArrangeCommand.FitInBox => t => ObsLayoutMath.WithFitMode(t, ObsFitMode.Fit, w, h),
            ArrangeCommand.FillBox => t => ObsLayoutMath.WithFitMode(t, ObsFitMode.Fill, w, h),
            ArrangeCommand.StretchInBox => t => ObsLayoutMath.WithFitMode(t, ObsFitMode.Stretch, w, h),
            ArrangeCommand.RemoveCrop => t => ObsLayoutMath.WithCrop(t, 0, 0, 0, 0),
            _ => null,
        };
        if (edit is null) return null;
        var subjectText = Subject(movable);
        var text = command switch
        {
            ArrangeCommand.FitToPicture => $"Fit {subjectText} to the whole picture",
            ArrangeCommand.StretchToPicture => $"Stretch {subjectText} over the whole picture",
            ArrangeCommand.Reset => $"Reset {subjectText}",
            ArrangeCommand.TurnRight => $"Turn {subjectText} right",
            ArrangeCommand.TurnLeft => $"Turn {subjectText} left",
            ArrangeCommand.TurnAround => $"Turn {subjectText} upside down",
            ArrangeCommand.FlipHorizontally => $"Flip {subjectText} horizontally",
            ArrangeCommand.FlipVertically => $"Flip {subjectText} vertically",
            ArrangeCommand.FreeSize => $"Take {subjectText} out of its box",
            ArrangeCommand.FitInBox => $"Fit {subjectText} in its box",
            ArrangeCommand.FillBox => $"Fill {subjectText}'s box",
            ArrangeCommand.StretchInBox => $"Stretch {subjectText} to its box",
            _ => $"Remove the crop from {subjectText}",
        };
        return Change(scene!, text, movable.Select(i => new ObsItemTransform(i.Id, edit(i.Transform))).ToArray());
    }

    /// <summary>A one-click layout (Fill, Fit, a corner...) for every picked thing that isn't locked.</summary>
    public static LayoutChange? PlanPreset(ObsLayoutPreset preset, string title, ObsScene? scene, LayoutSelection? selection, ArrangeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TryPick(scene, selection, out var picked)) return null;
        var movable = picked.Where(i => !i.Locked).ToList();
        var moved = movable.Select(i => new ObsItemTransform(i.Id, ObsLayoutMath.ApplyPreset(i.Transform, preset, context.CanvasWidth, context.CanvasHeight))).ToArray();
        return Change(scene!, $"{title}: {Subject(movable)}", moved);
    }

    /// <summary>Sets how far the picked things are turned (degrees clockwise), each around its own centre.</summary>
    public static LayoutChange? PlanRotation(double degrees, ObsScene? scene, LayoutSelection? selection)
    {
        if (!double.IsFinite(degrees) || !TryPick(scene, selection, out var picked)) return null;
        var movable = picked.Where(i => !i.Locked).ToList();
        var moved = movable.Select(i => new ObsItemTransform(i.Id, ObsLayoutMath.SetRotation(i.Transform, degrees))).ToArray();
        return Change(scene!, $"Turn {Subject(movable)}", moved);
    }

    /// <summary>Where a fitted or filled picture sits inside its box (an <see cref="ObsAlignment"/> value).</summary>
    public static LayoutChange? PlanBoxAlignment(int alignment, ObsScene? scene, LayoutSelection? selection)
    {
        if (!TryPick(scene, selection, out var picked)) return null;
        var movable = picked.Where(i => !i.Locked && i.Transform.HasBounds).ToList();
        var moved = movable.Select(i => new ObsItemTransform(i.Id, ObsLayoutMath.RetrimFill(i.Transform with { BoundsAlignment = alignment }))).ToArray();
        return Change(scene!, $"Move the picture inside {Subject(movable)}'s box", moved);
    }

    /// <summary>Puts the main picked thing exactly in <paramref name="box"/> (the exact position and size fields).</summary>
    public static LayoutChange? PlanBox(ObsBox box, ObsScene? scene, LayoutSelection? selection)
    {
        if (!TryPick(scene, selection, out var picked)) return null;
        var item = picked[^1];
        if (item.Locked || ObsLayoutMath.ApplyBoxKeepingFill(item.Transform, box) is not { } next) return null;
        return Change(scene!, $"Move {Subject([item])}", [new ObsItemTransform(item.Id, next)]);
    }

    /// <summary>
    /// Arrow keys: moves the picked things by a few pixels. Presses close together become one undo step.
    /// </summary>
    public static LayoutChange? PlanNudge(double dx, double dy, ObsScene? scene, LayoutSelection? selection)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy) || (dx == 0 && dy == 0) || !TryPick(scene, selection, out var picked)) return null;
        var movable = picked.Where(i => !i.Locked).ToList();
        if (movable.Count == 0) return null;
        var moved = movable.Select(i => new ObsItemTransform(i.Id, ObsLayoutMath.Move(i.Transform, dx, dy))).ToArray();
        return Change(scene!, $"Move {Subject(movable)}", moved) is { } change
            ? change with { MergeKey = "nudge:" + string.Join(',', movable.Select(i => i.Id).Order()) }
            : null;
    }

    /// <summary>
    /// Puts one of "My layouts" back as one undo step (see <see cref="SavedLayoutMath.Apply"/>): a one-thing layout goes
    /// on the picked things, a bigger one finds its things by name, then by kind. Null when nothing would change.
    /// </summary>
    public static LayoutChange? PlanSavedLayout(SavedLayout layout, ObsScene? scene, LayoutSelection? selection, ArrangeContext context)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(context);
        if (scene is null) return null;
        var changes = SavedLayoutMath.Apply(layout, scene.Items, selection?.Ids ?? [], context.CanvasWidth, context.CanvasHeight, context.BoxFlipStaysInPlace);
        var order = changes.BottomFirstOrder is { } wanted && !wanted.SequenceEqual(BottomFirst(scene)) ? wanted : null;
        var moved = Change(scene, "", changes.Transforms)?.Transforms ?? [];
        if (moved.Count == 0 && order is null) return null;
        return new LayoutChange(scene.Name, $"Use the layout “{layout.Name}”") { Transforms = moved, BottomFirst = order };
    }

    /// <summary>The arrow-key step: 1 pixel, or 10 with Shift (like OBS and Streamlabs).</summary>
    public static (double Dx, double Dy)? NudgeForKey(string? key, bool shift)
    {
        var step = shift ? BigNudge : SmallNudge;
        return key switch
        {
            "ArrowLeft" => (-step, 0),
            "ArrowRight" => (step, 0),
            "ArrowUp" => (0, -step),
            "ArrowDown" => (0, step),
            _ => null,
        };
    }

    /// <summary>
    /// The command for a key press in the editor (KeyboardEvent.key), close to OBS's own shortcuts. Null for keys the
    /// editor doesn't use, including plain arrows (see <see cref="NudgeForKey"/>).
    /// </summary>
    public static ArrangeCommand? CommandForKey(string? key, bool ctrl, bool shift, bool alt)
    {
        if (alt || string.IsNullOrEmpty(key)) return null;
        if (!ctrl) return key == "Escape" ? ArrangeCommand.Unselect : null;
        if (shift) return null;
        return key.Length == 1
            ? char.ToUpperInvariant(key[0]) switch
            {
                'A' => ArrangeCommand.SelectAll,
                'F' => ArrangeCommand.FitToPicture,
                'S' => ArrangeCommand.StretchToPicture,
                'D' => ArrangeCommand.Center,
                'R' => ArrangeCommand.Reset,
                _ => null,
            }
            : key switch
            {
                "Home" => ArrangeCommand.BringToFront,
                "ArrowUp" => ArrangeCommand.BringForward,
                "ArrowDown" => ArrangeCommand.SendBackward,
                "End" => ArrangeCommand.SendToBack,
                _ => null,
            };
    }

    /// <summary>The keyboard shortcut shown next to a command, or null.</summary>
    public static string? Shortcut(ArrangeCommand command) => command switch
    {
        ArrangeCommand.SelectAll => "Ctrl+A",
        ArrangeCommand.FitToPicture => "Ctrl+F",
        ArrangeCommand.StretchToPicture => "Ctrl+S",
        ArrangeCommand.Center => "Ctrl+D",
        ArrangeCommand.Reset => "Ctrl+R",
        ArrangeCommand.BringToFront => "Ctrl+Home",
        ArrangeCommand.BringForward => "Ctrl+↑",
        ArrangeCommand.SendBackward => "Ctrl+↓",
        ArrangeCommand.SendToBack => "Ctrl+End",
        ArrangeCommand.Unselect => "Esc",
        _ => null,
    };

    /// <summary>True for the commands that change the front-to-back order, which TikTok's picture takes from Twitch's.</summary>
    public static bool ChangesOrder(ArrangeCommand command) =>
        command is ArrangeCommand.BringToFront or ArrangeCommand.BringForward or ArrangeCommand.SendBackward or ArrangeCommand.SendToBack;

    /// <summary>
    /// TikTok's picture: hides the picked things there, or shows them there again when they're all hidden. Twitch keeps
    /// them either way. Null when nothing is picked.
    /// </summary>
    public static TikTokToggle? PlanTikTokToggle(TikTokLayoutView? view, LayoutSelection? selection)
    {
        if (view is null || !TryPick(view.Scene, selection, out var picked)) return null;
        var show = picked.All(i => view.IsHidden(i.Id));
        var changes = picked.Select(i => new TikTokItemChange(i.Id) { Shown = show }).ToArray();
        var description = show
            ? $"{Subject(picked)} shown on TikTok again."
            : $"{Subject(picked)} hidden on TikTok. Twitch still shows {(picked.Count == 1 ? "it" : "them")}.";
        return new TikTokToggle(view.SceneName, show, changes, description);
    }

    /// <summary>
    /// TikTok's picture: a plain note when the picked things include a chat box from another site (Twitch chat), which
    /// stays off TikTok unless she shows it there herself. Null when none of them is one.
    /// </summary>
    public static string? TikTokChatNote(TikTokLayoutView? view, IReadOnlyList<ObsSceneItem> picked)
    {
        ArgumentNullException.ThrowIfNull(picked);
        if (view is null) return null;
        var chat = picked.Where(i => view.IsChatBox(i.Id)).ToList();
        if (chat.Count == 0) return null;
        return chat.All(i => view.IsHidden(i.Id))
            ? "Chat from other sites stays off TikTok, because TikTok's rules for going live don't allow it. Twitch still shows it."
            : "You chose to show chat from another site on TikTok. TikTok's rules for going live don't allow that, so hiding it on TikTok is the safer choice.";
    }

    /// <summary>
    /// The right-click menu, in groups. Clicking empty space offers Select all and snapping; one thing gets its own
    /// actions; several get lining up and spreading out too. Disabled lines say what's possible without hiding it.
    /// For TikTok's picture (<paramref name="tiktok"/>), the front-to-back order is left out (it's Twitch's) and
    /// "Match Twitch" and hiding on TikTok come in.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<ArrangeMenuItem>> Menu(ObsScene? scene, LayoutSelection? selection, bool snap, TikTokLayoutView? tiktok = null)
    {
        var groups = new List<IReadOnlyList<ArrangeMenuItem>>();
        if (!TryPick(scene, selection, out var picked))
        {
            groups.Add([Item(ArrangeCommand.SelectAll, "Select everything", scene is { Items.Count: > 0 })]);
            groups.Add([new ArrangeMenuItem(ArrangeCommand.ToggleSnap, "Snap into place", Checked: snap)]);
            return groups;
        }

        var movable = picked.Where(i => !i.Locked).ToList();
        var canMove = movable.Count > 0;
        if (picked.Count > 1)
        {
            groups.Add(
            [
                Item(ArrangeCommand.LineUpLeft, "Line up left edges", canMove),
                Item(ArrangeCommand.LineUpCenters, "Line up centers", canMove),
                Item(ArrangeCommand.LineUpRight, "Line up right edges", canMove),
                Item(ArrangeCommand.LineUpTops, "Line up top edges", canMove),
                Item(ArrangeCommand.LineUpMiddles, "Line up middles", canMove),
                Item(ArrangeCommand.LineUpBottoms, "Line up bottom edges", canMove),
            ]);
            groups.Add(
            [
                Item(ArrangeCommand.SpreadAcross, "Spread out across", movable.Count > 2),
                Item(ArrangeCommand.SpreadDown, "Spread out down", movable.Count > 2),
                Item(ArrangeCommand.Center, "Center as a group", canMove),
            ]);
        }
        else
        {
            groups.Add(
            [
                Item(ArrangeCommand.FitToPicture, "Fit to the whole picture", canMove),
                Item(ArrangeCommand.StretchToPicture, "Stretch over the whole picture", canMove),
                Item(ArrangeCommand.Center, "Center", canMove),
                Item(ArrangeCommand.Reset, "Reset to its original size", canMove),
            ]);
        }

        groups.Add(
        [
            Item(ArrangeCommand.TurnRight, "Turn right 90°", canMove),
            Item(ArrangeCommand.TurnLeft, "Turn left 90°", canMove),
            Item(ArrangeCommand.FlipHorizontally, "Flip horizontally", canMove),
            Item(ArrangeCommand.FlipVertically, "Flip vertically", canMove),
        ]);
        if (tiktok is null)
        {
            groups.Add(
            [
                Item(ArrangeCommand.BringToFront, "Bring to front"),
                Item(ArrangeCommand.BringForward, "Bring forward"),
                Item(ArrangeCommand.SendBackward, "Send backward"),
                Item(ArrangeCommand.SendToBack, "Send to back"),
            ]);
        }
        else
        {
            var allHidden = picked.All(i => tiktok.IsHidden(i.Id));
            groups.Add(
            [
                Item(ArrangeCommand.MatchMain, "Match Twitch", movable.Exists(i => !tiktok.Follows(i.Id))),
                Item(ArrangeCommand.ToggleTikTok, allHidden ? "Show on TikTok" : "Hide on TikTok"),
            ]);
        }

        var extras = new List<ArrangeMenuItem>();
        if (movable.Any(i => i.Transform is { CropLeft: > 0 } or { CropTop: > 0 } or { CropRight: > 0 } or { CropBottom: > 0 }))
        {
            extras.Add(Item(ArrangeCommand.RemoveCrop, "Remove the crop"));
        }

        if (picked.Any(i => i.Locked))
        {
            extras.Add(Item(ArrangeCommand.Unlock, picked.Count == 1 ? "Unlock it" : "Unlock them"));
        }

        if (extras.Count > 0) groups.Add(extras);
        return groups;
    }

    /// <summary>How a change names what it changed: “Camera”, or "3 things".</summary>
    public static string Subject(IReadOnlyList<ObsSceneItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Count == 1 ? $"“{items[0].SourceName}”" : $"{items.Count} things";
    }

    /// <summary>The scene's item ids, bottom of the stack first.</summary>
    public static IReadOnlyList<int> BottomFirst(ObsScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return scene.Items.OrderBy(i => i.Index).Select(i => i.Id).ToArray();
    }

    /// <summary>The picked things that are still in the scene, in the order they were picked (the main one last).</summary>
    public static IReadOnlyList<ObsSceneItem> Picked(ObsScene? scene, LayoutSelection? selection)
    {
        TryPick(scene, selection, out var picked);
        return picked;
    }

    /// <summary>Says in plain words why a command changed nothing.</summary>
    public static string NothingDone(ObsScene? scene, LayoutSelection? selection)
    {
        var picked = Picked(scene, selection);
        if (picked.Count == 0) return "Select something on the picture first.";
        if (picked.All(i => i.Locked)) return picked.Count == 1 ? $"“{picked[0].SourceName}” is locked. Unlock it to move it." : "They're locked. Unlock them to move them.";
        return "That's already done.";
    }

    private static ArrangeMenuItem Item(ArrangeCommand command, string label, bool enabled = true) => new(command, label, Shortcut(command), enabled);

    private static bool TryPick(ObsScene? scene, LayoutSelection? selection, out List<ObsSceneItem> picked)
    {
        picked = [];
        if (scene is null || selection is null || selection.IsEmpty) return false;
        var byId = scene.Items.ToDictionary(i => i.Id);
        foreach (var id in selection.Ids)
        {
            if (byId.TryGetValue(id, out var item)) picked.Add(item);
        }

        return picked.Count > 0;
    }

    private static List<ObsItemTransform> Transforms(IEnumerable<ObsSceneItem> items) => items.Select(i => new ObsItemTransform(i.Id, i.Transform)).ToList();

    private static LayoutChange? Change(ObsScene scene, string description, IReadOnlyList<ObsItemTransform> moved)
    {
        var current = scene.Items.ToDictionary(i => i.Id);
        var changed = moved.Where(m => current.TryGetValue(m.Id, out var item) && !ObsLayoutMath.SamePlace(item.Transform, m.Transform)).ToArray();
        return changed.Length == 0 ? null : new LayoutChange(scene.Name, description) { Transforms = changed };
    }

    private static string EdgeWord(ObsAlignEdge edge) => edge switch
    {
        ObsAlignEdge.Left => "left edge",
        ObsAlignEdge.CenterHorizontally => "middle",
        ObsAlignEdge.Right => "right edge",
        ObsAlignEdge.Top => "top",
        ObsAlignEdge.CenterVertically => "middle",
        _ => "bottom",
    };
}
