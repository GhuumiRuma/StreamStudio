using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Azure.Storage.Sas;

namespace StreamStudio.CloudLibrary;

/// <summary>Writes and reads the private container with the Function's own managed identity. The only thing that leaves
/// is a signed address for one object that lasts an hour and is good for one job.</summary>
internal sealed class BlobObjectStore(BlobServiceClient service, BlobContainerClient container, TimeProvider clock) : IObjectStore
{
    private readonly SemaphoreSlim _keyGate = new(1, 1);
    private UserDelegationKey? _key;

    /// <summary>Read is included because the app first asks which blocks already arrived (Azure's Get Block List needs it),
    /// so a stopped upload carries on. Without it, storage refuses every upload before its first block.</summary>
    public Task<string> WriteUrlAsync(string blobName, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        SignAsync(blobName, expiresAt, BlobSasPermissions.Read | BlobSasPermissions.Create | BlobSasPermissions.Write, cancellationToken);

    public Task<string> ReadUrlAsync(string blobName, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        SignAsync(blobName, expiresAt, BlobSasPermissions.Read, cancellationToken);

    public async Task<long?> LengthAsync(string blobName, CancellationToken cancellationToken)
    {
        try
        {
            return (await container.GetBlobClient(blobName).GetPropertiesAsync(cancellationToken: cancellationToken)).Value.ContentLength;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public async Task SealAsync(string blobName, CancellationToken cancellationToken)
    {
        try
        {
            // An endless lease: a write address from the upload can no longer replace the bytes.
            await container.GetBlobClient(blobName).GetBlobLeaseClient().AcquireAsync(BlobLeaseClient.InfiniteLeaseDuration,
                cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 409)
        {
            // Already sealed by an earlier, interrupted complete.
        }
    }

    public async Task DeleteAsync(string blobName, CancellationToken cancellationToken)
    {
        var blob = container.GetBlobClient(blobName);
        try
        {
            await blob.GetBlobLeaseClient().BreakAsync(TimeSpan.Zero, cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status is 404 or 409)
        {
            // Nothing there, or no lease to break.
        }

        await blob.DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken);
    }

    private async Task<string> SignAsync(string blobName, DateTimeOffset expiresAt, BlobSasPermissions permissions,
        CancellationToken cancellationToken)
    {
        var key = await KeyAsync(expiresAt, cancellationToken);
        var builder = new BlobSasBuilder(permissions, expiresAt)
        {
            BlobContainerName = container.Name,
            BlobName = blobName,
            Resource = "b",
            StartsOn = clock.GetUtcNow().AddMinutes(-5),
            Protocol = SasProtocol.Https
        };
        return new BlobUriBuilder(container.GetBlobClient(blobName).Uri)
        {
            Sas = builder.ToSasQueryParameters(key, service.AccountName)
        }.ToUri().ToString();
    }

    private async Task<UserDelegationKey> KeyAsync(DateTimeOffset needUntil, CancellationToken cancellationToken)
    {
        await _keyGate.WaitAsync(cancellationToken);
        try
        {
            if (_key is null || _key.SignedExpiresOn < needUntil.AddMinutes(5))
            {
                var now = clock.GetUtcNow();
                _key = (await service.GetUserDelegationKeyAsync(now.AddMinutes(-5), now.AddHours(6), cancellationToken)).Value;
            }

            return _key;
        }
        finally
        {
            _keyGate.Release();
        }
    }
}
