using System.Security.Cryptography;
using System.Text;
using Azure.Storage.Blobs;
using StreamStudio.KickWebhook;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class KickDeliveryStorageTests
{
    [Fact]
    public async Task Independent_instances_share_the_receipt_and_lease()
    {
        var connection = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_KICK_STORAGE");
        Assert.SkipWhen(string.IsNullOrEmpty(connection), "Requires the dedicated Kick receipt container.");
        var container = new BlobContainerClient(connection, KickDeliveryStore.ContainerName);
        var id = "test-" + Guid.NewGuid().ToString("N");
        var blob = container.GetBlobClient(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant());
        var first = new KickDeliveryStore(container);
        var second = new KickDeliveryStore(container);
        try
        {
            await using (var lease = await first.AcquireAsync(id, CancellationToken.None))
            {
                Assert.NotNull(lease);
                Assert.False(lease.Sent);
                Assert.Null(await second.AcquireAsync(id, CancellationToken.None));
                await lease.MarkSentAsync(CancellationToken.None);
            }

            await using var completed = await second.AcquireAsync(id, CancellationToken.None);
            Assert.NotNull(completed);
            Assert.True(completed.Sent);
        }
        finally
        {
            await blob.DeleteIfExistsAsync();
        }
    }
}
