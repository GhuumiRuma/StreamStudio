using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Frontend;

/// <summary>
/// Keeps the scene collection file safe. Changes are saved a couple of seconds after they stop (and at least every
/// ten seconds while they keep coming), written in the background through a temporary file so a crash mid-write
/// never leaves half a file, and every ten minutes the previous version is copied to a backups folder (the newest
/// twenty are kept). If the file can't be read, the newest backup that can is used instead, and she's told so.
/// </summary>
internal sealed class CollectionStore : IDisposable
{
    private const string Category = "Scenes";
    private const string BackupPrefix = "scenes-";
    private const string BackupTimeFormat = "yyyyMMdd-HHmmss";

    private readonly string _path;
    private readonly string _backupDirectory;
    private readonly Action<Action> _post;
    private readonly Func<string?> _build;
    private readonly CollectionStoreOptions _options;
    private readonly ITimer _timer;
    private readonly Lock _gate = new();
    private readonly Lock _fileLock = new();

    // Pending background write; guarded by _gate.
    private string? _pendingJson;
    private long _pendingSeq;
    private long _nextSeq;
    private bool _writing;
    private Task _writer = Task.CompletedTask;

    // Guarded by _fileLock.
    private long _writtenSeq;
    private DateTimeOffset? _lastBackup;
    private bool _lastBackupKnown;

    // Main thread only.
    private bool _dirty;
    private DateTimeOffset _dirtySince;
    private bool _disposed;

    /// <param name="path">The collection file.</param>
    /// <param name="backupDirectory">Where rolling backups go.</param>
    /// <param name="post">Runs an action on the engine's main thread (where <paramref name="build"/> must run).</param>
    /// <param name="build">Builds the collection's JSON, or null when there's nothing to save.</param>
    public CollectionStore(string path, string backupDirectory, Action<Action> post, Func<string?> build, CollectionStoreOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentException.ThrowIfNullOrEmpty(backupDirectory);
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(build);
        _path = Path.GetFullPath(path);
        _backupDirectory = Path.GetFullPath(backupDirectory);
        _post = post;
        _build = build;
        _options = options ?? CollectionStoreOptions.Default;
        _timer = _options.Time.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public string FilePath => _path;

    /// <summary>Whether there are changes not handed to the writer yet.</summary>
    public bool IsDirty => _dirty;

    /// <summary>Reads the collection, falling back to the newest readable backup.</summary>
    /// <returns>The collection (null to start a new one) and anything she should be told, in plain words.</returns>
    public CollectionReadResult Read()
    {
        var notices = new List<string>();
        var name = Path.GetFileName(_path);
        var mainExists = File.Exists(_path);
        string? keptAs = null;
        if (mainExists)
        {
            if (TryParse(_path) is { } root)
            {
                return new CollectionReadResult(root, notices, FromBackup: null);
            }

            keptAs = KeepBrokenCopy();
            EngineLog.Current.Warn(Category, "The scenes file couldn't be read; looking for a backup.");
        }

        foreach (var (backup, when) in Backups())
        {
            if (TryParse(backup) is not { } root)
            {
                continue;
            }

            var whenText = when.ToString("d MMMM 'at' h:mm tt", CultureInfo.InvariantCulture);
            notices.Add(mainExists
                ? $"Stream Studio couldn't read your scenes file, so it opened the backup from {whenText}." + KeptAs(keptAs)
                : $"Your scenes file was missing, so Stream Studio opened the backup from {whenText}.");
            EngineLog.Current.Warn(Category, $"Loaded the scenes backup {Path.GetFileName(backup)}.");
            return new CollectionReadResult(root, notices, backup);
        }

        if (mainExists)
        {
            notices.Add("Stream Studio couldn't read your scenes file and found no backup, so it started with an empty scene." + KeptAs(keptAs));
        }

        return new CollectionReadResult(null, notices, FromBackup: null);

        string KeptAs(string? copy) => copy is null ? string.Empty : $" The unreadable file was kept as {Path.GetFileName(copy)} next to {name}.";
    }

    /// <summary>Notes a change; it's saved once changes pause. Main thread only.</summary>
    public void MarkDirty()
    {
        if (_disposed)
        {
            return;
        }

        var now = _options.Time.GetUtcNow();
        if (!_dirty)
        {
            _dirty = true;
            _dirtySince = now;
        }

        var due = _dirtySince + _options.MaxDelay;
        var next = now + _options.Debounce;
        var wait = (next < due ? next : due) - now;
        _timer.Change(wait < TimeSpan.Zero ? TimeSpan.Zero : wait, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Builds and writes the collection now, waiting for the write. Main thread only.</summary>
    /// <returns>False when nothing was written (nothing to save, or the disk refused).</returns>
    public bool SaveNow()
    {
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _dirty = false;
        var json = _build();
        if (json is null)
        {
            return false;
        }

        long seq;
        lock (_gate)
        {
            seq = ++_nextSeq;

            // Anything queued before this is older; the background writer will skip it.
            _pendingJson = null;
        }

        return Write(json, seq);
    }

    /// <summary>Hands JSON to the background writer; a newer one replaces one still waiting.</summary>
    public void Queue(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        lock (_gate)
        {
            _pendingJson = json;
            _pendingSeq = ++_nextSeq;
            if (_writing)
            {
                return;
            }

            _writing = true;
            _writer = Task.Run(WriteLoop);
        }
    }

    /// <summary>Waits until the background writer has nothing left to do.</summary>
    public bool WaitForWrites(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            Task writer;
            lock (_gate)
            {
                if (!_writing)
                {
                    return true;
                }

                writer = _writer;
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero || !writer.Wait(remaining))
            {
                return false;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Dispose();
        WaitForWrites(TimeSpan.FromSeconds(5));
    }

    private void OnTimer()
    {
        try
        {
            _post(SaveIfDirty);
        }
        catch (Exception ex)
        {
            // The main thread is gone (shutting down); the final save happens there.
            EngineLog.Current.Debug(Category, $"Couldn't schedule a save: {ex.Message}");
        }
    }

    private void SaveIfDirty()
    {
        if (!_dirty || _disposed)
        {
            return;
        }

        _dirty = false;
        string? json;
        try
        {
            json = _build();
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(Category, "Couldn't put the scenes together to save them.", ex);
            return;
        }

        if (json is not null)
        {
            Queue(json);
        }
    }

    private void WriteLoop()
    {
        while (true)
        {
            string json;
            long seq;
            lock (_gate)
            {
                if (_pendingJson is null)
                {
                    _writing = false;
                    return;
                }

                json = _pendingJson;
                seq = _pendingSeq;
                _pendingJson = null;
            }

            Write(json, seq);
        }
    }

    private bool Write(string json, long seq)
    {
        lock (_fileLock)
        {
            if (seq <= _writtenSeq)
            {
                return true;
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    BackUpIfDue();
                    AtomicFile.WriteAllText(_path, json);
                    _writtenSeq = seq;
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt >= 3)
                    {
                        EngineLog.Current.Error(Category, $"Couldn't save the scenes: {ex.Message}");
                        return false;
                    }

                    // Usually a virus scanner or backup tool holding the file for a moment.
                    Thread.Sleep(250 * attempt);
                }
            }
        }
    }

    /// <summary>Before overwriting, keeps a copy of the current file if the newest backup is old enough.</summary>
    private void BackUpIfDue()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        if (!_lastBackupKnown)
        {
            _lastBackup = Backups().Select(b => (DateTimeOffset?)b.When).FirstOrDefault();
            _lastBackupKnown = true;
        }

        var now = _options.Time.GetLocalNow();
        if (_lastBackup is { } last && now - last < _options.BackupInterval && now >= last)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_backupDirectory);
            var target = Path.Combine(_backupDirectory, BackupPrefix + now.ToString(BackupTimeFormat, CultureInfo.InvariantCulture) + ".json");
            File.Copy(_path, target, overwrite: true);
            _lastBackup = now;
            foreach (var (old, _) in Backups().Skip(_options.BackupsKept))
            {
                File.Delete(old);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A missed backup shouldn't stop the save itself.
            EngineLog.Current.Warn(Category, $"Couldn't keep a backup of the scenes: {ex.Message}");
        }
    }

