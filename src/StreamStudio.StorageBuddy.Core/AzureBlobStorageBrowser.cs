using Azure;
using Azure.Core;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace StreamStudio.StorageBuddy.Core;

public sealed class AzureBlobStorageBrowser : IStorageBrowser
{
    private readonly BlobContainerClient _container;

    public AzureBlobStorageBrowser(StorageConnection connection, TokenCredential credential)
    {
        if (StorageConnection.Problem(connection) is { } problem)
            throw new StorageBuddyException(StorageProblem.Invalid, problem);

        _container = new BlobServiceClient(connection.ServiceUri, credential, new BlobClientOptions
        {
            Retry =
            {
                MaxRetries = 4,
                Delay = TimeSpan.FromMilliseconds(250),
                MaxDelay = TimeSpan.FromSeconds(4),
                NetworkTimeout = TimeSpan.FromSeconds(30)
            }
        }).GetBlobContainerClient(connection.ContainerName);
    }

    public async Task<IReadOnlyList<StorageEntry>> ListAsync(
        string? prefix,
        CancellationToken cancellationToken)
    {
        try
        {
            var cleanPrefix = BlobPath.PrefixOf(BlobPath.NormalizePrefix(prefix));
            var entries = new List<StorageEntry>();
            await foreach (var item in _container.GetBlobsByHierarchyAsync(
                delimiter: "/",
                prefix: cleanPrefix,
                cancellationToken: cancellationToken))
            {
                if (item.IsPrefix)
                {
                    var path = item.Prefix.TrimEnd('/');
                    var name = BlobPath.Leaf(path);
                    if (name.Length > 0)
                    {
                        entries.Add(new StorageEntry
                        {
                            Name = name,
                            Path = path,
                            IsFolder = true
                        });
                    }

                    continue;
                }

                if (!item.IsBlob || BlobPath.IsFolderMarker(item.Blob.Name)) continue;
                var properties = item.Blob.Properties;
                entries.Add(new StorageEntry
                {
                    Name = BlobPath.Leaf(item.Blob.Name),
                    Path = item.Blob.Name,
                    SizeBytes = properties.ContentLength,
                    ModifiedAt = properties.LastModified,
                    ContentType = properties.ContentType
                });
            }

            return entries
                .OrderBy(entry => entry.IsFolder ? 0 : 1)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Name, StringComparer.Ordinal)
                .ToList();
        }
        catch (RequestFailedException ex)
        {
            throw Map(ex);
        }
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var cleanPath = BlobPath.NormalizePrefix(path);
            if ((await _container.GetBlobClient(cleanPath).ExistsAsync(cancellationToken)).Value)
                return true;

