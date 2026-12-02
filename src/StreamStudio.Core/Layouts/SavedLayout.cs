using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Layouts;

/// <summary>Everything in layouts.json.</summary>
public sealed record LayoutLibraryState
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public IReadOnlyList<SavedLayout> Layouts { get; init; } = [];
}

/// <summary>
/// One of "My layouts": where a set of things sat in a scene, saved by name so it can be put back in any scene.
/// Sizes are in the canvas pixels of <see cref="CanvasWidth"/> x <see cref="CanvasHeight"/> and scale with the canvas.
/// </summary>
public sealed record SavedLayout : INamedItem
{
    public string Id { get; init; } = StudioIds.New();
    public string Name { get; init; } = "";
    public double CanvasWidth { get; init; } = 1920;
    public double CanvasHeight { get; init; } = 1080;
    public DateTimeOffset SavedAt { get; init; }

    /// <summary>Top of the stack first, like the scene's own list.</summary>
    public IReadOnlyList<SavedLayoutItem> Items { get; init; } = [];
}

/// <summary>One thing in a saved layout: its box on the canvas and how its picture sits in it.</summary>
public sealed record SavedLayoutItem
{
    /// <summary>Matched first, so a layout saved in one scene puts the same camera or game back where it was.</summary>
    public string SourceName { get; init; } = "";

    /// <summary>Matched second (any camera for a camera, and so on) when no item has the same name.</summary>
    public ObsSourceKind Kind { get; init; } = ObsSourceKind.Other;

    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }

    /// <summary>Degrees clockwise, around the box's centre.</summary>
    public double Rotation { get; init; }

    public bool FlipHorizontally { get; init; }
    public bool FlipVertically { get; init; }
    public ObsFitMode Fit { get; init; } = ObsFitMode.Free;

    /// <summary>Where a fitted picture sits in its box (OBS alignment flags); centre unless she changed it.</summary>
    public int BoxAlignment { get; init; } = ObsAlignment.Center;

    /// <summary>Crop as fractions (0 to 1) of the picture, so it works for a camera of any resolution.</summary>
    public double CropLeft { get; init; }
    public double CropTop { get; init; }
    public double CropRight { get; init; }
    public double CropBottom { get; init; }

    public ObsBox ToBox() => new(X, Y, Width, Height, Rotation);
}
