using System.Globalization;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Audio;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Recording;

/// <summary>Keeps My recordings' list: what is in memory, what is saved beside the sounds, and what is found again when the list is damaged. All of it is guarded by <see cref="Gate"/>.</summary>
internal sealed class RecordingIndexStore(AppPaths paths, TimeProvider time, ILogger<RecordingLibrary> logger)
{
    internal const int HeaderBytes = 4096;
    private const string RecoveredName = "Recovered sound";
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private readonly AppPaths _paths = paths;
    private readonly TimeProvider _time = time;
    private readonly ILogger<RecordingLibrary> _logger = logger;
    private DateTimeOffset _retryAt = DateTimeOffset.MinValue;
    private bool _failureLogged;

    internal readonly object Gate = new();
    internal readonly List<LibraryEntry> Entries = [];
    internal volatile IReadOnlyList<SavedRecording> Snapshot = [];
    internal volatile bool Loaded;

    internal string TrashDir => Path.Combine(_paths.RecordingLibraryDir, "trash");

    internal LibraryEntry? Find(string? id)
    {
        if (!RecordingFiles.IsValidId(id))
        {
            return null;
        }

        foreach (var entry in Entries)
        {
            if (string.Equals(entry.Id, id, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>A sound that has gone from the folder is dropped from the list too, so it isn't offered any more.</summary>
    internal void ForgetLocked(LibraryEntry entry)
    {
        Entries.Remove(entry);
        TrySaveIndexLocked(out _);
        PublishLocked();
    }

    internal void PublishLocked() => Snapshot = Entries.ConvertAll(e => e.ToSaved()).AsReadOnly();

    internal bool TrySaveIndexLocked(out RecordingProblem problem)
    {
        problem = RecordingProblem.CouldNotAccess;
        try
        {
            var recordings = new List<RecordingIndexEntry?>(Entries.Count);
            foreach (var entry in Entries)
            {
                recordings.Add(new RecordingIndexEntry
                {
                    Id = entry.Id,
                    Name = entry.Name,
                    SavedAt = entry.SavedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    Format = entry.Format,
                    Source = entry.Source == RecordingSource.Soundboard ? "soundboard" : "recorded",
                    Hash = entry.Hash,
                    DurationMs = entry.DurationMs,
                });
            }

            JsonFile.Save(_paths.RecordingLibraryIndexFile, new RecordingIndexFile { Recordings = recordings });
            return true;
        }
        catch (Exception ex)
        {
            problem = RecordingFiles.ProblemFor(ex);
            _logger.LogWarning("The recordings list couldn't be saved ({Problem}).", RecordingFiles.Describe(ex));
            return false;
        }
    }

    /// <summary>
    /// Reads the list the first time it's needed. When that can't be done, nothing is opened and nothing is written (so a
    /// list that's merely locked is never replaced by an empty one), and it tries again after a few seconds.
    /// </summary>
    internal bool EnsureLoadedLocked(ref bool raise)
    {
        if (Loaded)
        {
            return true;
        }

        if (_time.GetUtcNow() < _retryAt)
        {
            return false;
        }

        try
        {
            LoadLocked();
        }
        catch (Exception ex)
        {
            Entries.Clear();
            _retryAt = _time.GetUtcNow() + RetryAfter;
            if (!_failureLogged)
            {
                _failureLogged = true;
                _logger.LogWarning("My recordings couldn't be opened ({Problem}). Stream Studio will try again.", RecordingFiles.Describe(ex));
            }

            return false;
        }

        Loaded = true;
        _failureLogged = false;
        PublishLocked();
        raise = true;
        return true;
    }

    private void LoadLocked()
    {
        var directory = _paths.RecordingLibraryDir;
        var indexPath = _paths.RecordingLibraryIndexFile;
        Directory.CreateDirectory(directory);
        if (File.Exists(indexPath))
        {
            _ = File.ReadAllBytes(indexPath);
        }

        var loaded = LoadIndex(indexPath);
        var changed = false;
        if (loaded.Warning is not null)
        {
            changed = true;
            _logger.LogWarning("The recordings list was damaged, or came from a newer version of Stream Studio. What could be read is kept, and the sounds in the folder are found again.");
            KeepCopyOfIndex(indexPath);
        }

        var entries = new List<LibraryEntry>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var keptFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in loaded.Value.Recordings ?? [])
        {
            var entry = ReadEntry(raw, directory, seenIds, keptFiles);
            if (entry is null)
            {
                changed = true;
                continue;
            }

            entries.Add(entry);
        }

        // What was deleted last time is gone for good now: undo history doesn't survive a restart.
        try
        {
            if (Directory.Exists(TrashDir))
            {
                Directory.Delete(TrashDir, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The recordings trash couldn't be emptied ({Problem}).", RecordingFiles.Describe(ex));
        }

        var adopted = 0;
        foreach (var file in Directory.GetFiles(directory))
        {
            var fileName = Path.GetFileName(file);
            var id = Path.GetFileNameWithoutExtension(fileName);
            if (!RecordingFiles.IsValidId(id))
            {
                continue;
            }

            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            if (extension == ".tmp")
            {
                AtomicFile.TryDelete(file);
                continue;
            }

            var format = extension.Length > 1 ? extension[1..] : string.Empty;
            if (!RecordingFiles.IsKnownFormat(format) || keptFiles.Contains(fileName) || seenIds.Contains(id))
            {
                continue;
            }

            var entry = Adopt(file, id, format);
            if (entry is null)
            {
                continue;
            }

            seenIds.Add(id);
            keptFiles.Add(fileName);
            entries.Add(entry);
            adopted++;
            changed = true;
        }

        Entries.Clear();
        Entries.AddRange(entries.OrderByDescending(e => e.SavedAt));
        _logger.LogInformation("My recordings opened with {Count} sounds ({Found} found again).", Entries.Count, adopted);
        if (changed)
        {
            TrySaveIndexLocked(out _);
        }
    }

    /// <summary>
    /// Reads the list. A list that is damaged in the usual ways is dealt with by <see cref="JsonFile"/>: it is put aside
    /// and the last good copy used. One whose top level isn't a JSON object at all (a bare number, say) makes it throw,
    /// so that case is dealt with here the same way, and the sounds are found again from the files.
    /// </summary>
    private JsonLoadResult<RecordingIndexFile> LoadIndex(string indexPath)
    {
        try
        {
            return JsonFile.Load(indexPath, () => new RecordingIndexFile(), RecordingFiles.IndexVersion, "recordings list", _logger);
        }
        catch (InvalidOperationException)
        {
            try
            {
                var stamp = _time.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Move(indexPath, indexPath + ".corrupt-" + stamp, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return new JsonLoadResult<RecordingIndexFile>(new RecordingIndexFile(), "The recordings list was damaged.");
        }
    }

    private LibraryEntry? ReadEntry(RecordingIndexEntry? raw, string directory, HashSet<string> seenIds, HashSet<string> keptFiles)
    {
        if (raw is null || !RecordingFiles.IsValidId(raw.Id) || seenIds.Contains(raw.Id!))
        {
            return null;
        }

        var format = RecordingFiles.NormalizeFormat(raw.Format);
        var path = RecordingFiles.MasterPath(directory, raw.Id, format);
        if (format is null || path is null || !RecordingFiles.TryStat(path, out var bytes) || bytes <= 0)
        {
            return null;
        }

        seenIds.Add(raw.Id!);
        keptFiles.Add(raw.Id + "." + format);
        return new LibraryEntry
        {
            Id = raw.Id!,
            Format = format,
            Name = RecordingNames.Sanitize(raw.Name),
            SavedAt = ParseTime(raw.SavedAt) ?? FileTime(path),
            Bytes = bytes,
            DurationMs = RecordingFiles.SaneDuration(raw.DurationMs),
            Source = string.Equals(raw.Source, "soundboard", StringComparison.OrdinalIgnoreCase)
                ? RecordingSource.Soundboard
                : RecordingSource.Recorded,
            Hash = RecordingFiles.IsValidHash(raw.Hash) ? raw.Hash : null,
        };
    }

    /// <summary>A sound file in the folder that the list doesn't know about, taken on if it really is a sound.</summary>
    private LibraryEntry? Adopt(string path, string id, string format)
    {
        try
        {
            if (!RecordingFiles.TryStat(path, out var bytes) || bytes <= 0)
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var header = new byte[HeaderBytes];
            var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            var sniff = MediaSniffer.Sniff(header.AsSpan(0, read));
            if (sniff is null || sniff.Kind != MediaKind.Audio || sniff.Extension != "." + format)
            {
                return null;
            }

            int? duration = format == "wav" && WavFile.TryGetDuration(header.AsSpan(0, read), bytes, out var milliseconds)
                ? RecordingFiles.SaneDuration(milliseconds)
                : null;
            return new LibraryEntry
            {
                Id = id,
                Format = format,
                Name = RecoveredName,
                SavedAt = FileTime(path),
                Bytes = bytes,
                DurationMs = duration,
                Source = format == "wav" ? RecordingSource.Recorded : RecordingSource.Soundboard,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void KeepCopyOfIndex(string indexPath)
    {
        try
        {
            if (File.Exists(indexPath))
            {
                var stamp = _time.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Copy(indexPath, indexPath + ".keep-" + stamp, overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static DateTimeOffset? ParseTime(string? text)
    {
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            return parsed.ToUniversalTime();
        }

        return null;
    }

    private DateTimeOffset FileTime(string path)
    {
        try
        {
            return new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            return _time.GetUtcNow();
        }
    }
}
