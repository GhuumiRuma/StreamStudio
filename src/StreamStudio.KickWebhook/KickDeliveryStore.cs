using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

namespace StreamStudio.KickWebhook;

internal sealed class KickDeliveryStore(BlobContainerClient container) : IKickDeliveryStore
{
    internal const string ContainerName = "streamstudio-kick-deliveries";

    public async Task<IKickDeliveryLease?> AcquireAsync(string id, CancellationToken cancellationToken)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant();
        var blob = container.GetBlobClient(name);
        try
        {
            await blob.UploadAsync(BinaryData.FromString("pending"), new BlobUploadOptions
            {
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
            }, cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            // Another invocation already created the receipt.
        }

        var lease = blob.GetBlobLeaseClient(Guid.NewGuid().ToString());
        try
        {
            await lease.AcquireAsync(TimeSpan.FromSeconds(60), cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            return null;
        }

        var handedOff = false;
        try
        {
            var contents = await blob.DownloadContentAsync(cancellationToken);
            var state = contents.Value.Content.ToString();
            if (state is not ("pending" or "sent"))
                throw new InvalidDataException("The delivery receipt has an invalid state.");
            handedOff = true;
            return new Receipt(blob, lease, state == "sent");
        }
        finally
        {
            if (!handedOff) await lease.ReleaseAsync(cancellationToken: CancellationToken.None);
        }
    }

    private sealed class Receipt(BlobClient blob, BlobLeaseClient lease, bool sent) : IKickDeliveryLease
    {
        public bool Sent { get; } = sent;

        public async Task MarkSentAsync(CancellationToken cancellationToken)
        {
            await blob.UploadAsync(BinaryData.FromString("sent"), new BlobUploadOptions
            {
                Conditions = new BlobRequestConditions { LeaseId = lease.LeaseId }
            }, cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await lease.ReleaseAsync(cancellationToken: timeout.Token);
        }
    }
}
