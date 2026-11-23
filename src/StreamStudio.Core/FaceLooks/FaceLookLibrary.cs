using Microsoft.Extensions.Logging;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.FaceLooks;

/// <summary>"My looks", saved in face-looks.json (kept on uninstall). Thread-safe; every change is written straight away.</summary>
public interface IFaceLookLibrary
{
    /// <summary>In the order they were first saved.</summary>
    IReadOnlyList<SavedFaceLook> Looks { get; }

    /// <summary>Plain-language problem found while loading (e.g. the file was damaged), or null.</summary>
    string? LoadWarning { get; }

    /// <summary>True when no more new names can be saved (replacing one with the same name still works).</summary>
    bool IsFull { get; }

    event EventHandler? Changed;

    bool NameExists(string? name);

    /// <summary>
    /// Saves the look under its own name, or replaces the saved look with the same name (ignoring case) in its place.
    /// A look without a name is saved as "My look". Returns what was saved, or null when the library is full.
    /// </summary>
    SavedFaceLook? Save(FaceLook look);

    /// <summary>Adds the look as a new one even when its name is used: it then gets a number on the end. Null when the library is full.</summary>
    SavedFaceLook? Add(FaceLook look);

    /// <summary>False when there's no such look or another look already has that name.</summary>
    bool Rename(string id, string? name);

    /// <summary>Removes a look and says where it was, so "Undo" can put it back with <see cref="Restore"/>.</summary>
    (SavedFaceLook Look, int Index)? Remove(string id);

    /// <summary>Puts a removed look back. If its name was used again meanwhile, it gets a number on the end.</summary>
    void Restore(SavedFaceLook look, int index);
}

internal sealed class FaceLookLibrary : IFaceLookLibrary
{
    public const int MaxLooks = 100;
    public const string DefaultName = "My look";
    private readonly object _gate = new();
    private readonly AppPaths _paths;
    private readonly ILogger<FaceLookLibrary> _logger;
    private readonly TimeProvider _time;
    private volatile FaceLookLibraryState _state;

    public FaceLookLibrary(AppPaths paths, ILogger<FaceLookLibrary> logger, TimeProvider? time = null)
    {
        _paths = paths;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        var result = JsonFile.Load(paths.FaceLooksFile, () => new FaceLookLibraryState(), FaceLookLibraryState.CurrentSchemaVersion, "saved looks", logger);
        _state = Normalize(result.Value, out var dropped);
        LoadWarning = result.Warning ?? (dropped > 0 ? "Some of your saved looks couldn't be read, so they were left out." : null);
    }

    public IReadOnlyList<SavedFaceLook> Looks => _state.Looks;

    public string? LoadWarning { get; }

    public bool IsFull => _state.Looks.Count >= MaxLooks;

    public event EventHandler? Changed;

    public bool NameExists(string? name) => IndexOfName(_state.Looks, CleanName(name)) >= 0;

    public SavedFaceLook? Save(FaceLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        var entry = Make(look);
        Mutate<SavedFaceLook?>(list =>
        {
            var existing = IndexOfName(list, entry.Name);
            if (existing >= 0)
            {
                entry = entry with { Id = list[existing].Id };
                list[existing] = entry;
                return entry;
            }

            if (list.Count >= MaxLooks) return null;
            list.Add(entry);
            return entry;
        }, out var saved);
        return saved;
    }

    public SavedFaceLook? Add(FaceLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        var entry = Make(look);
        Mutate<SavedFaceLook?>(list =>
        {
            if (list.Count >= MaxLooks) return null;
            entry = Named(entry, UniqueName(list, entry.Name));
            list.Add(entry);
            return entry;
        }, out var added);
        return added;
    }

    public bool Rename(string id, string? name)
    {
        var clean = CleanName(name);
        Mutate(list =>
        {
            var index = list.FindIndex(l => l.Id == id);
            if (index < 0) return false;
            var other = IndexOfName(list, clean);
            if (other >= 0 && other != index) return false;
            list[index] = Named(list[index], clean);
            return true;
        }, out var renamed);
        return renamed;
    }

