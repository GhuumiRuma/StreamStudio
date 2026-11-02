using Microsoft.Extensions.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Layouts;

/// <summary>"My layouts", saved in layouts.json (kept on uninstall). Thread-safe; every change is written straight away.</summary>
public interface ILayoutLibrary
{
    /// <summary>In the order they were first saved.</summary>
    IReadOnlyList<SavedLayout> Layouts { get; }

    /// <summary>Plain-language problem found while loading (e.g. the file was damaged), or null.</summary>
    string? LoadWarning { get; }

    /// <summary>True when no more new names can be saved (replacing one with the same name still works).</summary>
    bool IsFull { get; }

    event EventHandler? Changed;

    bool NameExists(string? name);

    /// <summary>
    /// Adds the layout, or replaces the one with the same name (ignoring case) in its place. Returns what was saved, or
    /// null when the layout has nothing in it or the library is full.
    /// </summary>
    SavedLayout? Save(SavedLayout layout);

    /// <summary>False when there's no such layout or another layout already has that name.</summary>
    bool Rename(string id, string? name);

    /// <summary>Removes a layout and says where it was, so "Undo" can put it back with <see cref="Restore"/>.</summary>
    (SavedLayout Layout, int Index)? Remove(string id);

    /// <summary>Puts a removed layout back. If its name was used again meanwhile, it gets a number on the end.</summary>
    void Restore(SavedLayout layout, int index);
}

internal sealed class LayoutLibrary : ILayoutLibrary
{
    public const int MaxLayouts = 100;
    private readonly object _gate = new();
    private readonly AppPaths _paths;
    private readonly ILogger<LayoutLibrary> _logger;
    private volatile LayoutLibraryState _state;

    public LayoutLibrary(AppPaths paths, ILogger<LayoutLibrary> logger)
    {
        _paths = paths;
        _logger = logger;
        var result = JsonFile.Load(paths.LayoutsFile, () => new LayoutLibraryState(), LayoutLibraryState.CurrentSchemaVersion, "saved layouts", logger);
        _state = Normalize(result.Value);
        LoadWarning = result.Warning;
    }

    public IReadOnlyList<SavedLayout> Layouts => _state.Layouts;

    public string? LoadWarning { get; }

    public bool IsFull => _state.Layouts.Count >= MaxLayouts;

    public event EventHandler? Changed;

    public bool NameExists(string? name) => IndexOfName(_state.Layouts, SavedLayoutMath.CleanName(name)) >= 0;

    public SavedLayout? Save(SavedLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (NormalizeLayout(layout) is not { } clean) return null;
        Mutate<SavedLayout?>(list =>
        {
            var existing = IndexOfName(list, clean.Name);
            if (existing >= 0)
            {
                clean = clean with { Id = list[existing].Id };
                list[existing] = clean;
                return clean;
            }

            if (list.Count >= MaxLayouts) return null;
            if (list.Any(l => l.Id == clean.Id)) clean = clean with { Id = StudioIds.New() };
            list.Add(clean);
            return clean;
        }, out var saved);
        return saved;
    }

    public bool Rename(string id, string? name)
    {
        var clean = SavedLayoutMath.CleanName(name);
        Mutate(list =>
        {
            var index = list.FindIndex(l => l.Id == id);
            if (index < 0) return false;
            var other = IndexOfName(list, clean);
            if (other >= 0 && other != index) return false;
            list[index] = list[index] with { Name = clean };
            return true;
        }, out var renamed);
        return renamed;
    }

    public (SavedLayout Layout, int Index)? Remove(string id)
    {
        Mutate(list =>
        {
            var index = list.FindIndex(l => l.Id == id);
            if (index < 0) return ((SavedLayout, int)?)null;
            var removed = list[index];
            list.RemoveAt(index);
            return (removed, index);
        }, out var result);
        return result;
    }

    public void Restore(SavedLayout layout, int index)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (NormalizeLayout(layout) is not { } clean) return;
        Mutate(list =>
        {
            if (list.Any(l => l.Id == clean.Id)) return false;
            list.Insert(Math.Clamp(index, 0, list.Count), clean with { Name = UniqueName(list, clean.Name) });
            return true;
        }, out _);
    }

    internal static LayoutLibraryState Normalize(LayoutLibraryState? state)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var layouts = new List<SavedLayout>();
        foreach (var layout in state?.Layouts ?? [])
        {
            if (layout is null || NormalizeLayout(layout) is not { } clean) continue;
            if (!ids.Add(clean.Id))
            {
                clean = clean with { Id = StudioIds.New() };
                ids.Add(clean.Id);
            }

            layouts.Add(clean with { Name = UniqueName(layouts, clean.Name) });
        }

        return new LayoutLibraryState { SchemaVersion = LayoutLibraryState.CurrentSchemaVersion, Layouts = layouts };
    }

    private static SavedLayout? NormalizeLayout(SavedLayout layout)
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

    private static int IndexOfName(IReadOnlyList<SavedLayout> list, string name)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        }

        return -1;
    }

    private static string UniqueName(IReadOnlyList<SavedLayout> list, string name)
    {
        if (IndexOfName(list, name) < 0) return name;
        for (var n = 2; ; n++)
        {
            var suffix = $" ({n})";
            var candidate = SavedLayoutMath.CleanName(name[..Math.Min(name.Length, SavedLayoutMath.MaxNameLength - suffix.Length)]) + suffix;
            if (IndexOfName(list, candidate) < 0) return candidate;
        }
    }

    private static double Finite(double value, double fallback) => double.IsFinite(value) ? value : fallback;

    private void Mutate<T>(Func<List<SavedLayout>, T> change, out T result)
    {
        lock (_gate)
        {
            var list = _state.Layouts.ToList();
            result = change(list);
            if (list.SequenceEqual(_state.Layouts)) return;
            var next = _state with { Layouts = list };
            _state = next;
            try
            {
                JsonFile.Save(_paths.LayoutsFile, next);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Could not save layouts.json. The layouts stay in memory and are saved with the next change.");
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
