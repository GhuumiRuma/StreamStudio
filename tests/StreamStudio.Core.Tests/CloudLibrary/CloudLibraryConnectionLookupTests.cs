using System.Net;
using System.Text;
using StreamStudio.CloudLibrary;
using StreamStudio.Core.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class CloudLibraryConnectionLookupTests
{
    private const string Tenant = "11111111-2222-3333-4444-555555555555";
    private const string Client = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

    [Fact]
    public async Task An_address_is_filled_in_from_the_library_without_sending_a_sign_in()
    {
        var handler = new Handler(HttpStatusCode.OK, $$"""{"version":1,"tenantId":"{{Tenant}}","clientId":"{{Client}}","later":"ignored"}""");

        var account = await new CloudLibraryConnectionLookup(handler).LookUpAsync(" https://lib.azurewebsites.net ", CancellationToken.None);

        Assert.Equal(new CloudAccount { TenantId = Tenant, ClientId = Client, ServiceAddress = "https://lib.azurewebsites.net" }, account);
        Assert.Equal("https://lib.azurewebsites.net/library/connection", handler.Request!.RequestUri!.AbsoluteUri);
        Assert.Null(handler.Request.Headers.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "", CloudProblemKind.NotReady)]
    [InlineData(HttpStatusCode.Found, "", CloudProblemKind.Unavailable)]
    [InlineData(HttpStatusCode.OK, "<html>not a library</html>", CloudProblemKind.Invalid)]
    [InlineData(HttpStatusCode.OK, """{"version":1,"tenantId":"contoso","clientId":"x"}""", CloudProblemKind.Invalid)]
    [InlineData(HttpStatusCode.OK, $$"""{"version":2,"tenantId":"{{Tenant}}","clientId":"{{Client}}"}""", CloudProblemKind.NotReady)]
    public async Task A_library_that_cannot_answer_is_explained_in_plain_words(HttpStatusCode status, string body, CloudProblemKind expected)
    {
        var lookup = new CloudLibraryConnectionLookup(new Handler(status, body));

        var problem = await Assert.ThrowsAsync<CloudLibraryException>(
            () => lookup.LookUpAsync("https://lib.azurewebsites.net", CancellationToken.None));

        Assert.Equal(expected, problem.Kind);
        Assert.Contains("setup code", problem.Message);
    }

    [Fact]
    public async Task An_oversized_answer_is_not_read()
    {
        var lookup = new CloudLibraryConnectionLookup(new Handler(HttpStatusCode.OK, new string(' ', 5000) + "{}"));

        var problem = await Assert.ThrowsAsync<CloudLibraryException>(
            () => lookup.LookUpAsync("https://lib.azurewebsites.net", CancellationToken.None));

        Assert.Equal(CloudProblemKind.Invalid, problem.Kind);
    }

    [Fact]
    public async Task An_unsafe_address_is_never_contacted()
    {
        var handler = new Handler(HttpStatusCode.OK, "{}");

        await Assert.ThrowsAsync<CloudLibraryException>(
            () => new CloudLibraryConnectionLookup(handler).LookUpAsync("http://lib.azurewebsites.net", CancellationToken.None));

        Assert.Null(handler.Request);
    }

    private sealed class Handler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
