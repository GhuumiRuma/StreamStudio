using StreamStudio.Core.Common;

namespace StreamStudio.Core.Recording;

/// <summary>
/// Why something to do with My recordings didn't work. The words for each are in
/// <c>RecordingsPickerPresenter.ProblemText</c>.
/// </summary>
public enum RecordingProblem
{
    /// <summary>That recording isn't in My recordings (any more).</summary>
    NotFound,

    /// <summary>The file isn't a sound My recordings can keep.</summary>
    NotASound,

    /// <summary>The drive is full.</summary>
    DiskFull,

    /// <summary>Windows wouldn't let Stream Studio read or write the recordings folder.</summary>
    CouldNotAccess,

    /// <summary>My recordings is at its limit.</summary>
    LibraryFull,

    /// <summary>The recording is too big to play in the picker.</summary>
    TooBig,

    /// <summary>Windows couldn't play it.</summary>
    CouldNotPlay,

    /// <summary>This kind of sound can't be played in the picker (it can still be used).</summary>
    CannotPreview,
}

/// <summary>How a recording got into My recordings.</summary>
public enum RecordingSource
{
    /// <summary>She recorded it with the recorder.</summary>
    Recorded,

    /// <summary>It was brought in from her soundboard.</summary>
    Soundboard,
}

/// <summary>
/// One sound in My recordings. <see cref="Id"/> is what everything else uses to refer to it; it is never a file name
/// or a path.
/// </summary>
/// <param name="Id">32 lowercase letters and digits, made by Stream Studio.</param>
/// <param name="Name">What she calls it. Always safe to use as a file name.</param>
/// <param name="SavedAt">When it was kept (or brought in).</param>
/// <param name="Bytes">How big the kept file is.</param>
/// <param name="DurationMs">How long it plays, when that could be worked out.</param>
/// <param name="Format">"wav", "mp3" or "ogg".</param>
/// <param name="Source">How it got here.</param>
public sealed record SavedRecording(
    string Id,
    string Name,
    DateTimeOffset SavedAt,
    long Bytes,
    int? DurationMs,
    string Format,
    RecordingSource Source);

/// <summary>What happened to a request to My recordings. <see cref="Problem"/> is null when it worked.</summary>
public sealed record RecordingResult(RecordingProblem? Problem, SavedRecording? Recording = null)
{
    public bool Ok => Problem is null;

    public static RecordingResult Success(SavedRecording? recording = null) => new(null, recording);

    public static RecordingResult Failure(RecordingProblem problem) => new(problem);
}

/// <summary>
/// A recording made ready to use: a temporary copy named after it, which the zone hands to its page exactly as it hands
/// a file from Browse. Call <see cref="RecordedSound.Discard"/> afterwards.
/// </summary>
public sealed record RecordingUse(RecordedSound? Sound, RecordingProblem? Problem)
{
    public static RecordingUse Success(RecordedSound sound) => new(sound, null);

    public static RecordingUse Failure(RecordingProblem problem) => new(null, problem);
}

/// <summary>A recording's sound in memory, for playing it.</summary>
public sealed record RecordingAudio(byte[]? Data, string Format, int? DurationMs, RecordingProblem? Problem)
{
    public static RecordingAudio Failure(RecordingProblem problem) => new(null, string.Empty, null, problem);
}

/// <summary>A sound file to bring into My recordings, and the name to keep it under.</summary>
public sealed record ImportCandidate(string Path, string Name);

/// <summary>How bringing sounds in went. Nothing here ever names a sound.</summary>
/// <param name="Found">How many sounds there were to look at.</param>
/// <param name="Added">How many were new, and are now in My recordings.</param>
/// <param name="AlreadyThere">How many had the same sound as one already in My recordings.</param>
/// <param name="Skipped">How many couldn't be read, or weren't sounds.</param>
/// <param name="Problem">Why it stopped early, if it did.</param>
public sealed record ImportOutcome(int Found, int Added, int AlreadyThere, int Skipped, RecordingProblem? Problem = null)
{
    /// <summary>The sounds this import added (so it can be undone). Never shown.</summary>
    public IReadOnlyList<SavedRecording> AddedRecordings { get; init; } = [];

    /// <summary>Two outcomes are the same when their counts and problem are; the list of added sounds is only for undo.</summary>
    public bool Equals(ImportOutcome? other) =>
        other is not null && Found == other.Found && Added == other.Added && AlreadyThere == other.AlreadyThere
        && Skipped == other.Skipped && Equals(Problem, other.Problem);

    public override int GetHashCode() => HashCode.Combine(Found, Added, AlreadyThere, Skipped, Problem);

    public static ImportOutcome Failed(RecordingProblem problem) => new(0, 0, 0, 0, problem);
}

/// <summary>
/// My recordings: every sound she records and keeps, in one place that every page's Record button can use (0.14.0).
/// There is one of these for the whole app. It is safe to use from any thread, and nothing here throws: a problem comes
/// back as a <see cref="RecordingProblem"/> for the caller to put into words.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when the list changes: a sound was kept, renamed,
/// deleted or brought in, or the list finished loading.
/// </summary>
public interface IRecordingLibrary : INotifyChanged
{
    /// <summary>The list has been read from the drive. Until then <see cref="List"/> is empty.</summary>
    bool IsLoaded { get; }

    /// <summary>How many sounds there are. This never waits.</summary>
    int Count { get; }

    /// <summary>The sounds, newest first. This never waits, and what it returns never changes (ask again after <see cref="INotifyChanged.Changed"/>).</summary>
    IReadOnlyList<SavedRecording> List();

    /// <summary>Reads the list from the drive if that hasn't happened yet. Safe to call as often as you like.</summary>
    Task PrepareAsync();

    /// <summary>Keeps a copy of a recorded sound (a WAV file made by the recorder) under <paramref name="name"/>.</summary>
    Task<RecordingResult> AddAsync(string wavPath, string name);

    /// <summary>Gives a sound a new name.</summary>
    Task<RecordingResult> RenameAsync(string id, string name);

    /// <summary>Deletes a sound from My recordings. Sounds already added to a page from it are separate copies and keep working.</summary>
    Task<RecordingResult> DeleteAsync(string id);

    /// <summary>Moves a sound out of My recordings into a trash folder inside it, so it can be put back. Nothing is lost until <see cref="DiscardTrashedAsync"/> or the next start.</summary>
    Task<RecordingResult> TrashAsync(string id);

    /// <summary>Puts a sound that <see cref="TrashAsync"/> moved back into My recordings, under the name and date it had.</summary>
    Task<RecordingResult> RestoreAsync(SavedRecording recording);

    /// <summary>Deletes a trashed sound for good. Does nothing if it was put back.</summary>
    Task DiscardTrashedAsync(string id);

    /// <summary>True when the sound's file is waiting in the trash.</summary>
    bool IsTrashed(string id);

    /// <summary>Makes a temporary copy of a sound, named after it, for a page to add. The original stays where it is.</summary>
    Task<RecordingUse> OpenForUseAsync(string id);

    /// <summary>Reads a sound into memory so it can be played.</summary>
    Task<RecordingAudio> ReadAudioAsync(string id);

    /// <summary>
    /// Brings sound files in (the sounds on her soundboard, for one). A sound that is already in My recordings is left
    /// out, so this is safe to do again. The files are only read.
    /// </summary>
    Task<ImportOutcome> ImportFilesAsync(IReadOnlyList<ImportCandidate> candidates);
}
