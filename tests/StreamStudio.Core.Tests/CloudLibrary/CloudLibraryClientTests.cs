using System.Net;
using System.Text;
using StreamStudio.Core.CloudLibrary;

namespace StreamStudio.Core.Tests.CloudLibrary;

public sealed class CloudLibraryClientTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rejected_token_is_refreshed_and_the_request_is_retried_once(bool quiet)
    {
        var tokens = new Tokens();
        var handler = new Handler(rejections: 1);
        using var http = new HttpClient(handler) { BaseAddress = new("https://library.example.test/") };
        var client = new CloudLibraryClient(http, tokens);

        var listing = quiet
            ? await client.ListQuietlyAsync(CancellationToken.None)
            : await client.ListAsync(CancellationToken.None);

        Assert.Empty(listing.Assets);
        Assert.Equal(["old-token", "fresh-token"], handler.Tokens);
        Assert.True(tokens.ForceRefresh);
    }

    [Fact]
    public async Task A_token_is_refreshed_only_once_after_repeated_rejections()
    {
        var tokens = new Tokens();
        var handler = new Handler(rejections: 2);
        using var http = new HttpClient(handler) { BaseAddress = new("https://library.example.test/") };
        var client = new CloudLibraryClient(http, tokens);

        var problem = await Assert.ThrowsAsync<CloudLibraryException>(
            () => client.ListAsync(CancellationToken.None));

        Assert.Equal(StreamStudio.CloudLibrary.CloudProblemKind.SignInRequired, problem.Kind);
        Assert.Equal(2, handler.Tokens.Count);
        Assert.Equal(1, tokens.ForceRefreshCount);
    }

    private sealed class Tokens : ICloudTokenProvider
    {
        public bool ForceRefresh { get; private set; }
        public int ForceRefreshCount { get; private set; }

        public Task<string> GetTokenAsync(CancellationToken cancellationToken) => Task.FromResult("old-token");

        public Task<string> GetTokenAsync(CancellationToken cancellationToken, bool forceRefresh)
        {
            ForceRefresh = forceRefresh;
            if (forceRefresh) ForceRefreshCount++;
            return Task.FromResult(forceRefresh ? "fresh-token" : "old-token");
        }

        public Task<string?> GetTokenQuietlyAsync(CancellationToken cancellationToken) => Task.FromResult<string?>("old-token");

        public Task<string?> GetTokenQuietlyAsync(CancellationToken cancellationToken, bool forceRefresh)
        {
            ForceRefresh = forceRefresh;
            if (forceRefresh) ForceRefreshCount++;
            return Task.FromResult<string?>(forceRefresh ? "fresh-token" : "old-token");
        }
    }

    private sealed class Handler(int rejections) : HttpMessageHandler
    {
        private int _calls;
        public List<string> Tokens { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(["reels"], request.Headers.GetValues(StreamStudio.CloudLibrary.CloudLibraryCapabilities.HeaderName));
            Tokens.Add(request.Headers.Authorization!.Parameter!);
            if (_calls++ < rejections)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("", Encoding.UTF8, "application/json"),
                });

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"assets":[],"usedBytes":0,"limitBytes":1}""", Encoding.UTF8, "application/json"),
            });
        }
    }
}
