using System.Text.Json;
using System.Text.Json.Nodes;

namespace StreamStudio.Core.Obs;

/// <summary>What a source is, in plain words. Decides the icon, the friendly name and which settings form to show.</summary>
public enum ObsSourceKind
{
    Camera,
    Screen,
    Window,
    Game,
    Picture,
    Slideshow,
    Video,
    Text,
    WebPage,
    Overlay,
    Microphone,
    DesktopAudio,
    AppAudio,
    Color,
    Scene,
    Group,
    Other,
}

/// <summary>
/// A scene item's position and size, exactly as obs-websocket reports it (canvas pixels). <see cref="CropToBounds"/> is
/// null when the engine doesn't report it (obs-websocket before 5.5, i.e. OBS 29 and 30.0/30.1), and is then never sent.
/// </summary>
public sealed record ObsTransform(
    double PositionX,
    double PositionY,
    double Rotation,
    double ScaleX,
    double ScaleY,
    int Alignment,
    string BoundsType,
    int BoundsAlignment,
    double BoundsWidth,
    double BoundsHeight,
    int CropLeft,
    int CropTop,
    int CropRight,
    int CropBottom,
    double SourceWidth,
    double SourceHeight,
    bool? CropToBounds = null)
{
    public const string BoundsNone = "OBS_BOUNDS_NONE";
    public const string BoundsStretch = "OBS_BOUNDS_STRETCH";
    public const string BoundsScaleInner = "OBS_BOUNDS_SCALE_INNER";
    public const string BoundsScaleOuter = "OBS_BOUNDS_SCALE_OUTER";
    public const string BoundsScaleToWidth = "OBS_BOUNDS_SCALE_TO_WIDTH";
    public const string BoundsScaleToHeight = "OBS_BOUNDS_SCALE_TO_HEIGHT";
    public const string BoundsMaxOnly = "OBS_BOUNDS_MAX_ONLY";

    public static ObsTransform Identity { get; } = new(0, 0, 0, 1, 1, ObsAlignment.TopLeft, BoundsNone, ObsAlignment.Center, 0, 0, 0, 0, 0, 0, 0, 0);

    public bool HasBounds => !string.IsNullOrEmpty(BoundsType) && !string.Equals(BoundsType, BoundsNone, StringComparison.Ordinal);

    public static ObsTransform FromJson(JsonElement e) => new(
        Number(e, "positionX"),
        Number(e, "positionY"),
        Number(e, "rotation"),
        Number(e, "scaleX", 1),
        Number(e, "scaleY", 1),
        (int)Number(e, "alignment", ObsAlignment.TopLeft),
        e.TryGetProperty("boundsType", out var bt) && bt.ValueKind == JsonValueKind.String ? bt.GetString() ?? BoundsNone : BoundsNone,
        (int)Number(e, "boundsAlignment"),
        Number(e, "boundsWidth"),
        Number(e, "boundsHeight"),
        (int)Number(e, "cropLeft"),
        (int)Number(e, "cropTop"),
        (int)Number(e, "cropRight"),
        (int)Number(e, "cropBottom"),
        Number(e, "sourceWidth"),
        Number(e, "sourceHeight"),
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("cropToBounds", out var ctb) && ctb.ValueKind is JsonValueKind.True or JsonValueKind.False ? ctb.GetBoolean() : null);

    /// <summary>
    /// The writable fields for SetSceneItemTransform. Bounds sizes are only sent with a bounds type, because
    /// obs-websocket rejects a bounds size below 1 (which is what "no bounds" items report).
    /// </summary>
    public JsonObject ToRequestJson()
    {
        var json = new JsonObject
        {
            ["positionX"] = PositionX,
            ["positionY"] = PositionY,
            ["rotation"] = Rotation,
            ["scaleX"] = ScaleX,
            ["scaleY"] = ScaleY,
            ["alignment"] = Alignment,
            ["boundsType"] = string.IsNullOrEmpty(BoundsType) ? BoundsNone : BoundsType,
            ["boundsAlignment"] = BoundsAlignment,
            ["cropLeft"] = Math.Max(0, CropLeft),
            ["cropTop"] = Math.Max(0, CropTop),
            ["cropRight"] = Math.Max(0, CropRight),
            ["cropBottom"] = Math.Max(0, CropBottom),
        };
        if (HasBounds)
        {
            json["boundsWidth"] = Math.Max(1, BoundsWidth);
            json["boundsHeight"] = Math.Max(1, BoundsHeight);
        }

        if (CropToBounds is bool cropToBounds)
        {
            json["cropToBounds"] = cropToBounds;
        }

        return json;
    }

    private static double Number(JsonElement e, string name, double fallback = 0) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : fallback;
}

