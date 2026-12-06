using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Platforms.YouTube;
using StreamStudio.Core.Security;
using StreamStudio.Core.Tests.Obs;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class YouTubeChatTests
{
    [Fact]
    public async Task Chat_connects_for_selected_broadcast_and_clears_on_stop()
    {
        var handler = new Handler();
        using var api = new YouTubeApi(new SecretMasker(null), TimeProvider.System, handler);
        using var account = new YouTubeAccount(api, new TestSecrets(), new SecretMasker(null), TimeProvider.System);
        var address = account.BeginConnect("client", "secret", new Uri("http://127.0.0.1:17645/auth/youtube/callback"))!;
        var state = Uri.UnescapeDataString(address.Query.TrimStart('?').Split('&')
            .Single(s => s.StartsWith("state=", StringComparison.Ordinal))[6..]);
        Assert.True(await account.CompleteConnectAsync(state, "code"));
        await account.SelectBroadcastAsync("broadcast");
        await using var source = new YouTubeChatSource(account, NullLogger<YouTubeChatSource>.Instance);
        var received = new TaskCompletionSource<ChatMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var removed = new TaskCompletionSource<ChatDeletion>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.MessageReceived += (_, message) => received.TrySetResult(message);
        source.MessageDeleted += (_, deletion) => removed.TrySetResult(deletion);
        source.SetWanted(true);
        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Hello", message.PlainText);
        Assert.Equal("viewer-id", message.UserLogin);
        Assert.Equal("Viewer", message.DisplayName);
        Assert.Equal(ChatConnectionState.Connected, source.Status.State);
        source.SetWanted(false);
        Assert.True((await removed.Task.WaitAsync(TimeSpan.FromSeconds(5))).All);
        Assert.Equal(ChatConnectionState.Off, source.Status.State);
    }

    private sealed class Handler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path switch
            {
                "/token" => """{"access_token":"access","refresh_token":"refresh","expires_in":3600}""",
                "/youtube/v3/channels" => """{"items":[{"snippet":{"title":"Channel"}}]}""",
                "/youtube/v3/liveBroadcasts" => """{"items":[{"id":"broadcast","snippet":{"title":"Live","liveChatId":"chat"}}]}""",
                "/youtube/v3/liveChat/messages" => """{"nextPageToken":"next","pollingIntervalMillis":30000,"items":[{"id":"message","snippet":{"type":"textMessageEvent","authorChannelId":"viewer-id","displayMessage":"Hello","publishedAt":"2026-01-01T00:00:00Z"},"authorDetails":{"displayName":"Viewer"}}]}""",
                _ => throw new InvalidOperationException(path),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