    public (SavedFaceLook Look, int Index)? Remove(string id)
    {
        Mutate(list =>
        {
            var index = list.FindIndex(l => l.Id == id);
            if (index < 0) return ((SavedFaceLook, int)?)null;
            var removed = list[index];
            list.RemoveAt(index);
            return (removed, index);
        }, out var result);
        return result;
    }

    public void Restore(SavedFaceLook look, int index)
    {
        ArgumentNullException.ThrowIfNull(look);
        if (NormalizeLook(look) is not { } clean) return;
        Mutate(list =>
        {
            if (list.Any(l => l.Id == clean.Id)) return false;
            list.Insert(Math.Clamp(index, 0, list.Count), Named(clean, UniqueName(list, clean.Name)));
            return true;
        }, out _);
    }

    internal static FaceLookLibraryState Normalize(FaceLookLibraryState? state, out int dropped)
    {
        dropped = 0;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var looks = new List<SavedFaceLook>();
        foreach (var saved in state?.Looks ?? [])
        {
            if (NormalizeLook(saved) is not { } clean)
            {
                dropped++;
                continue;
            }

            if (!ids.Add(clean.Id))
            {
                clean = clean with { Id = StudioIds.New() };
                ids.Add(clean.Id);
            }

            looks.Add(Named(clean, UniqueName(looks, clean.Name)));
        }

        return new FaceLookLibraryState { SchemaVersion = FaceLookLibraryState.CurrentSchemaVersion, Looks = looks };
    }

    /// <summary>The look as it is kept: readable, with a name and the same name inside it. Null when it isn't a look.</summary>
    private static SavedFaceLook? NormalizeLook(SavedFaceLook? saved)
    {
        if (saved is null || !FaceLook.TryParse(saved.LookJson, out var look)) return null;
        var name = CleanName(string.IsNullOrWhiteSpace(saved.Name) ? look.Name : saved.Name);
        look.Name = name;
        return saved with
        {
            Id = string.IsNullOrWhiteSpace(saved.Id) ? StudioIds.New() : saved.Id,
            Name = name,
            LookJson = look.ToJson(),
        };
    }

    private SavedFaceLook Make(FaceLook look)
    {
        var copy = look.Clone();
        copy.Name = CleanName(look.Name);
        return new SavedFaceLook { Id = StudioIds.New(), Name = copy.Name, SavedAt = _time.GetUtcNow(), LookJson = copy.ToJson() };
    }

    /// <summary>The entry under another name, which is also kept inside the look.</summary>
    private static SavedFaceLook Named(SavedFaceLook entry, string name)
    {
        if (string.Equals(entry.Name, name, StringComparison.Ordinal)) return entry;
        var look = entry.ToLook();
        look.Name = name;
        return entry with { Name = name, LookJson = look.ToJson() };
    }

    /// <summary>A name as it is kept: single spaces, so two names that look the same on screen are the same name.</summary>
    private static string CleanName(string? name)
    {
        var clean = FaceLook.CleanName(name);
        return clean.Length == 0 ? DefaultName : string.Join(' ', clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static int IndexOfName(IReadOnlyList<SavedFaceLook> list, string name)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
        }

        return -1;
    }

    private static string UniqueName(IReadOnlyList<SavedFaceLook> list, string name)
    {
        if (IndexOfName(list, name) < 0) return name;
        for (var n = 2; ; n++)
        {
            var suffix = $" ({n})";
            var keep = Math.Min(name.Length, FaceLook.MaxNameLength - suffix.Length);
            if (keep > 0 && char.IsHighSurrogate(name[keep - 1])) keep--;
            var candidate = name[..keep].TrimEnd() + suffix;
            if (IndexOfName(list, candidate) < 0) return candidate;
        }
    }

    private void Mutate<T>(Func<List<SavedFaceLook>, T> change, out T result)
    {
        lock (_gate)
        {
            var list = _state.Looks.ToList();
            result = change(list);
            if (list.SequenceEqual(_state.Looks)) return;
            var next = _state with { Looks = list };
            _state = next;
            try
            {
                JsonFile.Save(_paths.FaceLooksFile, next);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Could not save face-looks.json. The looks stay in memory and are saved with the next change.");
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
