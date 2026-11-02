namespace StreamStudio.Core.Engine.Import;

/// <summary>What a note in the import report is about, so the report can group them.</summary>
public enum ObsImportNoteKind
{
    /// <summary>Something she needs to do, like picking her camera again.</summary>
    Action,

    /// <summary>Something that didn't come across, like a plugin or a script.</summary>
    NotImported,

    /// <summary>Something Stream Studio changed so it works here.</summary>
    Changed,
}

/// <summary>One line of the import report, in plain words.</summary>
public sealed record ObsImportNote(ObsImportNoteKind Kind, string Text);

/// <summary>Whether there are OBS scenes on this PC to copy.</summary>
/// <param name="Problem">Why not, in plain words, when <paramref name="Found"/> is false.</param>
public sealed record ObsImportAvailability(bool Found, string? CollectionName, int Scenes, int Sources, string? Problem)
{
    public static ObsImportAvailability NotFound(string problem) => new(false, null, 0, 0, problem);
}

/// <summary>What happened when her OBS scenes were copied into the built-in engine.</summary>
/// <param name="CollectionName">The OBS scene collection that was copied.</param>
/// <param name="Picture">The picture and quality that came across, e.g. "1280×720 at 30 fps, 2500 kbps", or null.</param>
/// <param name="PreviousScenesBackup">Where the engine's earlier scenes were kept, or null when there weren't any.</param>
public sealed record ObsImportReport(
    string CollectionName,
    int Scenes,
    int Sources,
    string? Picture,
    IReadOnlyList<ObsImportNote> Notes,
    DateTimeOffset ImportedAt,
    string? PreviousScenesBackup)
{
    /// <summary>True when everything came across as it was.</summary>
    public bool Complete => Notes.Count == 0;
}

/// <summary>A step of the import, for the screen.</summary>
/// <param name="Fraction">How far the step is (0 to 1), when known (the download).</param>
public sealed record ObsImportProgress(string Step, double? Fraction = null);

/// <summary>
/// Copies the scenes and quality from the owner's OBS into Stream Studio's built-in engine. Her OBS files are only
/// ever read, never changed.
/// </summary>
public interface IObsImport
{
    /// <summary>The report of the last import, or null when her scenes were never copied.</summary>
    ObsImportReport? LastReport { get; }

    /// <summary>Looks for her OBS scenes (read-only).</summary>
    Task<ObsImportAvailability> CheckAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads the video engine if needed, copies her OBS scenes and quality into it, switches Stream Studio to the
    /// built-in engine and starts it. Refused while live.
    /// </summary>
    /// <param name="progress">Plain-language steps, for the screen.</param>
    /// <exception cref="ObsImportException">It couldn't be done; the message says why, and nothing was changed.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; nothing was changed (the engine may stay downloaded).</exception>
    Task<ObsImportReport> ImportAsync(IProgress<ObsImportProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>Copying her scenes failed; the message says why in plain words.</summary>
public sealed class ObsImportException(string message, Exception? innerException = null) : Exception(message, innerException);