/// <summary>OBS alignment flags (obs_align): centre is 0; combine LEFT/RIGHT with TOP/BOTTOM.</summary>
public static class ObsAlignment
{
    public const int Center = 0;
    public const int Left = 1;
    public const int Right = 2;
    public const int Top = 4;
    public const int Bottom = 8;
    public const int TopLeft = Top | Left;
    public const int TopRight = Top | Right;
    public const int BottomLeft = Bottom | Left;
    public const int BottomRight = Bottom | Right;
}

/// <summary>One thing in a scene (a camera, a picture, another scene...). <see cref="Index"/> 0 is the bottom of the stack.</summary>
public sealed record ObsSceneItem(
    int Id,
    string SourceName,
    string? InputKind,
    ObsSourceKind Kind,
    int Index,
    bool Enabled,
    bool Locked,
    bool IsGroup,
    ObsTransform Transform);

/// <summary>A scene and its items, top of the stack first (the order OBS shows them).</summary>
public sealed record ObsScene(string Name, int Index, IReadOnlyList<ObsSceneItem> Items)
{
    public bool Contains(string sourceName) => Items.Any(i => string.Equals(i.SourceName, sourceName, StringComparison.Ordinal));
}

public sealed record ObsInputInfo(string Name, string Kind, string UnversionedKind, ObsSourceKind SourceKind);

/// <summary>OBS video settings: the canvas (base) size, the size viewers get (output) and the frame rate.</summary>
public sealed record ObsVideoSettings(int BaseWidth, int BaseHeight, int OutputWidth, int OutputHeight, int FpsNumerator, int FpsDenominator)
{
    public double Fps => FpsDenominator <= 0 ? 0 : (double)FpsNumerator / FpsDenominator;

    public static ObsVideoSettings? FromJson(JsonElement e)
    {
        static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? (int)Math.Round(d) : 0;
        var settings = new ObsVideoSettings(Int(e, "baseWidth"), Int(e, "baseHeight"), Int(e, "outputWidth"), Int(e, "outputHeight"), Int(e, "fpsNumerator"), Int(e, "fpsDenominator"));
        return settings.BaseWidth > 0 && settings.BaseHeight > 0 ? settings : null;
    }
}

public sealed record ObsSceneTransition(string Name, string Kind);

public sealed record ObsSceneTransitionState(
    string? CurrentName,
    int? CurrentDurationMs,
    IReadOnlyList<ObsSceneTransition> Transitions)
{
    public static ObsSceneTransitionState Empty { get; } = new(null, null, []);
}

/// <summary>An entry in an OBS list setting (a camera, a screen, a window, a microphone...).</summary>
public sealed record ObsListItem(string Name, string Value, bool Enabled);

/// <summary>A source that can't show right now, and why (<see cref="CameraBusy"/> or <see cref="GameBlocked"/>).</summary>
public sealed record ObsSourceIssue(string SourceName, string Kind, bool LooksLikeCaptureCard = false)
{
    /// <summary>Another app is using the camera or capture card.</summary>
    public const string CameraBusy = "camera-busy";

    /// <summary>The game won't let game capture in (usually anti-cheat).</summary>
    public const string GameBlocked = "game-blocked";
}

/// <summary>Everything the Studio page shows, as one immutable snapshot.</summary>
public sealed record ObsStudioState(
    bool Connected,
    bool Loading,
    string? Error,
    IReadOnlyList<ObsScene> Scenes,
    string? ProgramScene,
    string? PreviewScene,
    bool StudioMode,
    IReadOnlyList<ObsInputInfo> Inputs,
    ObsVideoSettings? Video,
    string? SelectedScene,
    bool FollowProgram,
    IReadOnlySet<string> MissingCameras,
    IReadOnlyList<ObsSourceIssue> SourceIssues,
    string OverlaySourceName,
    ObsCapabilities Capabilities)
{
    private static readonly IReadOnlySet<string> NoDrafts = new HashSet<string>(StringComparer.Ordinal);

    public static ObsStudioState Disconnected(string overlaySourceName) => new(false, false, null, [], null, null, false, [], null, null, true, new HashSet<string>(StringComparer.Ordinal), [], overlaySourceName, ObsCapabilities.None);

    /// <summary>
    /// Hidden helper sources the "Add a source" wizard made only to read OBS's device lists. They aren't hers yet, so the
    /// lists, the mixer and the camera check leave them out until they're added or cancelled.
    /// </summary>
    public IReadOnlySet<string> Drafts { get; init; } = NoDrafts;

    public bool IsDraft(string? name) => name is not null && Drafts.Contains(name);

    /// <summary>A scene's items as she should see them: front first, without the wizard's hidden helpers.</summary>
    public IReadOnlyList<ObsSceneItem> ItemsShown(ObsScene scene) =>
        Drafts.Count == 0 ? scene.Items : scene.Items.Where(i => !Drafts.Contains(i.SourceName)).ToArray();

    public ObsScene? FindScene(string? name) => name is null ? null : Scenes.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));

    public ObsScene? Selected => FindScene(SelectedScene) ?? FindScene(ProgramScene) ?? (ProgramScene is null && Scenes.Count > 0 ? Scenes[0] : null);

    public ObsInputInfo? FindInput(string? name) => name is null ? null : Inputs.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.Ordinal));

    public bool OverlayExists => FindInput(OverlaySourceName) is not null;

    /// <summary>Scenes without the Stream Studio overlay (only meaningful when it exists somewhere or can be created).</summary>
    public IReadOnlyList<string> ScenesMissingOverlay => Scenes.Where(s => !s.Contains(OverlaySourceName)).Select(s => s.Name).ToArray();

    /// <summary>How many scenes use a source (an input is deleted by OBS when its last scene item goes).</summary>
    public int UsageCount(string sourceName) => Scenes.Sum(s => s.Items.Count(i => string.Equals(i.SourceName, sourceName, StringComparison.Ordinal)));
}

