using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Platforms.Twitch;

namespace StreamStudio.Core.Tests.Platforms;

public sealed class TwitchRewardsApiTests
{
    private const string RewardJson = """{"data":[{"id":"reward-1","title":"Bell","cost":100,"is_enabled":false,"is_paused":false,"should_redemptions_skip_request_queue":false,"global_cooldown_setting":{"is_enabled":true,"global_cooldown_seconds":60}}]}""";
    private static readonly TwitchSession Session = new("client", "42", "streamer", "access", "refresh");

    [Fact]
    public async Task Creating_a_reward_starts_disabled_and_keeps_redemptions_pending()
    {
        var handler = new CaptureHandler(RewardJson);
        using var api = Api(handler);
        var reply = await api.CreateRewardAsync(Session, new TwitchRewardDetails("Bell", 100, 60), CancellationToken.None);

        Assert.True(reply.Ok);
        Assert.Equal(new TwitchReward("reward-1", "Bell", 100, false, false, 60, false), reply.Value);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("/helix/channel_points/custom_rewards?broadcaster_id=42", handler.Path);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.False(body.RootElement.GetProperty("is_enabled").GetBoolean());
        Assert.False(body.RootElement.GetProperty("should_redemptions_skip_request_queue").GetBoolean());
        Assert.Equal(60, body.RootElement.GetProperty("global_cooldown_seconds").GetInt32());
        Assert.Equal("Bearer access", handler.Authorization);
        Assert.Equal("client", handler.ClientId);
    }

