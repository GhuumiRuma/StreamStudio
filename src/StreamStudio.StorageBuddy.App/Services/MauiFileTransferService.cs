using CommunityToolkit.Maui.Storage;
using Microsoft.Extensions.Logging;
using StreamStudio.StorageBuddy.Core;

namespace StreamStudio.StorageBuddy.App;

public sealed record StorageUploadFile(
    string Name,
    long Length,
    string? ContentType,
    Func<Task<Stream>> OpenAsync);

public interface IFileTransferService
{
    Task<IReadOnlyList<StorageUploadFile>> PickUploadsAsync();

    Task<string> SaveDownloadAsync(
        IStorageBrowser browser,
        StorageEntry entry,
        IProgress<StorageTransferProgress> progress,
        CancellationToken cancellationToken);
}

public sealed class MauiFileTransferService(ILogger<MauiFileTransferService> logger) : IFileTransferService
{
    public async Task<IReadOnlyList<StorageUploadFile>> PickUploadsAsync()
    {
        IEnumerable<FileResult>? picked;
        try
        {
            picked = await FilePicker.Default.PickMultipleAsync(new PickOptions
            {
                PickerTitle = "Choose files to upload"
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new StorageBuddyException(StorageProblem.Unavailable, "StorageBuddy couldn't open the file picker.", exception);
        }

        if (picked is null) return [];
        return picked.Select(file =>
        {
            long length = 0;
            if (!string.IsNullOrWhiteSpace(file.FullPath) && File.Exists(file.FullPath))
                length = new FileInfo(file.FullPath).Length;

            return new StorageUploadFile(
                file.FileName,
                length,
                file.ContentType,
                file.OpenReadAsync);
        }).ToList();
    }

    public async Task<string> SaveDownloadAsync(
        IStorageBrowser browser,
        StorageEntry entry,
        IProgress<StorageTransferProgress> progress,
        CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine(FileSystem.Current.CacheDirectory, $"storagebuddy-{Guid.NewGuid():N}.download");
        try
        {
            await using (var temp = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await browser.DownloadAsync(entry, temp, progress, cancellationToken);
                temp.Position = 0;
                var result = await FileSaver.Default.SaveAsync(entry.Name, temp, cancellationToken);
                if (!result.IsSuccessful)
                {
                    if (result.Exception is OperationCanceledException)
                        throw new OperationCanceledException("Saving the download was canceled.", result.Exception, cancellationToken);
                    throw new StorageBuddyException(
                        StorageProblem.Unavailable,
                        "The file couldn't be saved on this device.",
                        result.Exception);
                }

                return result.FilePath ?? "the selected folder";
            }
        }
        finally
        {
            try
            {
                File.Delete(tempPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "A temporary StorageBuddy download could not be removed from {Path}.", tempPath);
            }
        }
    }
}
