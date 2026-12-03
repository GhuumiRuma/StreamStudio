using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.CloudLibrary;

/// <summary>A refusal or failure from the cloud library, in plain words. It never carries a token or a signed address.</summary>
public sealed class CloudLibraryException(CloudProblemKind kind, string message) : Exception(message)
{
    public CloudProblemKind Kind { get; } = kind;
}

/// <summary>Gets a Microsoft sign-in token for the library, asking the person to sign in when needed. The token is only
/// ever held in memory and sent to the library service; it never goes to the editor or to the storage address.</summary>
public interface ICloudTokenProvider
{
    Task<string> GetTokenAsync(CancellationToken cancellationToken);
}

/// <summary>The calls the upload and download code makes to the library service. The real one is <see cref="CloudLibraryClient"/>.</summary>
public interface ICloudLibraryApi
{
    Task<CloudLibraryListing> ListAsync(CancellationToken cancellationToken);

    Task<StartUploadResponse> StartUploadAsync(StartUploadRequest request, CancellationToken cancellationToken);

    Task<TransferGrant> RefreshUploadGrantAsync(string assetId, CancellationToken cancellationToken);

    Task<CloudAsset> CompleteUploadAsync(string assetId, CancellationToken cancellationToken);

    Task<TransferGrant> DownloadGrantAsync(string assetId, CancellationToken cancellationToken);

    Task DeleteAsync(string assetId, CancellationToken cancellationToken);
}

/// <summary>Writes blocks to one signed address. The real one talks to Azure; tests use a fake.</summary>
public interface IBlockTransport
{
    /// <summary>Blocks already sent and not yet committed, by ID, with their sizes.</summary>
    Task<IReadOnlyDictionary<string, long>> StagedAsync(Uri address, CancellationToken cancellationToken);

    Task StageAsync(Uri address, string blockId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    Task CommitAsync(Uri address, IReadOnlyList<string> blockIds, string mimeType, CancellationToken cancellationToken);
}