    /// <summary>The backups, newest first.</summary>
    private List<(string Path, DateTimeOffset When)> Backups()
    {
        var backups = new List<(string Path, DateTimeOffset When)>();
        if (!Directory.Exists(_backupDirectory))
        {
            return backups;
        }

        foreach (var file in Directory.EnumerateFiles(_backupDirectory, BackupPrefix + "*.json"))
        {
            var stamp = Path.GetFileNameWithoutExtension(file)[BackupPrefix.Length..];
            if (DateTime.TryParseExact(stamp, BackupTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var when))
            {
                backups.Add((file, new DateTimeOffset(when)));
            }
        }

        backups.Sort((a, b) => b.When.CompareTo(a.When));
        return backups;
    }

    private string? KeepBrokenCopy()
    {
        var copy = _path + ".broken";
        try
        {
            File.Copy(_path, copy, overwrite: true);
            return copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EngineLog.Current.Warn(Category, $"Couldn't keep a copy of the unreadable scenes file: {ex.Message}");
            return null;
        }
    }

    private static JsonObject? TryParse(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text) as JsonObject;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

/// <summary>Timing for <see cref="CollectionStore"/>; tests shorten these.</summary>
internal sealed record CollectionStoreOptions
{
    public static CollectionStoreOptions Default { get; } = new();

    /// <summary>How long changes must pause before they're saved.</summary>
    public TimeSpan Debounce { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The longest a change waits while changes keep coming.</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How often the previous version is copied to the backups folder.</summary>
    public TimeSpan BackupInterval { get; init; } = TimeSpan.FromMinutes(10);

    public int BackupsKept { get; init; } = 20;

    public TimeProvider Time { get; init; } = TimeProvider.System;
}

/// <param name="Root">The collection, or null to start a new one.</param>
/// <param name="Notices">What she should be told, in plain words (empty normally).</param>
/// <param name="FromBackup">The backup that was used, when the main file wasn't.</param>
internal sealed record CollectionReadResult(JsonObject? Root, IReadOnlyList<string> Notices, string? FromBackup);
