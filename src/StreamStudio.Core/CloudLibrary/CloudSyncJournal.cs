using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.CloudLibrary;

[JsonConverter(typeof(JsonStringEnumConverter<CloudSyncState>))]
public enum CloudSyncState
{
    /// <summary>Started but not finished. The next send carries on from here.</summary>
    Sending,

    /// <summary>Safely in the cloud library.</summary>
    Sent,

    /// <summary>The library turned it down, so it stays on this PC only. It is tried again only if the file changes or it is retried by hand.</summary>
    KeptHere
}

public sealed record CloudSyncEntry
{
    public required string Path { get; init; }
    public required long Bytes { get; init; }
    public required long ModifiedTicks { get; init; }
    public required CloudSyncState State { get; init; }
    public string? AssetId { get; init; }

    /// <summary>Why it stays here, in plain words.</summary>
    public string? Reason { get; init; }
}

internal sealed record CloudSyncFile
{
    public int SchemaVersion { get; init; } = 1;
    public List<CloudSyncEntry> Files { get; init; } = [];

    /// <summary>Library files already brought back to this PC (or deliberately skipped), so they aren't fetched twice.</summary>
    public List<string> BroughtBack { get; init; } = [];
}

/// <summary>Remembers what has been sent, so a send can carry on after a restart and nothing is sent twice. It only ever
/// describes files; nothing here changes or removes a local file.</summary>
public sealed class CloudSyncJournal
{
    private const int SchemaVersion = 1;
    private readonly string _path;
    private readonly ILogger<CloudSyncJournal> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, CloudSyncEntry> _files;
    private readonly HashSet<string> _broughtBack;

    public CloudSyncJournal(AppPaths paths, ILogger<CloudSyncJournal> logger)
    {
        _path = paths.CloudLibraryFile;
        _logger = logger;
        var loaded = JsonFile.Load(_path, () => new CloudSyncFile(), SchemaVersion, "cloud library", logger).Value;
        _files = loaded.Files
            .Where(e => !string.IsNullOrWhiteSpace(e.Path))
            .GroupBy(e => Key(e.Path), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        _broughtBack = new HashSet<string>(loaded.BroughtBack.Where(CloudLibraryRules.IsAssetId), StringComparer.Ordinal);
    }

    public IReadOnlyList<CloudSyncEntry> Entries()
    {
        lock (_gate) return [.. _files.Values.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase)];
    }

    public CloudSyncEntry? Find(string path)
    {
        lock (_gate) return _files.GetValueOrDefault(Key(path));
    }

    /// <summary>True when the file is already dealt with: unchanged since it was sent, or since it was turned down.</summary>
    public bool IsSettled(string path, long bytes, long modifiedTicks)
    {
        var entry = Find(path);
        return entry is { State: CloudSyncState.Sent or CloudSyncState.KeptHere }
            && entry.Bytes == bytes && entry.ModifiedTicks == modifiedTicks;
    }

    public bool Has(string assetId)
    {
        lock (_gate) return _files.Values.Any(e => e.AssetId == assetId && e.State == CloudSyncState.Sent) || _broughtBack.Contains(assetId);
    }

    public void Set(CloudSyncEntry entry)
    {
        lock (_gate)
        {
            _files[Key(entry.Path)] = entry;
            Save();
        }
    }

    /// <summary>Forgets a file so it is looked at afresh next time.</summary>
    public void Forget(string path)
    {
        lock (_gate)
        {
            if (_files.Remove(Key(path))) Save();
        }
    }

    public void MarkBroughtBack(string assetId)
    {
        lock (_gate)
        {
            if (_broughtBack.Add(assetId)) Save();
        }
    }

    private static string Key(string path) => System.IO.Path.GetFullPath(path).ToUpperInvariant();

    private void Save()
    {
        try
        {
            JsonFile.Save(_path, new CloudSyncFile { SchemaVersion = SchemaVersion, Files = [.. _files.Values], BroughtBack = [.. _broughtBack] });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Losing the note only means a file may be looked at again; the library's own duplicate check stops a second copy.
            _logger.LogWarning(ex, "Could not save the cloud library notes.");
        }
    }
}
