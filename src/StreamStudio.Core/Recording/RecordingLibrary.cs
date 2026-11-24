using System.Globalization;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Recording;

/// <summary>
/// My recordings (0.14.0): every sound she records and keeps, in one folder (%APPDATA%\StreamStudio\recordings) with a
/// small list beside them. One of these serves the whole app, so a sound recorded on one page can be used on any other.
/// </summary>
/// <remarks>
/// Each sound is kept as "&lt;id&gt;.wav" (or .mp3 / .ogg for ones brought in from the soundboard), named by an id Stream
/// Studio made, never by what she calls it, so renaming only changes the list. The list is read back with suspicion:
/// nothing in it can point outside the folder, and a damaged list is kept aside while the sounds are found again from
/// the files themselves. Nothing here throws, nothing is ever deleted except a sound she deletes, and nothing logged
/// names a sound.
/// </remarks>
public sealed class RecordingLibrary : IRecordingLibrary
{
    private const int HeaderBytes = 4096;
    private const string RecoveredName = "Recovered sound";
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private readonly AppPaths _paths;
    private readonly TimeProvider _time;
    private readonly ILogger<RecordingLibrary> _logger;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _importGate = new(1, 1);
    private readonly List<Entry> _entries = [];
    private volatile IReadOnlyList<SavedRecording> _snapshot = [];
    private volatile bool _loaded;
    private DateTimeOffset _retryAt = DateTimeOffset.MinValue;
    private bool _failureLogged;

    public RecordingLibrary(AppPaths paths, TimeProvider time, ILogger<RecordingLibrary> logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _paths = paths;
        _time = time;
        _logger = logger;
    }

    /// <summary>The most sounds it will keep. This is a safety limit, far more than anyone makes.</summary>
    internal int MaxRecordings { get; init; } = 2000;

    /// <summary>The biggest sound the picker will play, which it does from memory.</summary>
    internal long MaxPlayableBytes { get; init; } = 64L * 1024 * 1024;

    public event EventHandler? Changed;

    public bool IsLoaded => _loaded;

    public int Count => _snapshot.Count;

    public IReadOnlyList<SavedRecording> List() => _snapshot;

