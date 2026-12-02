using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Layouts;

/// <summary>"My layouts", saved in layouts.json (kept on uninstall). Thread-safe; every change is written straight away.</summary>
public interface ILayoutLibrary : INamedItemLibrary<SavedLayout>
{
    /// <summary>In the order they were first saved.</summary>
    IReadOnlyList<SavedLayout> Layouts { get; }

    /// <summary>
    /// Adds the layout, or replaces the one with the same name (ignoring case) in its place. Returns what was saved, or
    /// null when the layout has nothing in it or the library is full.
    /// </summary>
    SavedLayout? Save(SavedLayout layout);
}

internal sealed class LayoutLibrary : NamedItemLibrary<SavedLayout>, ILayoutLibrary
{
    public const int MaxLayouts = 100;

    public LayoutLibrary(AppPaths paths, ILogger<LayoutLibrary> logger)
        : base(paths.LayoutsFile, "layouts", MaxLayouts, SavedLayoutMath.MaxNameLength, logger)
    {
        var result = JsonFile.Load(paths.LayoutsFile, () => new LayoutLibraryState(), LayoutLibraryState.CurrentSchemaVersion, "saved layouts", logger);
        Load(result.Value.Layouts);
        LoadWarning = result.Warning;
    }

    public IReadOnlyList<SavedLayout> Layouts => Items;

    public SavedLayout? Save(SavedLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Normalize(layout) is { } clean ? SaveItem(clean) : null;
    }

    protected override string CleanName(string? name) => SavedLayoutMath.CleanName(name);

    protected override string Shorten(string name, int maxLength) => SavedLayoutMath.CleanName(name[..Math.Min(name.Length, maxLength)]);

    protected override SavedLayout WithId(SavedLayout layout, string id) => layout with { Id = id };

    protected override SavedLayout WithName(SavedLayout layout, string name) => layout with { Name = name };

    protected override void Write(string path, IReadOnlyList<SavedLayout> layouts) => JsonFile.Save(path, new LayoutLibraryState { Layouts = layouts });

    /// <summary>A layout with nothing in it isn't kept.</summary>
    protected override SavedLayout? Normalize(SavedLayout layout)
    {
        var items = (layout.Items ?? [])
            .Where(i => i is not null)
            .Take(SavedLayoutMath.MaxItems)
            .Select(NormalizeItem)
            .ToList();
        if (items.Count == 0) return null;
        return layout with
        {
            Id = string.IsNullOrWhiteSpace(layout.Id) ? StudioIds.New() : layout.Id,
            Name = SavedLayoutMath.CleanName(layout.Name),
            CanvasWidth = double.IsFinite(layout.CanvasWidth) && layout.CanvasWidth >= 1 ? layout.CanvasWidth : 1920,
            CanvasHeight = double.IsFinite(layout.CanvasHeight) && layout.CanvasHeight >= 1 ? layout.CanvasHeight : 1080,
            Items = items,
        };
    }

    private static SavedLayoutItem NormalizeItem(SavedLayoutItem item) => item with
    {
        SourceName = item.SourceName ?? "",
        Kind = Enum.IsDefined(item.Kind) ? item.Kind : ObsSourceKind.Other,
        X = Finite(item.X, 0),
        Y = Finite(item.Y, 0),
        Width = Math.Max(1, Finite(item.Width, 1)),
        Height = Math.Max(1, Finite(item.Height, 1)),
        Rotation = ObsLayoutMath.NormalizeRotation(Finite(item.Rotation, 0)),
        Fit = Enum.IsDefined(item.Fit) && item.Fit != ObsFitMode.Other ? item.Fit : ObsFitMode.Fit,
        BoxAlignment = SavedLayoutMath.CleanAlignment(item.BoxAlignment),
        CropLeft = Math.Clamp(Finite(item.CropLeft, 0), 0, 1),
        CropTop = Math.Clamp(Finite(item.CropTop, 0), 0, 1),
        CropRight = Math.Clamp(Finite(item.CropRight, 0), 0, 1),
        CropBottom = Math.Clamp(Finite(item.CropBottom, 0), 0, 1),
    };

    private static double Finite(double value, double fallback) => double.IsFinite(value) ? value : fallback;
}
