using System.Net;
using System.Text;
using System.Text.Json;
using StreamStudio.Core.Relay;

namespace StreamStudio.Core.Tests.Relay;

/// <summary>
/// How Stream Studio tells the running relay who may send to it: through MediaMTX's control port on this PC, so a new
/// address for her other PC applies even when MediaMTX misses its rewritten settings file.
/// </summary>
public sealed class MediaMtxApiTests : IDisposable
{
    private const int ApiPort = 19996;
    private static readonly MediaMtxRuntimeSecrets Secrets = new("publish-synthetic", "reader-synthetic", "api-synthetic");
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-mediamtx-api-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task SetUsers_SendsOnlyWhoMaySendAndRead_ToTheControlPortOnThisPc()
    {
        var config = MediaMtxConfig.Create(new MediaMtxIngestOptions(19350, OnHomeNetwork: true, [IPAddress.Parse("192.168.1.30")]), _root, ApiPort, Secrets);
        var handler = new RecordingHandler(HttpStatusCode.OK);
        using var http = new HttpClient(handler);

        await new MediaMtxApi(http).SetUsersAsync(config, Secrets.ApiPassword, TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal($"http://127.0.0.1:{ApiPort}/v3/config/global/patch", request.Url);
        Assert.Equal("Basic", request.Scheme);
        Assert.Equal(Convert.ToBase64String(Encoding.ASCII.GetBytes("studio:" + Secrets.ApiPassword)), request.Credentials);
        Assert.Equal("application/json", request.MediaType);

        // Only the list changes; everything else MediaMTX runs with stays as it is, and the list is the file's.
        using var body = JsonDocument.Parse(request.Body);
        var change = Assert.Single(body.RootElement.EnumerateObject());
        Assert.Equal("authInternalUsers", change.Name);
        using var file = JsonDocument.Parse(File.ReadAllText(config.ConfigPath));
        Assert.Equal(file.RootElement.GetProperty("authInternalUsers").GetRawText(), change.Value.GetRawText());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task SetUsers_AListTheRelayRefuses_IsAnError_SoItsSentAgain(HttpStatusCode status)
    {
        var config = MediaMtxConfig.Create(new MediaMtxIngestOptions(19350, OnHomeNetwork: true, []), _root, ApiPort, Secrets);
        using var http = new HttpClient(new RecordingHandler(status));

        await Assert.ThrowsAsync<HttpRequestException>(() => new MediaMtxApi(http).SetUsersAsync(config, Secrets.ApiPassword, TestContext.Current.CancellationToken));
    }

    private sealed record RecordedRequest(HttpMethod Method, string? Url, string? Scheme, string? Credentials, string? MediaType, string Body);

    /// <summary>Answers every request with <paramref name="status"/>, and notes what was asked.</summary>
    private sealed class RecordingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Requests)
            {
                Requests.Add(new RecordedRequest(request.Method, request.RequestUri?.ToString(), request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter, request.Content?.Headers.ContentType?.MediaType, body));
            }

            return new HttpResponseMessage(status) { Content = new StringContent("{}") };
        }
    }
}