    public Task PrepareAsync()
    {
        if (_loaded)
        {
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            var raise = false;
            try
            {
                lock (_gate)
                {
                    EnsureLoadedLocked(ref raise);
                }
            }
            catch (Exception ex)
            {
                Unexpected(ex);
            }

            if (raise)
            {
                RaiseChanged();
            }
        });
    }

    public Task<RecordingResult> AddAsync(string wavPath, string name) =>
        Run(() => Add(wavPath, name), RecordingResult.Failure);

    public Task<RecordingResult> RenameAsync(string id, string name) =>
        Run(() => Rename(id, name), RecordingResult.Failure);

    public Task<RecordingResult> DeleteAsync(string id) =>
        Run(() => Delete(id), RecordingResult.Failure);

    public Task<RecordingResult> TrashAsync(string id) =>
        Run(() => Trash(id), RecordingResult.Failure);

    public Task<RecordingResult> RestoreAsync(SavedRecording recording) =>
        Run(() => Restore(recording), RecordingResult.Failure);

    public Task DiscardTrashedAsync(string id) =>
        Task.Run(() =>
        {
            try
            {
                lock (_gate)
                {
                    if (RecordingFiles.IsValidId(id) && Find(id) is null)
                    {
                        foreach (var file in Directory.Exists(TrashDir) ? Directory.GetFiles(TrashDir, id + ".*") : [])
                        {
                            AtomicFile.TryDelete(file);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Unexpected(ex);
            }
        });

    public bool IsTrashed(string id)
    {
        try
        {
            lock (_gate)
            {
                return RecordingFiles.IsValidId(id) && Directory.Exists(TrashDir) && Directory.GetFiles(TrashDir, id + ".*").Length > 0;
            }
        }
        catch (Exception ex)
        {
            Unexpected(ex);
            return false;
        }
    }

    public Task<RecordingUse> OpenForUseAsync(string id) =>
        Run(() => OpenForUse(id), RecordingUse.Failure);

    public Task<RecordingAudio> ReadAudioAsync(string id) =>
        Run(() => ReadAudio(id), RecordingAudio.Failure);

    public async Task<ImportOutcome> ImportFilesAsync(IReadOnlyList<ImportCandidate> candidates)
    {
        if (candidates is null || candidates.Count == 0)
        {
            return new ImportOutcome(0, 0, 0, 0);
        }

        await _importGate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Import(candidates)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return ImportOutcome.Failed(Unexpected(ex));
        }
        finally
        {
            _importGate.Release();
        }
    }

    private Task<T> Run<T>(Func<T> work, Func<RecordingProblem, T> failure) =>
        Task.Run(() =>
        {
            try
            {
                return work();
            }
            catch (Exception ex)
            {
                return failure(Unexpected(ex));
            }
        });

    private RecordingResult Add(string? wavPath, string? name)
    {
        var raise = false;
        try
        {
            lock (_gate)
            {
                if (!EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                if (_entries.Count >= MaxRecordings)
                {
                    return RecordingResult.Failure(RecordingProblem.LibraryFull);
                }
            }

            if (string.IsNullOrWhiteSpace(wavPath))
            {
                return RecordingResult.Failure(RecordingProblem.NotASound);
            }

            var directory = _paths.RecordingLibraryDir;
            var id = RecordingFiles.NewId();
            var temp = RecordingFiles.TempPath(directory, id)!;
            var master = RecordingFiles.MasterPath(directory, id, "wav")!;
            var hash = string.Empty;
            long bytes = 0;
            int? duration = null;
            try
            {
                Directory.CreateDirectory(directory);
                using (var source = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var header = new byte[WavFile.HeaderBytes];
                    var read = source.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
                    if (!WavFile.TryGetFrames(header.AsSpan(0, read), source.Length, out _))
                    {
                        return RecordingResult.Failure(RecordingProblem.NotASound);
                    }

                    duration = WavFile.TryGetDuration(header.AsSpan(0, read), source.Length, out var milliseconds) ? milliseconds : null;
                    source.Position = 0;
                    (hash, bytes) = RecordingFiles.CopyAndHash(source, temp);
                }

                File.Move(temp, master, overwrite: false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return RecordingResult.Failure(RecordingProblem.NotASound);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("A recording couldn't be copied into My recordings ({Problem}).", RecordingFiles.Describe(ex));
                return RecordingResult.Failure(RecordingFiles.ProblemFor(ex));
            }
            finally
            {
                AtomicFile.TryDelete(temp);
            }

            var entry = new Entry
            {
                Id = id,
                Format = "wav",
                Name = RecordingNames.Sanitize(name),
                SavedAt = _time.GetUtcNow(),
                Bytes = bytes,
                DurationMs = RecordingFiles.SaneDuration(duration),
                Source = RecordingSource.Recorded,
                Hash = hash,
            };

            RecordingResult result;
            int count;
            lock (_gate)
            {
                if (_entries.Count >= MaxRecordings)
                {
                    AtomicFile.TryDelete(master);
                    return RecordingResult.Failure(RecordingProblem.LibraryFull);
                }

                var at = _entries.FindIndex(e => e.SavedAt <= entry.SavedAt);
                _entries.Insert(at < 0 ? _entries.Count : at, entry);
                if (!TrySaveIndexLocked(out var problem))
                {
                    _entries.Remove(entry);
                    AtomicFile.TryDelete(master);
                    return RecordingResult.Failure(problem);
                }

                PublishLocked();
                raise = true;
                count = _entries.Count;
                result = RecordingResult.Success(entry.ToSaved());
            }

            _logger.LogInformation("A recording was kept in My recordings ({Count} now).", count);
            return result;
        }
        finally
        {
            if (raise)
            {
                RaiseChanged();
            }
        }
    }

    private RecordingResult Rename(string? id, string? name)
    {
        var raise = false;
        try
        {
            RecordingResult result;
            lock (_gate)
            {
                if (!EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = Find(id);
                if (entry is null)
                {
                    return RecordingResult.Failure(RecordingProblem.NotFound);
                }

                var clean = RecordingNames.Sanitize(name);
                if (string.Equals(clean, entry.Name, StringComparison.Ordinal))
                {
                    return RecordingResult.Success(entry.ToSaved());
                }

                var before = entry.Name;
                entry.Name = clean;
                if (!TrySaveIndexLocked(out var problem))
                {
                    entry.Name = before;
                    return RecordingResult.Failure(problem);
                }

                PublishLocked();
                raise = true;
                result = RecordingResult.Success(entry.ToSaved());
            }

            _logger.LogInformation("A recording was renamed.");
            return result;
        }
        finally
        {
            if (raise)
            {
                RaiseChanged();
            }
        }
    }

    private RecordingResult Delete(string? id)
    {
        var raise = false;
        try
        {
            int count;
            lock (_gate)
            {
                if (!EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = Find(id);
                if (entry is null)
                {
                    return RecordingResult.Failure(RecordingProblem.NotFound);
                }

                var master = RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format);
                if (master is not null)
                {
                    try
                    {
                        File.Delete(master);
                    }
                    catch (DirectoryNotFoundException)
                    {
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning("A recording couldn't be deleted ({Problem}).", RecordingFiles.Describe(ex));
                        return RecordingResult.Failure(RecordingFiles.ProblemFor(ex));
                    }
                }

                _entries.Remove(entry);
                TrySaveIndexLocked(out _);
                PublishLocked();
                raise = true;
                count = _entries.Count;
            }

            _logger.LogInformation("A recording was deleted ({Count} left).", count);
            return RecordingResult.Success();
        }
        finally
        {
            if (raise)
            {
                RaiseChanged();
            }
        }
    }

    private string TrashDir => Path.Combine(_paths.RecordingLibraryDir, "trash");

    private RecordingResult Trash(string? id)
    {
        var raise = false;
        try
        {
            lock (_gate)
            {
                if (!EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = Find(id);
                var master = entry is null ? null : RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format);
                if (entry is null || master is null)
                {
                    return RecordingResult.Failure(RecordingProblem.NotFound);
                }

                var target = Path.Combine(TrashDir, entry.Id + "." + entry.Format);
                if (!File.Exists(master))
                {
                    // Nothing to keep: the file is already gone, so the entry can go too.
                    var gone = entry.ToSaved();
                    _entries.Remove(entry);
                    TrySaveIndexLocked(out _);
                    PublishLocked();
                    raise = true;
                    return RecordingResult.Success(gone);
                }

                try
                {
                    Directory.CreateDirectory(TrashDir);
                    File.Move(master, target, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("A recording couldn't be moved to the trash ({Problem}).", RecordingFiles.Describe(ex));
                    return RecordingResult.Failure(ex is FileNotFoundException ? RecordingProblem.NotFound : RecordingFiles.ProblemFor(ex));
                }

                var saved = entry.ToSaved();
                _entries.Remove(entry);
                TrySaveIndexLocked(out _);
                PublishLocked();
                raise = true;
                _logger.LogInformation("A recording was moved to the trash ({Count} left).", _entries.Count);
                return RecordingResult.Success(saved);
            }
        }
        finally
        {
            if (raise)
            {
                RaiseChanged();
            }
        }
    }

    private RecordingResult Restore(SavedRecording? recording)
    {
        var raise = false;
        try
        {
            lock (_gate)
            {
                if (recording is null || !EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                if (Find(recording.Id) is not null)
                {
                    return RecordingResult.Success(recording);
                }

                var master = RecordingFiles.MasterPath(_paths.RecordingLibraryDir, recording.Id, recording.Format);
                var trashed = Path.Combine(TrashDir, recording.Id + "." + recording.Format);
                if (master is null || !File.Exists(trashed))
                {
                    return RecordingResult.Failure(RecordingProblem.NotFound);
                }

                if (_entries.Count >= MaxRecordings)
                {
                    return RecordingResult.Failure(RecordingProblem.LibraryFull);
                }

                try
                {
                    File.Move(trashed, master, overwrite: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("A recording couldn't be put back ({Problem}).", RecordingFiles.Describe(ex));
                    return RecordingResult.Failure(RecordingFiles.ProblemFor(ex));
                }

                var entry = new Entry
                {
                    Id = recording.Id,
                    Format = recording.Format,
                    Name = recording.Name,
                    SavedAt = recording.SavedAt,
                    Bytes = recording.Bytes,
                    DurationMs = recording.DurationMs,
                    Source = recording.Source,
                };
                var at = _entries.FindIndex(e => e.SavedAt <= entry.SavedAt);
                _entries.Insert(at < 0 ? _entries.Count : at, entry);
                TrySaveIndexLocked(out _);
                PublishLocked();
                raise = true;
                _logger.LogInformation("A recording was put back ({Count} now).", _entries.Count);
                return RecordingResult.Success(entry.ToSaved());
            }
        }
        finally
        {
            if (raise)
            {
                RaiseChanged();
            }
        }
    }

    private RecordingUse OpenForUse(string? id)
    {
        var raise = false;
        try
        {
            lock (_gate)
            {
                if (!EnsureLoadedLocked(ref raise))
                {
                    return RecordingUse.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = Find(id);
                if (entry is null)
                {
                    return RecordingUse.Failure(RecordingProblem.NotFound);
                }

                var master = RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format);
                if (master is null || !File.Exists(master))
                {
                    ForgetLocked(entry);
                    raise = true;
                    return RecordingUse.Failure(RecordingProblem.NotFound);
                }

                var folder = Path.Combine(_paths.RecordingTempDir, RecordingFiles.NewId());
                var file = Path.Combine(folder, RecordingNames.Sanitize(entry.Name) + "." + entry.Format);
                var sound = new RecordedSound(file, entry.Name, folder);
                try
                {
                    Directory.CreateDirectory(folder);
                    using var source = new FileStream(master, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    source.CopyTo(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    sound.Discard();
                    if (ex is FileNotFoundException)
                    {
                        ForgetLocked(entry);
                        raise = true;
                        return RecordingUse.Failure(RecordingProblem.NotFound);
                    }

                    _logger.LogWarning("A recording couldn't be copied out of My recordings ({Problem}).", RecordingFiles.Describe(ex));
                    return RecordingUse.Failure(RecordingFiles.ProblemFor(ex));
                }

                return RecordingUse.Success(sound);
            }
        }
        finally
        {
            if (raise)
            {
                RaiseChanged();
            }
        }
    }

    private RecordingAudio ReadAudio(string? id)
    {
        var raise = false;
        try
        {
            lock (_gate)
            {
                if (!EnsureLoadedLocked(ref raise))
                {
                    return RecordingAudio.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = Find(id);
                if (entry is null)
                {
                    return RecordingAudio.Failure(RecordingProblem.NotFound);
                }

                var master = RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format);
                if (master is null || !File.Exists(master))
                {
                    ForgetLocked(entry);
                    raise = true;
                    return RecordingAudio.Failure(RecordingProblem.NotFound);
                }

                try
                {
                    using var source = new FileStream(master, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (source.Length > MaxPlayableBytes)
                    {
                        return RecordingAudio.Failure(RecordingProblem.TooBig);
                    }

                    var data = new byte[(int)source.Length];
                    source.ReadExactly(data);
                    int? duration = entry.DurationMs;
                    if (entry.Format == "wav" && WavFile.TryGetDuration(data, data.Length, out var milliseconds))
                    {
                        duration = RecordingFiles.SaneDuration(milliseconds);
                    }

                    return new RecordingAudio(data, entry.Format, duration, null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (ex is FileNotFoundException)
                    {
                        ForgetLocked(entry);
                        raise = true;
                        return RecordingAudio.Failure(RecordingProblem.NotFound);
                    }

                    _logger.LogWarning("A recording couldn't be read for playing ({Problem}).", RecordingFiles.Describe(ex));
                    return RecordingAudio.Failure(RecordingFiles.ProblemFor(ex));
                }
            }
        }
        finally
        {
            if (raise)
            {
                RaiseChanged();
            }
        }
    }

    private enum ImportStep
    {
        Added,
        AlreadyThere,
        Skipped,
        DiskFull,
    }

    private ImportOutcome Import(IReadOnlyList<ImportCandidate> candidates)
    {
        var raise = false;
        try
        {
            List<Entry> existing;
            lock (_gate)
            {
                if (!EnsureLoadedLocked(ref raise))
                {
                    return new ImportOutcome(candidates.Count, 0, 0, candidates.Count, RecordingProblem.CouldNotAccess);
                }

                existing = [.. _entries];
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

            var created = new List<Entry>();
            var alreadyThere = 0;
            var skipped = 0;
            RecordingProblem? problem = null;
            for (var i = 0; i < candidates.Count; i++)
            {
                if (existing.Count + created.Count >= MaxRecordings)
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
            lock (_gate)
            {
                var room = Math.Max(0, MaxRecordings - _entries.Count);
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
                    var start = _entries.FindIndex(e => e.SavedAt <= now);
                    if (start < 0)
                    {
                        start = _entries.Count;
                    }

                    var at = start;
                    foreach (var entry in created)
                    {
                        entry.SavedAt = now;
                        _entries.Insert(at++, entry);
                    }

                    if (!TrySaveIndexLocked(out var saveProblem))
                    {
                        _entries.RemoveRange(start, created.Count);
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
                        PublishLocked();
                        raise = true;
                    }
                }

                count = _entries.Count;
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
                RaiseChanged();
            }
        }
    }

    /// <summary>
    /// Copies one sound file in, if it is a sound that isn't there yet. The file it came from is only read. Nothing is
    /// left behind when it isn't kept.
    /// </summary>
    private ImportStep ImportOne(ImportCandidate? candidate, HashSet<string> known, out Entry? created)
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

            var header = new byte[HeaderBytes];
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
            created = new Entry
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

    private string? TryHash(Entry entry)
    {
        try
        {
            var path = RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format);
            return path is null ? null : RecordingFiles.HashOf(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private Entry? Find(string? id)
    {
        if (!RecordingFiles.IsValidId(id))
        {
            return null;
        }

        foreach (var entry in _entries)
        {
            if (string.Equals(entry.Id, id, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>A sound that has gone from the folder is dropped from the list too, so it isn't offered any more.</summary>
    private void ForgetLocked(Entry entry)
    {
        _entries.Remove(entry);
        TrySaveIndexLocked(out _);
        PublishLocked();
    }

    private void PublishLocked() => _snapshot = _entries.ConvertAll(e => e.ToSaved()).AsReadOnly();

    private bool TrySaveIndexLocked(out RecordingProblem problem)
    {
        problem = RecordingProblem.CouldNotAccess;
        try
        {
            var recordings = new List<RecordingIndexEntry?>(_entries.Count);
            foreach (var entry in _entries)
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
    private bool EnsureLoadedLocked(ref bool raise)
    {
        if (_loaded)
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
            _entries.Clear();
            _retryAt = _time.GetUtcNow() + RetryAfter;
            if (!_failureLogged)
            {
                _failureLogged = true;
                _logger.LogWarning("My recordings couldn't be opened ({Problem}). Stream Studio will try again.", RecordingFiles.Describe(ex));
            }

            return false;
        }

        _loaded = true;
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

        var entries = new List<Entry>();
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

        _entries.Clear();
        _entries.AddRange(entries.OrderByDescending(e => e.SavedAt));
        _logger.LogInformation("My recordings opened with {Count} sounds ({Found} found again).", _entries.Count, adopted);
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

    private Entry? ReadEntry(RecordingIndexEntry? raw, string directory, HashSet<string> seenIds, HashSet<string> keptFiles)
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
        return new Entry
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
    private Entry? Adopt(string path, string id, string format)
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
            return new Entry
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

    private RecordingProblem Unexpected(Exception ex)
    {
        _logger.LogWarning("My recordings hit a problem it didn't expect ({Problem}).", RecordingFiles.Describe(ex));
        return RecordingFiles.ProblemFor(ex);
    }

    private void RaiseChanged()
    {
        var handlers = Changed;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)handler)(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Something listening to My recordings failed ({Problem}).", RecordingFiles.Describe(ex));
            }
        }
    }

    private sealed class Entry
    {
        public string Id { get; init; } = string.Empty;

        public string Format { get; init; } = "wav";

        public string Name { get; set; } = RecordingNames.DefaultName;

        public DateTimeOffset SavedAt { get; set; }

        public long Bytes { get; init; }

        public int? DurationMs { get; init; }

        public RecordingSource Source { get; init; }

        public string? Hash { get; init; }

        public SavedRecording ToSaved() => new(Id, Name, SavedAt, Bytes, DurationMs, Format, Source);
    }
}
