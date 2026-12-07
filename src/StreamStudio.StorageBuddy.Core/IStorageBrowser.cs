namespace StreamStudio.StorageBuddy.Core;

public interface IStorageBrowser
{
    Task<IReadOnlyList<StorageEntry>> ListAsync(
        string? prefix,
        CancellationToken cancellationToken);

    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);

    Task UploadAsync(
        string? prefix,
        string fileName,
        Stream content,
        long length,
        string? contentType,
        IProgress<StorageTransferProgress>? progress,
        CancellationToken cancellationToken);

    Task DownloadAsync(
        StorageEntry entry,
        Stream destination,
        IProgress<StorageTransferProgress>? progress,
        CancellationToken cancellationToken);

    Task<StorageEntry> CreateFolderAsync(
        string? prefix,
        string name,
        CancellationToken cancellationToken);

    Task RenameAsync(
        StorageEntry entry,
        string newName,
        IProgress<StorageTransferProgress>? progress,
        CancellationToken cancellationToken);

    Task DeleteAsync(
        StorageEntry entry,
        IProgress<StorageTransferProgress>? progress,
        CancellationToken cancellationToken);
}
