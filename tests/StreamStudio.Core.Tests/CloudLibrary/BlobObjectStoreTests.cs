using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using StreamStudio.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class BlobObjectStoreTests
{
    [Fact]
    public async Task The_upload_address_can_list_the_blocks_already_sent()
    {
        var service = new KeyService();
        var store = new BlobObjectStore(service, service.GetBlobContainerClient("creator-library"), TimeProvider.System);

        var url = await store.WriteUrlAsync("assets/a/v1", DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);

        // The app asks which blocks already arrived (Get Block List, which needs read) before it sends any (which needs write).
        var permissions = new BlobUriBuilder(new Uri(url)).Sas.Permissions;
        Assert.Contains('r', permissions);
        Assert.Contains('w', permissions);
    }

    /// <summary>Hands out a made-up signing key, so an address can be signed without reaching Azure.</summary>
    private sealed class KeyService() : BlobServiceClient(new Uri("https://account.blob.core.windows.net"))
    {
        public override Task<Response<UserDelegationKey>> GetUserDelegationKeyAsync(DateTimeOffset? startsOn, DateTimeOffset expiresOn,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Response.FromValue(BlobsModelFactory.UserDelegationKey(
                Guid.Empty.ToString(), Guid.Empty.ToString(), startsOn ?? DateTimeOffset.UtcNow, expiresOn, "b", "2025-01-05",
                Convert.ToBase64String(new byte[32])), null!));
    }
}
