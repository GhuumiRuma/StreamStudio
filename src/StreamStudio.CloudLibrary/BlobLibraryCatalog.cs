using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamStudio.CloudLibrary;

internal sealed partial class BlobLibraryCatalog(BlobContainerClient container) : ILibraryCatalog
{
    internal const string BlobName = "catalog/library.json";
    internal const string ReelForgePrefix = "reelforge/uploads/";
    private const int Attempts = 8;

    public async Task<IReadOnlyList<CloudAsset>> ReadAsync(CancellationToken cancellationToken) =>
        (await LoadAsync(cancellationToken)).Assets;

    public async Task<string> ReadOnlyBlobNameAsync(string assetId, CancellationToken cancellationToken)
    {
        await foreach (var blob in container.GetBlobsAsync(prefix: ReelForgePrefix, cancellationToken: cancellationToken))
        {
            if (!blob.Name.EndsWith('/') && ExternalAssetId(blob.Name) == assetId) return blob.Name;
        }

        throw new LibraryException(CloudProblemKind.NotFound, "That file isn't in the library.");
    }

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
                    BinaryData.FromBytes(JsonSerializer.SerializeToUtf8Bytes(edited.Where(a => !a.ReadOnly), CloudLibraryJson.Options)),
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
        var (owned, etag) = await ReadCatalogAsync(cancellationToken);
        var assets = owned.ToList();
        // A flat listing follows every continuation page, including blobs in dated and nested folders.
        await foreach (var blob in container.GetBlobsAsync(prefix: ReelForgePrefix, cancellationToken: cancellationToken))
        {
            if (blob.Name.EndsWith('/')) continue;
            var name = UploadNamePattern().Replace(blob.Name[(blob.Name.LastIndexOf('/') + 1)..], "$1");
            var mime = blob.Properties.ContentType ?? "application/octet-stream";
            var kind = mime.Split('/')[0] switch
            {
                "video" => CloudAssetKind.Video,
                "audio" => CloudAssetKind.Audio,
                "image" => CloudAssetKind.Image,
                _ => CloudAssetKind.File
            };
            assets.Add(new CloudAsset
            {
                AssetId = ExternalAssetId(blob.Name),
                AssetVersion = 1,
                Kind = kind,
                Role = kind switch
                {
                    CloudAssetKind.Video => CloudAssetRole.Reel,
                    CloudAssetKind.Audio => CloudAssetRole.Sound,
                    CloudAssetKind.Image => CloudAssetRole.Artwork,
                    _ => CloudAssetRole.File
                },
                Name = name,
                MimeType = mime,
                Bytes = blob.Properties.ContentLength ?? throw new InvalidDataException("A ReelForge file has no size."),
                Sha256 = "",
                State = CloudAssetState.Committed,
                CreatedAt = blob.Properties.CreatedOn ?? blob.Properties.LastModified
                    ?? throw new InvalidDataException("A ReelForge file has no date."),
                ReadOnly = true
            });
        }

        return (assets, etag);
    }

    private static string ExternalAssetId(string blobName) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(blobName)));

    private async Task<(IReadOnlyList<CloudAsset> Assets, ETag? ETag)> ReadCatalogAsync(CancellationToken cancellationToken)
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

    [GeneratedRegex(@"^\d{14}-[a-z0-9]{1,6}-(.+)$")]
    private static partial Regex UploadNamePattern();
}
