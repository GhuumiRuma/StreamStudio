using System.Net;
using System.Text;
using System.Text.Json;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Platforms.YouTube;
using StreamStudio.Core.Security;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class YouTubeBroadcastTests
{
    [Fact]
    public async Task Lists_live_and_upcoming_broadcasts_across_pages()
    {
        var handler = new Handler();
        using var api = new YouTubeApi(new SecretMasker(null), TimeProvider.System, handler);
        var results = await api.BroadcastsAsync("access", CancellationToken.None);
        Assert.Equal(["live", "next", "upcoming"], results.Select(b => b.Id));
        Assert.True(results[0].IsLive);
        Assert.Equal("chat-live", results[0].ChatId);
        Assert.False(results[2].IsLive);
        Assert.Contains(handler.Requests, r => r.Uri.Query.Contains("pageToken=next-page", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Updating_title_preserves_other_mutable_snippet_fields()
    {
        var handler = new Handler();
        using var api = new YouTubeApi(new SecretMasker(null), TimeProvider.System, handler);
        await api.UpdateTitleAsync("access", "live", "New title", CancellationToken.None);
        var request = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        using var json = JsonDocument.Parse(request.Body);
        Assert.Equal("live", json.RootElement.GetProperty("id").GetString());
        var snippet = json.RootElement.GetProperty("snippet");
        Assert.Equal("New title", snippet.GetProperty("title").GetString());
        Assert.Equal("Description", snippet.GetProperty("description").GetString());
        Assert.Equal("20", snippet.GetProperty("categoryId").GetString());
        Assert.Equal("games", snippet.GetProperty("tags")[0].GetString());
        Assert.Equal("en", snippet.GetProperty("defaultLanguage").GetString());
    }

    [Fact]
    public async Task Chat_respects_poll_interval_and_maps_messages_and_removals()
    {
        var handler = new Handler();
        using var api = new YouTubeApi(new SecretMasker(null), TimeProvider.System, handler);
        var result = await api.ChatAsync("access", "chat-live", "old-page", CancellationToken.None);
        Assert.Equal("next", result.NextPage);
        Assert.Equal(TimeSpan.FromSeconds(30), result.Delay);
        var message = Assert.Single(result.Messages);
        Assert.Equal("Hello", message.PlainText);
        Assert.Equal(ChatPlatform.YouTube, message.Platform);
        Assert.Equal("channel-1", message.UserLogin);
        Assert.Contains("moderator", message.Badges);
        Assert.Equal(["deleted", "removed-live"], result.Deletions.Select(d => d.MessageId));
        Assert.Contains(handler.Requests, r => r.Uri.Query.Contains("pageToken=old-page", StringComparison.Ordinal));
    }

    private sealed class Handler : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, Uri Uri, string Body)> Requests = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, uri, body));
            if (uri.AbsolutePath.EndsWith("/liveBroadcasts", StringComparison.Ordinal))
            {
                if (uri.Query.Contains("pageToken=next-page", StringComparison.Ordinal))
                    return Reply("""{"items":[{"id":"next","snippet":{"title":"Second"}}]}""");
                if (uri.Query.Contains("broadcastStatus=active", StringComparison.Ordinal))
                    return Reply("""{"items":[{"id":"live","snippet":{"title":"Live","liveChatId":"chat-live"}}],"nextPageToken":"next-page"}""");
                return Reply("""{"items":[{"id":"upcoming","snippet":{"title":"Soon"}}]}""");
            }
            if (uri.AbsolutePath.EndsWith("/videos", StringComparison.Ordinal))
                return request.Method == HttpMethod.Put ? Reply("{}")
                    : Reply("""{"items":[{"id":"live","snippet":{"title":"Old","description":"Description","categoryId":"20","tags":["games"],"defaultLanguage":"en"},"liveStreamingDetails":{"concurrentViewers":"12"}}]}""");
            if (uri.AbsolutePath.EndsWith("/liveChat/messages", StringComparison.Ordinal))
                return Reply("""{"nextPageToken":"next","pollingIntervalMillis":5000,"items":[{"id":"message","snippet":{"type":"textMessageEvent","authorChannelId":"channel-1","displayMessage":"Hello","publishedAt":"2026-01-01T00:00:00Z"},"authorDetails":{"displayName":"Viewer","isChatModerator":true}},{"id":"deleted","snippet":{"type":"tombstone"}},{"id":"event","snippet":{"type":"messageDeletedEvent","messageDeletedDetails":{"deletedMessageId":"removed-live"}}}]}""");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Reply(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
    }
}
