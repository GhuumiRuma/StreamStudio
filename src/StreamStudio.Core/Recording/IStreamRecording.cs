using StreamStudio.Core.Common;

namespace StreamStudio.Core.Recording;

public enum StreamRecordingPhase { Idle, Starting, Recording, Finishing, Failed }

public sealed record StreamRecordingStatus(
    StreamRecordingPhase Phase = StreamRecordingPhase.Idle,
    string? FilePath = null,
    bool MakingClip = false,
    string? LastClipPath = null,
    string? Problem = null,
    string? StorageWarning = null,
    string? StorageProblem = null);

public sealed record StreamClipResult(string? FilePath, string? Problem)
{
    public bool Success => FilePath is not null && Problem is null;
}

public sealed record StreamRecordingFile(string FilePath, string Name, DateTime LastWritten, long Bytes, bool IsClip);

internal interface IStreamRecordingTitle
{
    Task<string?> ReadAsync(CancellationToken cancellationToken = default);
}

public interface IStreamRecording : INotifyChanged
{
    StreamRecordingStatus Status { get; }
    string Folder { get; }
    Task<StreamClipResult> ClipAsync(CancellationToken cancellationToken = default);
    IReadOnlyList<StreamRecordingFile> Files();
}
