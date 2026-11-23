using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>My recordings, in memory: it keeps what it's told to, remembers what it was asked and fails when a test says so.</summary>
internal sealed class FakeRecordingLibrary : IRecordingLibrary
{
    private readonly object _gate = new();
    private readonly List<(string Path, string Name)> _added = [];
    private readonly List<IReadOnlyList<ImportCandidate>> _imports = [];
    private IReadOnlyList<SavedRecording> _items = [];

    public event EventHandler? Changed;

    public bool IsLoaded { get; set; } = true;

    public int Count => List().Count;

    /// <summary>What <see cref="AddAsync"/> was asked to keep, in order.</summary>
    public IReadOnlyList<(string Path, string Name)> Added
    {
        get { lock (_gate) return [.. _added]; }
    }

    /// <summary>What <see cref="ImportFilesAsync"/> was given, one list for each time it was asked.</summary>
    public IReadOnlyList<IReadOnlyList<ImportCandidate>> Imports
    {
        get { lock (_gate) return [.. _imports]; }
    }

    /// <summary>Makes <see cref="AddAsync"/> come back with this problem.</summary>
    public RecordingProblem? AddFails { get; set; }

    /// <summary>Makes <see cref="AddAsync"/> throw before it gives anything back.</summary>
    public Exception? AddThrows { get; set; }

    /// <summary>The sound <see cref="ReadAudioAsync"/> gives back for each id.</summary>
    public Dictionary<string, RecordingAudio> Audio { get; } = new(StringComparer.Ordinal);

    /// <summary>Runs when a sound is asked for, before it's given; a test can make it wait.</summary>
    public Func<string, Task>? ReadingAudio { get; set; }

    /// <summary>What <see cref="ImportFilesAsync"/> says happened. When null, every sound it was given was added.</summary>
    public ImportOutcome? ImportResult { get; set; }

    /// <summary>Makes <see cref="ImportFilesAsync"/> throw once it has noted what it was given.</summary>
    public Exception? ImportThrows { get; set; }

    public IReadOnlyList<SavedRecording> List()
    {
        lock (_gate)
        {
            return _items;
        }
    }

    /// <summary>Sets what the list holds, newest first, without telling anyone.</summary>
    public void Set(params SavedRecording[] items)
    {
        lock (_gate)
        {
            _items = items;
        }
    }

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public Task PrepareAsync() => Task.CompletedTask;

    public Task<RecordingResult> AddAsync(string wavPath, string name)
    {
        lock (_gate)
        {
            _added.Add((wavPath, name));
        }

        if (AddThrows is not null)
        {
            throw AddThrows;
        }

        return Task.FromResult(AddFails is { } problem ? RecordingResult.Failure(problem) : RecordingResult.Success());
    }

    public Task<RecordingResult> RenameAsync(string id, string name) =>
        Task.FromResult(RecordingResult.Failure(RecordingProblem.NotFound));

    public Task<RecordingResult> DeleteAsync(string id) =>
        Task.FromResult(RecordingResult.Failure(RecordingProblem.NotFound));

    public Task<RecordingResult> TrashAsync(string id) =>
        Task.FromResult(RecordingResult.Failure(RecordingProblem.NotFound));

    public Task<RecordingResult> RestoreAsync(SavedRecording recording) =>
        Task.FromResult(RecordingResult.Failure(RecordingProblem.NotFound));

    public Task DiscardTrashedAsync(string id) => Task.CompletedTask;

    public bool IsTrashed(string id) => false;

    public Task<RecordingUse> OpenForUseAsync(string id) =>
        Task.FromResult(RecordingUse.Failure(RecordingProblem.NotFound));

    public async Task<RecordingAudio> ReadAudioAsync(string id)
    {
        if (ReadingAudio is not null)
        {
            await ReadingAudio(id).ConfigureAwait(false);
        }

        return Audio.TryGetValue(id, out var audio) ? audio : RecordingAudio.Failure(RecordingProblem.NotFound);
    }

    public Task<ImportOutcome> ImportFilesAsync(IReadOnlyList<ImportCandidate> candidates)
    {
        lock (_gate)
        {
            _imports.Add(candidates);
        }

        if (ImportThrows is not null)
        {
            throw ImportThrows;
        }

        return Task.FromResult(ImportResult ?? new ImportOutcome(candidates.Count, candidates.Count, 0, 0));
    }

    /// <summary>A recording for a test: a WAV, kept just now unless said otherwise.</summary>
    public static SavedRecording Item(
        string id,
        string name = "A recording",
        int? durationMs = 2000,
        string format = "wav",
        long bytes = 384_000,
        RecordingSource source = RecordingSource.Recorded,
        DateTimeOffset? savedAt = null) =>
        new(id, name, savedAt ?? new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero), bytes, durationMs, format, source);
}

/// <summary>A pretend speaker: it keeps a list of what it was told to do and never makes a sound.</summary>
internal sealed class FakeRecordingOutput : IRecordingOutput
{
    private readonly object _gate = new();
    private readonly List<string> _calls = [];

    /// <summary>The kinds of sound it says it can play.</summary>
    public HashSet<string> Formats { get; } = new(StringComparer.OrdinalIgnoreCase) { "wav" };

    public Exception? PlayFails { get; set; }

    public Exception? StopFails { get; set; }

    public Exception? CanPlayFails { get; set; }

    /// <summary>"play wav 4" (the kind of sound and how many bytes) and "stop", in the order they happened.</summary>
    public IReadOnlyList<string> Calls
    {
        get { lock (_gate) return [.. _calls]; }
    }

    public int Plays => Calls.Count(call => call.StartsWith("play", StringComparison.Ordinal));

    public int Stops => Calls.Count(call => call == "stop");

    public bool CanPlay(string format) =>
        CanPlayFails is null ? Formats.Contains(format) : throw CanPlayFails;

    public void Play(byte[] data, string format)
    {
        if (PlayFails is not null)
        {
            throw PlayFails;
        }

        lock (_gate)
        {
            _calls.Add($"play {format} {data.Length}");
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _calls.Add("stop");
        }

        if (StopFails is not null)
        {
            throw StopFails;
        }
    }
}
