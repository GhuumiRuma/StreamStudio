using System.Globalization;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Audio;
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
    private readonly AppPaths _paths;
    private readonly TimeProvider _time;
    private readonly ILogger<RecordingLibrary> _logger;
    private readonly RecordingIndexStore _index;
    private readonly RecordingImporter _importer;
    private readonly SemaphoreSlim _importGate = new(1, 1);

    public RecordingLibrary(AppPaths paths, TimeProvider time, ILogger<RecordingLibrary> logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _paths = paths;
        _time = time;
        _logger = logger;
        _index = new RecordingIndexStore(paths, time, logger);
        _importer = new RecordingImporter(paths, time, logger, _index, () => MaxRecordings, RaiseChanged);
    }

    /// <summary>The most sounds it will keep. This is a safety limit, far more than anyone makes.</summary>
    internal int MaxRecordings { get; init; } = 2000;

    /// <summary>The biggest sound the picker will play, which it does from memory.</summary>
    internal long MaxPlayableBytes { get; init; } = 64L * 1024 * 1024;

    public event EventHandler? Changed;

    public bool IsLoaded => _index.Loaded;

    public int Count => _index.Snapshot.Count;

    public IReadOnlyList<SavedRecording> List() => _index.Snapshot;

    public Task PrepareAsync()
    {
        if (_index.Loaded)
        {
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            var raise = false;
            try
            {
                lock (_index.Gate)
                {
                    _index.EnsureLoadedLocked(ref raise);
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
                lock (_index.Gate)
                {
                    if (RecordingFiles.IsValidId(id) && _index.Find(id) is null)
                    {
                        foreach (var file in Directory.Exists(_index.TrashDir) ? Directory.GetFiles(_index.TrashDir, id + ".*") : [])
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
            lock (_index.Gate)
            {
                return RecordingFiles.IsValidId(id) && Directory.Exists(_index.TrashDir) && Directory.GetFiles(_index.TrashDir, id + ".*").Length > 0;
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
            return await Task.Run(() => _importer.Import(candidates)).ConfigureAwait(false);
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
            lock (_index.Gate)
            {
                if (!_index.EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                if (_index.Entries.Count >= MaxRecordings)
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

            var entry = new LibraryEntry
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
            lock (_index.Gate)
            {
                if (_index.Entries.Count >= MaxRecordings)
                {
                    AtomicFile.TryDelete(master);
                    return RecordingResult.Failure(RecordingProblem.LibraryFull);
                }

                var at = _index.Entries.FindIndex(e => e.SavedAt <= entry.SavedAt);
                _index.Entries.Insert(at < 0 ? _index.Entries.Count : at, entry);
                if (!_index.TrySaveIndexLocked(out var problem))
                {
                    _index.Entries.Remove(entry);
                    AtomicFile.TryDelete(master);
                    return RecordingResult.Failure(problem);
                }

                _index.PublishLocked();
                raise = true;
                count = _index.Entries.Count;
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
            lock (_index.Gate)
            {
                if (!_index.EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = _index.Find(id);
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
                if (!_index.TrySaveIndexLocked(out var problem))
                {
                    entry.Name = before;
                    return RecordingResult.Failure(problem);
                }

                _index.PublishLocked();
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
            lock (_index.Gate)
            {
                if (!_index.EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = _index.Find(id);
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

                _index.Entries.Remove(entry);
                _index.TrySaveIndexLocked(out _);
                _index.PublishLocked();
                raise = true;
                count = _index.Entries.Count;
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

    private RecordingResult Trash(string? id)
    {
        var raise = false;
        try
        {
            lock (_index.Gate)
            {
                if (!_index.EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = _index.Find(id);
                var master = entry is null ? null : RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format);
                if (entry is null || master is null)
                {
                    return RecordingResult.Failure(RecordingProblem.NotFound);
                }

                var target = Path.Combine(_index.TrashDir, entry.Id + "." + entry.Format);
                if (!File.Exists(master))
                {
                    // Nothing to keep: the file is already gone, so the entry can go too.
                    var gone = entry.ToSaved();
                    _index.Entries.Remove(entry);
                    _index.TrySaveIndexLocked(out _);
                    _index.PublishLocked();
                    raise = true;
                    return RecordingResult.Success(gone);
                }

                try
                {
                    Directory.CreateDirectory(_index.TrashDir);
                    File.Move(master, target, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("A recording couldn't be moved to the trash ({Problem}).", RecordingFiles.Describe(ex));
                    return RecordingResult.Failure(ex is FileNotFoundException ? RecordingProblem.NotFound : RecordingFiles.ProblemFor(ex));
                }

                var saved = entry.ToSaved();
                _index.Entries.Remove(entry);
                _index.TrySaveIndexLocked(out _);
                _index.PublishLocked();
                raise = true;
                _logger.LogInformation("A recording was moved to the trash ({Count} left).", _index.Entries.Count);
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
            lock (_index.Gate)
            {
                if (recording is null || !_index.EnsureLoadedLocked(ref raise))
                {
                    return RecordingResult.Failure(RecordingProblem.CouldNotAccess);
                }

                if (_index.Find(recording.Id) is not null)
                {
                    return RecordingResult.Success(recording);
                }

                var master = RecordingFiles.MasterPath(_paths.RecordingLibraryDir, recording.Id, recording.Format);
                var trashed = Path.Combine(_index.TrashDir, recording.Id + "." + recording.Format);
                if (master is null || !File.Exists(trashed))
                {
                    return RecordingResult.Failure(RecordingProblem.NotFound);
                }

                if (_index.Entries.Count >= MaxRecordings)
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

                var entry = new LibraryEntry
                {
                    Id = recording.Id,
                    Format = recording.Format,
                    Name = recording.Name,
                    SavedAt = recording.SavedAt,
                    Bytes = recording.Bytes,
                    DurationMs = recording.DurationMs,
                    Source = recording.Source,
                };
                var at = _index.Entries.FindIndex(e => e.SavedAt <= entry.SavedAt);
                _index.Entries.Insert(at < 0 ? _index.Entries.Count : at, entry);
                _index.TrySaveIndexLocked(out _);
                _index.PublishLocked();
                raise = true;
                _logger.LogInformation("A recording was put back ({Count} now).", _index.Entries.Count);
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
            lock (_index.Gate)
            {
                if (!_index.EnsureLoadedLocked(ref raise))
                {
                    return RecordingUse.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = _index.Find(id);
                if (entry is null)
                {
                    return RecordingUse.Failure(RecordingProblem.NotFound);
                }

                var master = RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format);
                if (master is null || !File.Exists(master))
                {
                    _index.ForgetLocked(entry);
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
                        _index.ForgetLocked(entry);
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
            lock (_index.Gate)
            {
                if (!_index.EnsureLoadedLocked(ref raise))
                {
                    return RecordingAudio.Failure(RecordingProblem.CouldNotAccess);
                }

                var entry = _index.Find(id);
                if (entry is null)
                {
                    return RecordingAudio.Failure(RecordingProblem.NotFound);
                }

                var master = RecordingFiles.MasterPath(_paths.RecordingLibraryDir, entry.Id, entry.Format);
                if (master is null || !File.Exists(master))
                {
                    _index.ForgetLocked(entry);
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
                        _index.ForgetLocked(entry);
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
}
