using StreamStudio.StorageBuddy.Core;

namespace StreamStudio.StorageBuddy.Tests;

public sealed class StorageConnectionTests
{
    [Fact]
    public void Normalizes_a_complete_storage_connection()
    {
        var connection = new StorageConnection
        {
            TenantId = "11111111-2222-3333-4444-555555555555",
            ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
            ServiceAddress = " https://creator.blob.core.windows.net/ ",
            ContainerName = "creator-files"
        }.Normalize();

        Assert.Null(StorageConnection.Problem(connection));
        Assert.Equal("https://creator.blob.core.windows.net", connection.ServiceAddress);
        Assert.Equal(new Uri("https://creator.blob.core.windows.net/"), connection.ServiceUri);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("Uppercase")]
    [InlineData("two--hyphens")]
    [InlineData("-leading")]
    [InlineData("trailing-")]
    public void Rejects_invalid_blob_container_names(string name)
    {
        var connection = Valid() with { ContainerName = name };

        Assert.NotNull(StorageConnection.Problem(connection));
    }

    [Theory]
    [InlineData("http://creator.blob.core.windows.net")]
    [InlineData("https://user@creator.blob.core.windows.net")]
    [InlineData("https://creator.blob.core.windows.net/files")]
    [InlineData("https://creator.blob.core.windows.net?key=value")]
    [InlineData("https://creator.blob.core.windows.net/#section")]
    public void Rejects_addresses_that_are_not_plain_blob_endpoints(string address)
    {
        var connection = Valid() with { ServiceAddress = address };

        Assert.NotNull(StorageConnection.Problem(connection));
    }

    [Fact]
    public void Requires_microsoft_registration_ids()
    {
        Assert.NotNull(StorageConnection.Problem(Valid() with { TenantId = "tenant" }));
        Assert.NotNull(StorageConnection.Problem(Valid() with { ClientId = "client" }));
    }

    private static StorageConnection Valid() => new()
    {
        TenantId = "11111111-2222-3333-4444-555555555555",
        ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
        ServiceAddress = "https://creator.blob.core.windows.net",
        ContainerName = "creator-files"
    };
}
