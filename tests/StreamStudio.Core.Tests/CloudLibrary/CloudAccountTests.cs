using System.Text.Json;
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

    [Fact]
    public void A_setup_code_connects_all_three_details_with_one_paste()
    {
        var expected = Good();

        var good = CloudAccount.TryFromSetupText("Paste this:\n" + Code(expected), out var actual, out var problem);

        Assert.True(good);
        Assert.Null(problem);
        Assert.Equal(expected.TenantId, actual.TenantId);
        Assert.Equal(expected.ClientId, actual.ClientId);
        Assert.Equal(expected.ServiceAddress, actual.ServiceAddress);
    }

    [Fact]
    public void The_old_three_line_setup_output_still_works()
    {
        var expected = Good();
        var output = $"""
                     Paste these into Stream Studio > Cloud library:
                       Directory ID:    {expected.TenantId}
                       App ID:          {expected.ClientId}
                       Library address: {expected.ServiceAddress}
                     """;

        var good = CloudAccount.TryFromSetupText(output, out var actual, out var problem);

        Assert.True(good);
        Assert.Null(problem);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData("streamstudio-cloud-v1:not-base64!")]
    [InlineData("an address copied from somewhere else")]
    public void A_damaged_setup_code_is_refused(string text)
    {
        Assert.False(CloudAccount.TryFromSetupText(text, out _, out var problem));
        Assert.False(string.IsNullOrWhiteSpace(problem));
    }

    [Fact]
    public void A_setup_code_cannot_smuggle_in_an_unsafe_address()
    {
        var account = Good() with { ServiceAddress = "https://lib.azurewebsites.net/path?key=1" };

        var good = CloudAccount.TryFromSetupText(Code(account), out _, out var problem);

        Assert.False(good);
        Assert.NotNull(problem);
    }

    [Fact]
    public void A_copied_setup_code_reads_back_as_the_same_library()
    {
        var expected = Good() with { ClientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" };

        var code = expected.ToSetupCode();

        Assert.Equal(Code(expected), code);
        Assert.True(CloudAccount.TryFromSetupText(code, out var actual, out _));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(" https://lib.azurewebsites.net ", "https://lib.azurewebsites.net")]
    [InlineData("https://lib.azurewebsites.net/", "https://lib.azurewebsites.net/")]
    [InlineData("http://lib.azurewebsites.net", null)]
    [InlineData("https://lib.azurewebsites.net/?key=1", null)]
    [InlineData("https://lib.azurewebsites.net and more", null)]
    [InlineData("streamstudio-cloud-v1:abc", null)]
    public void Only_a_safe_address_on_its_own_counts_as_an_address(string text, string? expected) =>
        Assert.Equal(expected, CloudAccount.AddressOnly(text));

    private static string Code(CloudAccount account)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            tenantId = account.TenantId,
            clientId = account.ClientId,
            serviceAddress = account.ServiceAddress,
        });
        var base64 = Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return CloudAccount.SetupCodePrefix + base64;
    }
}
