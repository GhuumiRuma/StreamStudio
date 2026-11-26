using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.Core.FaceLooks;

/// <summary>"My looks", saved in face-looks.json (kept on uninstall). Thread-safe; every change is written straight away.</summary>
public interface IFaceLookLibrary : INotifyChanged
{
    /// <summary>In the order they were first saved.</summary>
    IReadOnlyList<SavedFaceLook> Looks { get; }

    /// <summary>Plain-language problem found while loading (e.g. the file was damaged), or null.</summary>
    string? LoadWarning { get; }

    /// <summary>True when no more new names can be saved (replacing one with the same name still works).</summary>
    bool IsFull { get; }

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

internal sealed class FaceLookLibrary : NamedItemLibrary<SavedFaceLook>, IFaceLookLibrary
{
    public const int MaxLooks = 100;
    public const string DefaultName = "My look";
    private readonly TimeProvider _time;

    public FaceLookLibrary(AppPaths paths, ILogger<FaceLookLibrary> logger, TimeProvider? time = null)
        : base(paths.FaceLooksFile, "looks", MaxLooks, FaceLook.MaxNameLength, logger)
    {
        _time = time ?? TimeProvider.System;
        var result = JsonFile.Load(paths.FaceLooksFile, () => new FaceLookLibraryState(), FaceLookLibraryState.CurrentSchemaVersion, "saved looks", logger);
        var dropped = Load(result.Value.Looks);
        LoadWarning = result.Warning ?? (dropped > 0 ? "Some of your saved looks couldn't be read, so they were left out." : null);
    }

    public IReadOnlyList<SavedFaceLook> Looks => Items;

    public SavedFaceLook? Save(FaceLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        return SaveItem(Make(look));
    }

    public SavedFaceLook? Add(FaceLook look)
    {
        ArgumentNullException.ThrowIfNull(look);
        return AddItem(Make(look));
    }

    public (SavedFaceLook Look, int Index)? Remove(string id) => RemoveItem(id);

    /// <summary>The look as it is kept: readable, with a name and the same name inside it. Null when it isn't a look.</summary>
    protected override SavedFaceLook? Normalize(SavedFaceLook saved)
    {
        if (!FaceLook.TryParse(saved.LookJson, out var look)) return null;
        var name = CleanName(string.IsNullOrWhiteSpace(saved.Name) ? look.Name : saved.Name);
        look.Name = name;
        return saved with
        {
            Id = string.IsNullOrWhiteSpace(saved.Id) ? StudioIds.New() : saved.Id,
            Name = name,
            LookJson = look.ToJson(),
        };
    }

    protected override SavedFaceLook WithId(SavedFaceLook entry, string id) => entry with { Id = id };

    /// <summary>The entry under another name, which is also kept inside the look.</summary>
    protected override SavedFaceLook WithName(SavedFaceLook entry, string name)
    {
        if (string.Equals(entry.Name, name, StringComparison.Ordinal)) return entry;
        var look = entry.ToLook();
        look.Name = name;
        return entry with { Name = name, LookJson = look.ToJson() };
    }

    /// <summary>A name as it is kept: single spaces, so two names that look the same on screen are the same name.</summary>
    protected override string CleanName(string? name)
    {
        var clean = FaceLook.CleanName(name);
        return clean.Length == 0 ? DefaultName : string.Join(' ', clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Never cuts a character made of two halves in two.</summary>
    protected override string Shorten(string name, int maxLength)
    {
        var keep = Math.Min(name.Length, maxLength);
        if (keep > 0 && char.IsHighSurrogate(name[keep - 1])) keep--;
        return name[..keep].TrimEnd();
    }

    protected override void Write(string path, IReadOnlyList<SavedFaceLook> looks) => JsonFile.Save(path, new FaceLookLibraryState { Looks = looks });

    private SavedFaceLook Make(FaceLook look)
    {
        var copy = look.Clone();
        copy.Name = CleanName(look.Name);
        return new SavedFaceLook { Id = StudioIds.New(), Name = copy.Name, SavedAt = _time.GetUtcNow(), LookJson = copy.ToJson() };
    }
}
