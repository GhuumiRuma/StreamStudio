using StreamStudio.Core.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class CloudAccountTests
{
    private const string Id = "11111111-2222-3333-4444-555555555555";

    private static CloudAccount Good() => new() { TenantId = Id, ClientId = Id, ServiceAddress = "https://lib.azurewebsites.net" };

    [Fact]
    public void A_complete_account_has_no_problem() => Assert.Null(CloudAccount.Problem(Good()));

    [Theory]
    [InlineData("http://lib.azurewebsites.net")]
    [InlineData("https://user:pw@lib.azurewebsites.net")]
    [InlineData("https://lib.azurewebsites.net/?key=1")]
    [InlineData("lib.azurewebsites.net")]
    public void An_unsafe_address_is_refused(string address) =>
        Assert.NotNull(CloudAccount.Problem(Good() with { ServiceAddress = address }));

    [Fact]
    public void Ids_must_be_guids()
    {
        Assert.NotNull(CloudAccount.Problem(Good() with { TenantId = "contoso" }));
        Assert.NotNull(CloudAccount.Problem(Good() with { ClientId = "" }));
    }

    [Fact]
    public void The_service_address_always_ends_with_a_slash() =>
        Assert.EndsWith("/", Good().ServiceUri.AbsoluteUri);
}