/// <summary>What the "Add a source" wizard can add.</summary>
public enum ObsNewSourceType
{
    Camera,
    Screen,
    Window,
    Game,
    Picture,
    Video,
    Text,
    WebPage,
    Overlay,
    Microphone,
    DesktopAudio,
    AppAudio,
}

/// <summary>Where a new or existing source goes on the picture.</summary>
public enum ObsLayoutPreset
{
    Fill,
    Fit,
    Center,
    CameraSmallBottomRight,
    CameraSmallBottomLeft,
    CameraSmallTopRight,
    CameraSmallTopLeft,
    CameraMediumBottomRight,
    CameraMediumBottomLeft,
    LeftHalf,
    RightHalf,
    TikTokSafeZone,

    /// <summary>Stretched over the whole picture, whatever its shape (OBS "Stretch to screen").</summary>
    Stretch,

    /// <summary>All of it in the top half (for TikTok's tall picture: a camera over the game).</summary>
    TopHalf,

    /// <summary>All of it in the bottom half.</summary>
    BottomHalf,
}

/// <summary>Text source look (text_gdiplus_v2). Colours are #RRGGBB.</summary>
public sealed record ObsTextStyle(string Text, string FontFace, int FontSize, string Color, bool Outline, int OutlineSize, string OutlineColor);

/// <summary>Everything the wizard collected. Only the fields for <see cref="Type"/> are used.</summary>
public sealed record ObsNewSource(
    ObsNewSourceType Type,
    string Name,
    string? DeviceValue = null,
    string? FilePath = null,
    string? Url = null,
    int Width = 0,
    int Height = 0,
    ObsTextStyle? Text = null,
    bool Loop = true,
    ObsLayoutPreset? Placement = null,
    bool AddToAllScenes = false,
    string? CameraResolution = null,
    ObsDShowSettings? DShow = null);

/// <summary>An item put back by undo: how to recreate the input (when OBS deleted it) and the scene item.</summary>
public sealed record ObsItemRecipe(
    string SceneName,
    string SourceName,
    int Index,
    bool Enabled,
    bool Locked,
    ObsTransform Transform,
    ObsInputRecipe? Input,
    string? BlendMode = null,
    string? ScaleFilter = null,
    JsonElement? TikTok = null)
{
    /// <summary>
    /// The input as it was before the item went, always kept, even when it seemed to survive: OBS can hold a removed source for a
    /// moment and delete it right after. At put-back it is reused if still there, and made again from this if not.
    /// </summary>
    public ObsInputRecipe? Backup { get; init; }

    /// <summary>The item's id in the scene it was captured from; 0 when it isn't known.</summary>
    public int ItemId { get; init; }
}

/// <summary>An input's kind, settings, filters and audio, captured before OBS deletes it.</summary>
public sealed record ObsInputRecipe(
    string Name,
    string Kind,
    JsonElement Settings,
    IReadOnlyList<ObsFilterRecipe> Filters,
    double? VolumeMul,
    bool? Muted,
    string? MonitorType);

public sealed record ObsFilterRecipe(string Name, string Kind, bool Enabled, JsonElement Settings);

/// <summary>How far a scene restore got: the name it used and the new id of each item (0 = not put back yet). A retry carries on from here.</summary>
public sealed class ObsSceneRestore(int itemCount)
{
    public string? Name { get; set; }
    public int[] ItemIds { get; } = new int[itemCount];

    /// <summary>The item each recipe item has made so far, finished or not.</summary>
    public ObsItemRestore[] Parts { get; } = Enumerable.Range(0, itemCount).Select(_ => new ObsItemRestore()).ToArray();
}

/// <summary>How far putting one item back got: the id it was given (0 = none yet) and whether its input was fully set up. A retry finishes it rather than making another.</summary>
public sealed class ObsItemRestore
{
    public int Id { get; set; }
    public bool InputReady { get; set; }
}

/// <summary>A deleted scene: its name, position in the list and items (bottom first).</summary>
public sealed record ObsSceneRecipe(string Name, IReadOnlyList<ObsItemRecipe> Items, IReadOnlyList<string> Skipped);
