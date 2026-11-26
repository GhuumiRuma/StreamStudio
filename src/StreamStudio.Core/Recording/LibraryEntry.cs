namespace StreamStudio.Core.Recording;

/// <summary>One sound in the list.</summary>
internal sealed class LibraryEntry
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
