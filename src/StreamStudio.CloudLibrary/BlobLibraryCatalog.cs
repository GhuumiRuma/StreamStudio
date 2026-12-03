using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using System.Text.Json;

namespace StreamStudio.CloudLibrary;

internal sealed class BlobLibraryCatalog(BlobContainerClient container) : ILibraryCatalog
{
    internal const string BlobName = "catalog/library.json";
    private const int Attempts = 8;

    public async Task<IReadOnlyList<CloudAsset>> ReadAsync(CancellationToken cancellationToken) =>
        (await LoadAsync(cancellationToken)).Assets;

    public async Task<T> UpdateAsync<T>(Func<List<CloudAsset>, T> change, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            var (assets, etag) = await LoadAsync(cancellationToken);
            var edited = assets.ToList();
            var result = change(edited);
            if (edited.SequenceEqual(assets)) return result;

            try
            {
                await container.GetBlobClient(BlobName).UploadAsync(
                    BinaryData.FromBytes(JsonSerializer.SerializeToUtf8Bytes(edited, CloudLibraryJson.Options)),
                    new BlobUploadOptions
                    {
                        Conditions = etag is null
                            ? new BlobRequestConditions { IfNoneMatch = ETag.All }
                            : new BlobRequestConditions { IfMatch = etag.Value }
                    }, cancellationToken);
                return result;
            }
            catch (RequestFailedException ex) when (ex.Status is 409 or 412)
            {
                // Someone saved first: read again and redo the change.
            }
        }

        throw new LibraryException(CloudProblemKind.Busy, "The library is busy. Try again in a moment.");
    }

    private async Task<(IReadOnlyList<CloudAsset> Assets, ETag? ETag)> LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var download = await container.GetBlobClient(BlobName).DownloadContentAsync(cancellationToken);
            var assets = JsonSerializer.Deserialize<List<CloudAsset>>(download.Value.Content.ToMemory().Span, CloudLibraryJson.Options)
                ?? throw new InvalidDataException("The library list is empty.");
            return (assets, download.Value.Details.ETag);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return ([], null);
        }
    }
}