            var prefix = BlobPath.PrefixOf(cleanPath);
            await using var pages = _container
                .GetBlobsAsync(prefix: prefix, cancellationToken: cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            return await pages.MoveNextAsync();
        }
        catch (RequestFailedException ex)
        {
            throw Map(ex);
        }
    }

    public async Task UploadAsync(
        string? prefix,
        string fileName,
        Stream content,
        long length,
        string? contentType,
        IProgress<StorageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var path = BlobPath.Combine(prefix, fileName);
        if (await ExistsAsync(path, cancellationToken))
            throw new StorageBuddyException(StorageProblem.Conflict, "A file or folder with that name already exists.");

        var options = new BlobUploadOptions
        {
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType ?? "application/octet-stream" },
            ProgressHandler = BytesProgress(progress, fileName, length),
            TransferOptions = new StorageTransferOptions
            {
                InitialTransferSize = 4 * 1024 * 1024,
                MaximumTransferSize = 8 * 1024 * 1024,
                MaximumConcurrency = 4
            }
        };

        try
        {
            await _container.GetBlobClient(path).UploadAsync(content, options, cancellationToken);
        }
        catch (RequestFailedException ex)
        {
            throw Map(ex);
        }
    }

    public async Task DownloadAsync(
        StorageEntry entry,
        Stream destination,
        IProgress<StorageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (entry.IsFolder)
            throw new StorageBuddyException(StorageProblem.Invalid, "Choose one file to download.");

        try
        {
            var options = new BlobDownloadToOptions
            {
                ProgressHandler = BytesProgress(progress, entry.Name, entry.SizeBytes ?? 0),
                TransferOptions = new StorageTransferOptions
                {
                    InitialTransferSize = 4 * 1024 * 1024,
                    MaximumTransferSize = 8 * 1024 * 1024,
                    MaximumConcurrency = 4
                }
            };
            await _container.GetBlobClient(entry.Path).DownloadToAsync(destination, options, cancellationToken);
        }
        catch (RequestFailedException ex)
        {
            throw Map(ex);
        }
    }

    public async Task<StorageEntry> CreateFolderAsync(
        string? prefix,
        string name,
        CancellationToken cancellationToken)
    {
        var path = BlobPath.Combine(prefix, name);
        if (await ExistsAsync(path, cancellationToken))
            throw new StorageBuddyException(StorageProblem.Conflict, "A folder with that name already exists.");

        var markerPath = $"{path}/{BlobPath.FolderMarkerName}";
        using var marker = new MemoryStream([]);
        try
        {
            await _container.GetBlobClient(markerPath).UploadAsync(marker, new BlobUploadOptions
            {
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/x-storagebuddy-folder" },
                Metadata = new Dictionary<string, string> { ["storagebuddy-folder"] = "true" }
            }, cancellationToken);
        }
        catch (RequestFailedException ex)
        {
            throw Map(ex);
        }

        return new StorageEntry
        {
            Name = name,
            Path = path,
            IsFolder = true
        };
    }

    public async Task RenameAsync(
        StorageEntry entry,
        string newName,
        IProgress<StorageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        BlobPath.ValidateName(newName);
        var parent = BlobPath.Parent(entry.Path);
        var destination = BlobPath.Combine(parent, newName);
        if (string.Equals(entry.Path, destination, StringComparison.Ordinal)) return;
        if (await ExistsAsync(destination, cancellationToken))
            throw new StorageBuddyException(StorageProblem.Conflict, "That name is already in use in this folder.");

        if (!entry.IsFolder)
        {
            await MoveBlobAsync(entry.Path, destination, cancellationToken);
            return;
        }

        var sourcePrefix = BlobPath.PrefixOf(entry.Path);
        var destinationPrefix = BlobPath.PrefixOf(destination);
        var sourceNames = await BlobNamesAsync(sourcePrefix, cancellationToken);
        if (sourceNames.Count == 0)
            throw new StorageBuddyException(StorageProblem.NotFound, "That folder is no longer in storage.");

        var copiedBlobs = new List<(string Path, ETag ETag)>();
        try
        {
            for (var index = 0; index < sourceNames.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourceName = sourceNames[index];
                var targetName = destinationPrefix + sourceName[sourcePrefix.Length..];
                var etag = await CopyBlobAsync(sourceName, targetName, cancellationToken);
                copiedBlobs.Add((targetName, etag));
                progress?.Report(new StorageTransferProgress(newName, index + 1, sourceNames.Count));
            }
        }
        catch (Exception copyProblem) when (copyProblem is StorageBuddyException or OperationCanceledException)
        {
            StorageBuddyException? rollbackProblem = null;
            if (copiedBlobs.Count > 0)
            {
                foreach (var copied in copiedBlobs)
                {
                    try
                    {
                        await DeleteBlobAsync(copied.Path, copied.ETag, CancellationToken.None);
                    }
                    catch (StorageBuddyException exception)
                    {
                        rollbackProblem ??= exception;
                    }
                }
            }

            if (rollbackProblem is null) throw;
            throw new StorageBuddyException(
                StorageProblem.Unavailable,
                "The rename stopped, and some copied files could not be cleaned up. Refresh the folder before trying again.",
                new AggregateException(copyProblem, rollbackProblem));
        }

        foreach (var sourceName in sourceNames)
            await DeleteBlobAsync(sourceName, cancellationToken);
    }

    public async Task DeleteAsync(
        StorageEntry entry,
        IProgress<StorageTransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!entry.IsFolder)
        {
            await DeleteBlobAsync(BlobPath.NormalizePrefix(entry.Path), cancellationToken);
            progress?.Report(new StorageTransferProgress(entry.Name, 1, 1));
            return;
        }

        var names = await BlobNamesAsync(BlobPath.PrefixOf(entry.Path), cancellationToken);
        for (var index = 0; index < names.Count; index++)
        {
            await DeleteBlobAsync(names[index], cancellationToken);
            progress?.Report(new StorageTransferProgress(entry.Name, index + 1, names.Count));
        }
    }

    private async Task MoveBlobAsync(string sourceName, string destinationName, CancellationToken cancellationToken)
    {
        await CopyBlobAsync(sourceName, destinationName, cancellationToken);
        await DeleteBlobAsync(sourceName, cancellationToken);
    }

    private async Task<ETag> CopyBlobAsync(string sourceName, string destinationName, CancellationToken cancellationToken)
    {
        try
        {
            var source = _container.GetBlobClient(sourceName);
            var destination = _container.GetBlobClient(destinationName);
            var operation = await destination.StartCopyFromUriAsync(source.Uri, new BlobCopyFromUriOptions
            {
                DestinationConditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
            }, cancellationToken);
            await operation.WaitForCompletionAsync(cancellationToken);
            return (await destination.GetPropertiesAsync(cancellationToken: cancellationToken)).Value.ETag;
        }
        catch (RequestFailedException ex)
        {
            throw Map(ex);
        }
    }

    private async Task DeleteBlobAsync(string path, CancellationToken cancellationToken) =>
        await DeleteBlobAsync(path, null, cancellationToken);

    private async Task DeleteBlobAsync(string path, ETag? expected, CancellationToken cancellationToken)
    {
        try
        {
            var conditions = expected is { } etag ? new BlobRequestConditions { IfMatch = etag } : null;
            await _container.GetBlobClient(path).DeleteIfExistsAsync(
                DeleteSnapshotsOption.IncludeSnapshots,
                conditions,
                cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex)
        {
            throw Map(ex);
        }
    }

    private async Task<IReadOnlyList<string>> BlobNamesAsync(string prefix, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        try
        {
            await foreach (var blob in _container.GetBlobsAsync(prefix: prefix, cancellationToken: cancellationToken))
                names.Add(blob.Name);
            return names;
        }
        catch (RequestFailedException ex)
        {
            throw Map(ex);
        }
    }

    private static IProgress<long>? BytesProgress(
        IProgress<StorageTransferProgress>? progress,
        string name,
        long total) =>
        progress is null
            ? null
            : new Progress<long>(completed => progress.Report(new StorageTransferProgress(name, completed, total)));

    private static StorageBuddyException Map(RequestFailedException exception) =>
        exception.Status switch
        {
            401 or 403 => new StorageBuddyException(
                StorageProblem.AccessDenied,
                "StorageBuddy can't access this container. Check the signed-in account's Blob data permissions.",
                exception),
            404 => new StorageBuddyException(
                StorageProblem.NotFound,
                "That file or folder is no longer in storage. Refresh and try again.",
                exception),
            409 or 412 => new StorageBuddyException(
                StorageProblem.Conflict,
                "That name is already in use. Choose a different name.",
                exception),
            _ => new StorageBuddyException(
                StorageProblem.Unavailable,
                "StorageBuddy couldn't reach Azure Storage. Check your connection and try again.",
                exception)
        };
}
