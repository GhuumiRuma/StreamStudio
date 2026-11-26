using Microsoft.Extensions.Logging;
using StreamStudio.Core.Audio;
using StreamStudio.Core.Common;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Recording;

/// <summary>Brings sound files from the soundboard into My recordings.</summary>
internal sealed class RecordingImporter(AppPaths paths, TimeProvider time, ILogger<RecordingLibrary> logger, RecordingIndexStore index, Func<int> maxRecordings, Action raiseChanged)
{
    private readonly AppPaths _paths = paths;
    private readonly TimeProvider _time = time;
    private readonly ILogger<RecordingLibrary> _logger = logger;
    private readonly RecordingIndexStore _index = index;
    private readonly Func<int> _maxRecordings = maxRecordings;
    private readonly Action _raiseChanged = raiseChanged;

    private enum ImportStep
    {
        Added,
        AlreadyThere,
        Skipped,
        DiskFull,
    }

    internal ImportOutcome Import(IReadOnlyList<ImportCandidate> candidates)
    {
        var raise = false;
        try
        {
            List<LibraryEntry> existing;
            lock (_index.Gate)
            {
                if (!_index.EnsureLoadedLocked(ref raise))
                {
                    return new ImportOutcome(candidates.Count, 0, 0, candidates.Count, RecordingProblem.CouldNotAccess);
                }

                existing = [.. _index.Entries];
            }

            Directory.CreateDirectory(_paths.RecordingLibraryDir);
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in existing)
            {
                var hash = entry.Hash ?? TryHash(entry);
                if (hash is not null)
                {
                    known.Add(hash);
                }
            }

            var created = new List<LibraryEntry>();
            var alreadyThere = 0;
            var skipped = 0;
            RecordingProblem? problem = null;
            for (var i = 0; i < candidates.Count; i++)
            {
                if (existing.Count + created.Count >= _maxRecordings())
                {
                    problem = RecordingProblem.LibraryFull;
                    skipped += candidates.Count - i;
                    break;
                }

                var step = ImportOne(candidates[i], known, out var entry);
                if (step == ImportStep.Added && entry is not null)
                {
                    created.Add(entry);
                }
                else if (step == ImportStep.AlreadyThere)
                {
                    alreadyThere++;
                }
                else if (step == ImportStep.DiskFull)
                {
                    problem = RecordingProblem.DiskFull;
                    skipped += candidates.Count - i;
                    break;
                }
                else
                {
                    skipped++;
                }
            }

            int count;
            lock (_index.Gate)
            {
                var room = Math.Max(0, _maxRecordings() - _index.Entries.Count);
                if (created.Count > room)
                {
                    for (var i = room; i < created.Count; i++)
                    {
                        AtomicFile.TryDelete(RecordingFiles.MasterPath(_paths.RecordingLibraryDir, created[i].Id, created[i].Format));
                    }

                    skipped += created.Count - room;
                    created.RemoveRange(room, created.Count - room);
                    problem ??= RecordingProblem.LibraryFull;
                }

                if (created.Count > 0)
                {
                    var now = _time.GetUtcNow();
                    var start = _index.Entries.FindIndex(e => e.SavedAt <= now);
                    if (start < 0)
                    {
                        start = _index.Entries.Count;
                    }

                    var at = start;
                    foreach (var entry in created)
                    {
                        entry.SavedAt = now;
                        _index.Entries.Insert(at++, entry);
                    }

                    if (!_index.TrySaveIndexLocked(out var saveProblem))
                    {
                        _index.Entries.RemoveRange(start, created.Count);
                        foreach (var entry in created)
                        {
                            AtomicFile.TryDelete(RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format));
                        }

                        skipped += created.Count;
                        created.Clear();
                        problem = saveProblem;
                    }
                    else
                    {
                        _index.PublishLocked();
                        raise = true;
                    }
                }

                count = _index.Entries.Count;
            }

            _logger.LogInformation(
                "Sounds were brought into My recordings: {Added} added, {AlreadyThere} already there, {Skipped} skipped ({Count} now).",
                created.Count,
                alreadyThere,
                skipped,
                count);
            return new ImportOutcome(candidates.Count, created.Count, alreadyThere, skipped, problem) { AddedRecordings = [.. created.Select(e => e.ToSaved())] };
        }
        finally
        {
            if (raise)
            {
                _raiseChanged();
            }
        }
    }

    /// <summary>
    /// Copies one sound file in, if it is a sound that isn't there yet. The file it came from is only read. Nothing is
    /// left behind when it isn't kept.
    /// </summary>
    private ImportStep ImportOne(ImportCandidate? candidate, HashSet<string> known, out LibraryEntry? created)
    {
        created = null;
        if (candidate is null || string.IsNullOrWhiteSpace(candidate.Path))
        {
            return ImportStep.Skipped;
        }

        var directory = _paths.RecordingLibraryDir;
        var id = RecordingFiles.NewId();
        var temp = RecordingFiles.TempPath(directory, id)!;
        try
        {
            using var source = new FileStream(candidate.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = source.Length;
            if (length <= 0 || length > IMediaLibrary.MaxAudioBytes)
            {
                return ImportStep.Skipped;
            }

            var header = new byte[RecordingIndexStore.HeaderBytes];
            var read = source.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            var sniff = MediaSniffer.Sniff(header.AsSpan(0, read));
            if (sniff is null || sniff.Kind != MediaKind.Audio)
            {
                return ImportStep.Skipped;
            }

            var format = sniff.Extension.TrimStart('.');
            var master = RecordingFiles.MasterPath(directory, id, format);
            if (master is null)
            {
                return ImportStep.Skipped;
            }

            int? duration = format == "wav" && WavFile.TryGetDuration(header.AsSpan(0, read), length, out var milliseconds)
                ? RecordingFiles.SaneDuration(milliseconds)
                : null;
            source.Position = 0;
            var (hash, bytes) = RecordingFiles.CopyAndHash(source, temp);
            if (known.Contains(hash))
            {
                return ImportStep.AlreadyThere;
            }

            File.Move(temp, master, overwrite: false);
            known.Add(hash);
            created = new LibraryEntry
            {
                Id = id,
                Format = format,
                Name = RecordingNames.Sanitize(candidate.Name),
                SavedAt = _time.GetUtcNow(),
                Bytes = bytes,
                DurationMs = duration,
                Source = RecordingSource.Soundboard,
                Hash = hash,
            };
            return ImportStep.Added;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return RecordingFiles.IsDiskFull(ex) ? ImportStep.DiskFull : ImportStep.Skipped;
        }
        finally
        {
            AtomicFile.TryDelete(temp);
        }
    }

    private string? TryHash(LibraryEntry entry)
    {
        try
        {
            var path = RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format);
            return path is null ? null : FileHash.Sha256(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
