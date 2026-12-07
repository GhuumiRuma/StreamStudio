using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.CloudLibrary;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class MsalCloudTokenCacheTests
{
    [Fact]
    public void A_saved_cache_round_trips_for_the_same_cloud_app()
    {
        var secrets = new TestSecrets();
        var first = new MsalCloudTokenCache(secrets, NullLogger<MsalCloudSignIn>.Instance);
        byte[] bytes = [1, 2, 3, 4, 5];
        first.Write("tenant|client", bytes);

        var restored = new MsalCloudTokenCache(secrets, NullLogger<MsalCloudSignIn>.Instance);
        Assert.Equal(bytes, restored.Read("tenant|client"));
        Assert.True(secrets.Has(MsalCloudTokenCache.SecretName));
    }

    [Fact]
    public void A_cache_for_different_cloud_details_is_removed()
    {
        var secrets = new TestSecrets();
        var cache = new MsalCloudTokenCache(secrets, NullLogger<MsalCloudSignIn>.Instance);
        cache.Write("old-tenant|old-client", [1]);

        Assert.Null(cache.Read("new-tenant|new-client"));
        Assert.False(secrets.Has(MsalCloudTokenCache.SecretName));
    }

    [Fact]
    public void A_damaged_cache_is_removed_instead_of_being_used()
    {
        var secrets = new TestSecrets();
        secrets.Set(MsalCloudTokenCache.SecretName, "not JSON");
        var cache = new MsalCloudTokenCache(secrets, NullLogger<MsalCloudSignIn>.Instance);

        Assert.Null(cache.Read("tenant|client"));
        Assert.False(secrets.Has(MsalCloudTokenCache.SecretName));
    }

    [Fact]
    public void Clearing_the_sign_in_removes_its_saved_cache()
    {
        var secrets = new TestSecrets();
        var cache = new MsalCloudTokenCache(secrets, NullLogger<MsalCloudSignIn>.Instance);
        cache.Write("tenant|client", [1]);

        cache.Clear();

        Assert.False(secrets.Has(MsalCloudTokenCache.SecretName));
    }
}
