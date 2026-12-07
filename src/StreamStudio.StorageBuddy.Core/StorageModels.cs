namespace StreamStudio.StorageBuddy.Core;

public sealed record StorageEntry
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public bool IsFolder { get; init; }
    public long? SizeBytes { get; init; }
    public DateTimeOffset? ModifiedAt { get; init; }
    public string? ContentType { get; init; }
}

public readonly record struct StorageTransferProgress(
    string Name,
    long CompletedBytes,
    long TotalBytes);

public enum StorageProblem
{
    Invalid,
    Conflict,
    NotFound,
    AccessDenied,
    Unavailable
}

public sealed class StorageBuddyException(StorageProblem problem, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public StorageProblem Problem { get; } = problem;
}