    [Fact]
    public async Task Listing_and_deleting_use_manageable_rewards_and_escape_ids()
    {
        var handler = new CaptureHandler(RewardJson);
        using var api = Api(handler);
        var rewards = await api.GetManageableRewardsAsync(Session, CancellationToken.None);
        Assert.True(rewards.Ok);
        Assert.Single(rewards.Value!.Items);
        Assert.Equal("/helix/channel_points/custom_rewards?broadcaster_id=42&only_manageable_rewards=true", handler.Path);

        var deleted = await api.DeleteRewardAsync(Session, "a/b", CancellationToken.None);
        Assert.True(deleted.Ok);
        Assert.Equal(HttpMethod.Delete, handler.Method);
        Assert.Equal("/helix/channel_points/custom_rewards?broadcaster_id=42&id=a%2Fb", handler.Path);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task Editing_and_pausing_use_the_correct_reward_and_request_body()
    {
        var handler = new CaptureHandler(RewardJson);
        using var api = Api(handler);
        var updated = await api.UpdateRewardAsync(Session, "reward-1", new TwitchRewardDetails("Bell", 200, null), CancellationToken.None);
        Assert.True(updated.Ok);
        Assert.Equal(HttpMethod.Patch, handler.Method);
        Assert.Equal("/helix/channel_points/custom_rewards?broadcaster_id=42&id=reward-1", handler.Path);
        using (var body = JsonDocument.Parse(handler.Body!))
        {
            Assert.Equal(200, body.RootElement.GetProperty("cost").GetInt32());
            Assert.False(body.RootElement.GetProperty("is_global_cooldown_enabled").GetBoolean());
            Assert.False(body.RootElement.TryGetProperty("global_cooldown_seconds", out _));
        }

        handler.Response = RewardJson.Replace("\"is_enabled\":false", "\"is_enabled\":true", StringComparison.Ordinal)
            .Replace("\"is_paused\":false", "\"is_paused\":true", StringComparison.Ordinal);
        var paused = await api.SetRewardAvailabilityAsync(Session, "reward-1", true, true, CancellationToken.None);
        Assert.True(paused.Ok);
        using var pausedBody = JsonDocument.Parse(handler.Body!);
        Assert.True(pausedBody.RootElement.GetProperty("is_enabled").GetBoolean());
        Assert.True(pausedBody.RootElement.GetProperty("is_paused").GetBoolean());
    }

    [Fact]
    public async Task Malformed_reward_response_is_not_reported_as_success()
    {
        var handler = new CaptureHandler("""{"data":[{"id":"reward-1","title":"Bell"}]}""");
        using var api = Api(handler);
        var reply = await api.GetManageableRewardsAsync(Session, CancellationToken.None);
        Assert.Equal(TwitchReplyKind.Unexpected, reply.Kind);
    }

    [Theory]
    [InlineData("\"is_enabled\":false", "\"is_enabled\":true")]
    [InlineData("\"should_redemptions_skip_request_queue\":false", "\"should_redemptions_skip_request_queue\":true")]
    public async Task Creation_must_confirm_that_the_reward_is_disabled_and_pending(string original, string replacement)
    {
        var handler = new CaptureHandler(RewardJson.Replace(original, replacement, StringComparison.Ordinal));
        using var api = Api(handler);
        var reply = await api.CreateRewardAsync(Session, new TwitchRewardDetails("Bell", 100, null), CancellationToken.None);
        Assert.Equal(TwitchReplyKind.Unexpected, reply.Kind);
    }

    [Theory]
    [InlineData("""{"data":[{"id":"redemption","status":"FULFILLED","reward":{"id":"reward"}}]}""", true)]
    [InlineData("""{"data":[{"id":"wrong","status":"FULFILLED","reward":{"id":"reward"}}]}""", false)]
    [InlineData("""{"data":[{"id":"redemption","status":"UNFULFILLED","reward":{"id":"reward"}}]}""", false)]
    public async Task Fulfillment_requires_the_expected_redemption_and_status(string response, bool success)
    {
        var handler = new CaptureHandler(response);
        using var api = Api(handler);
        var result = await api.FulfillRedemptionAsync(Session, "reward", "redemption", CancellationToken.None);
        Assert.Equal(success, result.Ok);
        Assert.Equal("/helix/channel_points/custom_rewards/redemptions?broadcaster_id=42&reward_id=reward&id=redemption", handler.Path);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("FULFILLED", body.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Invalid_reward_details_never_send_a_request()
    {
        var handler = new CaptureHandler(RewardJson);
        using var api = Api(handler);
        await Assert.ThrowsAsync<ArgumentException>(() => api.CreateRewardAsync(Session, new TwitchRewardDetails("", 100, null), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.CreateRewardAsync(Session, new TwitchRewardDetails("Bell", 0, null), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => api.CreateRewardAsync(Session, new TwitchRewardDetails("Bell", 100, 59), CancellationToken.None));
        Assert.Null(handler.Method);
    }

    [Theory]
    [InlineData("""{"data":[]}""", false)]
    [InlineData("""{"data":[{"id":"redemption"}]}""", true)]
    public async Task Pending_check_reads_the_unfulfilled_request_queue(string response, bool any)
    {
        var handler = new CaptureHandler(response);
        using var api = Api(handler);
        var result = await api.HasUnfulfilledRedemptionsAsync(Session, "reward", CancellationToken.None);
        Assert.True(result.Ok);
        Assert.Equal(any, result.Value!.Any);
        Assert.Equal("/helix/channel_points/custom_rewards/redemptions?broadcaster_id=42&reward_id=reward&status=UNFULFILLED&first=1", handler.Path);
    }

    [Fact]
    public async Task Resuming_keeps_requests_pending_and_requires_twitch_to_confirm_it()
    {
        var handler = new CaptureHandler(RewardJson.Replace("\"is_enabled\":false", "\"is_enabled\":true", StringComparison.Ordinal));
        using var api = Api(handler);
        Assert.True((await api.SetRewardAvailabilityAsync(Session, "reward-1", true, false, CancellationToken.None)).Ok);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.False(body.RootElement.GetProperty("should_redemptions_skip_request_queue").GetBoolean());
        handler.Response = handler.Response.Replace("\"should_redemptions_skip_request_queue\":false", "\"should_redemptions_skip_request_queue\":true", StringComparison.Ordinal);
        Assert.False((await api.SetRewardAvailabilityAsync(Session, "reward-1", true, false, CancellationToken.None)).Ok);
    }

    private static TwitchApi Api(HttpMessageHandler handler) => new(new TwitchApiOptions(), NullLogger<TwitchApi>.Instance, handler);

    private sealed class CaptureHandler(string response) : HttpMessageHandler
    {
        public string Response { get; set; } = response;
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public string? Body { get; private set; }
        public string? Authorization { get; private set; }
        public string? ClientId { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri!.PathAndQuery;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Authorization = request.Headers.Authorization?.ToString();
            ClientId = request.Headers.GetValues("Client-Id").Single();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Response, Encoding.UTF8, "application/json") };
        }
    }
}
