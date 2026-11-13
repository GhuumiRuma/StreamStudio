using System.Text;
using System.Text.Json;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Platforms;

/// <summary>
/// Reading Twitch's EventSub messages (0.12.0), with payloads shaped like the examples in Twitch's docs
/// (dev.twitch.tv/docs/eventsub/handling-websocket-events and eventsub-subscription-types).
/// </summary>
public sealed class TwitchEventSubParserTests
{
    [Fact]
    public void A_welcome_gives_the_session_and_its_keepalive()
    {
        var frame = Parse("""
            {"metadata":{"message_id":"96a3f3b5-5dec-4eed-908e-e11ee657416c","message_type":"session_welcome","message_timestamp":"2023-07-19T14:56:51.634234626Z"},
             "payload":{"session":{"id":"AQoQILE98gtqShGmLD7AM6yJThAB","status":"connected","connected_at":"2023-07-19T14:56:51.616329898Z","keepalive_timeout_seconds":10,"reconnect_url":null}}}
            """);

        Assert.Equal(EventSubFrameKind.Welcome, frame!.Kind);
        Assert.Equal("96a3f3b5-5dec-4eed-908e-e11ee657416c", frame.MessageId);
        Assert.Equal("AQoQILE98gtqShGmLD7AM6yJThAB", frame.SessionId);
        Assert.Equal(10, frame.KeepaliveSeconds);
    }

    [Fact]
    public void Keepalives_reconnects_and_revocations_are_read()
    {
        var keepalive = Parse("""{"metadata":{"message_id":"84c1e79a-2a4b-4c13-ba0b-4312293e9308","message_type":"session_keepalive","message_timestamp":"2023-07-19T10:11:12.634234626Z"},"payload":{}}""");
        Assert.Equal(EventSubFrameKind.Keepalive, keepalive!.Kind);

        var reconnect = Parse("""
            {"metadata":{"message_id":"84c1e79a-2a4b-4c13-ba0b-4312293e9309","message_type":"session_reconnect","message_timestamp":"2022-11-18T09:10:11.634234626Z"},
             "payload":{"session":{"id":"AQoQexAWVYKSTIu4ec_2VAxyuhAB","status":"reconnecting","keepalive_timeout_seconds":null,"reconnect_url":"wss://eventsub.wss.twitch.tv?reconnect=AQoQexAWVYKSTIu4ec","connected_at":"2022-11-16T10:11:12.634234626Z"}}}
            """);
        Assert.Equal(EventSubFrameKind.Reconnect, reconnect!.Kind);
        Assert.Equal("wss://eventsub.wss.twitch.tv?reconnect=AQoQexAWVYKSTIu4ec", reconnect.ReconnectUrl);
        Assert.Null(reconnect.KeepaliveSeconds);

        var revocation = Parse("""
            {"metadata":{"message_id":"84c1e79a-2a4b-4c13-ba0b-4312293e9310","message_type":"revocation","message_timestamp":"2022-11-16T10:11:12.464757833Z","subscription_type":"channel.follow","subscription_version":"2"},
             "payload":{"subscription":{"id":"f1c2a387-161a-49f9-a165-0f21d7a4e1c4","status":"authorization_revoked","type":"channel.follow","version":"2","cost":0,"condition":{"broadcaster_user_id":"12826"},"transport":{"method":"websocket","session_id":"AQoQexAWVYKSTIu4ec_2VAxyuhAB"},"created_at":"2022-11-16T10:11:12.464757833Z"}}}
            """);
        Assert.Equal(EventSubFrameKind.Revocation, revocation!.Kind);
        Assert.Equal("channel.follow", revocation.SubscriptionType);
        Assert.Equal("authorization_revoked", revocation.RevokedBecause);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"payload":{}}""")]
    [InlineData("""{"metadata":{"message_type":"session_keepalive"}}""")]
    [InlineData("""{"metadata":{"message_id":"1","message_type":"session_welcome"},"payload":{"session":{}}}""")]
    [InlineData("""{"metadata":{"message_id":"1","message_type":"notification","subscription_type":"channel.follow"},"payload":{}}""")]
    [InlineData("""{"metadata":{"message_id":"1","message_type":"notification","subscription_type":"channel.follow"},"payload":{"event":null}}""")]
    [InlineData("""{"metadata":{"message_id":"1","message_type":"notification","subscription_type":"channel.follow"},"payload":{"event":"cool_user"}}""")]
    [InlineData("[]")]
    public void Messages_that_arent_what_Twitchs_docs_describe_are_skipped(string json) => Assert.Null(Parse(json));

    [Fact]
    public void A_message_type_Twitch_adds_later_is_ignored_safely()
    {
        var frame = Parse("""{"metadata":{"message_id":"1","message_type":"something_new"},"payload":{}}""");
        Assert.Equal(EventSubFrameKind.Other, frame!.Kind);
    }

    public static TheoryData<string?> PayloadsThatAreNotObjects => new()
    {
        (string?)null,
        "null",
        "[]",
        "[{\"event\":{}}]",
        "\"cool_user\"",
        "7",
        "true",
    };

    [Theory]
    [MemberData(nameof(PayloadsThatAreNotObjects))]
    public void A_notification_with_no_payload_object_is_skipped_not_thrown_on(string? payload) =>
        Assert.Null(Parse(Message("notification", payload)));

    [Theory]
    [MemberData(nameof(PayloadsThatAreNotObjects))]
    public void A_welcome_with_no_payload_object_is_skipped_not_thrown_on(string? payload) =>
        Assert.Null(Parse(Message("session_welcome", payload)));

    [Theory]
    [MemberData(nameof(PayloadsThatAreNotObjects))]
    public void Other_messages_with_no_payload_object_are_still_read_without_it(string? payload)
    {
        Assert.Equal(EventSubFrameKind.Keepalive, Parse(Message("session_keepalive", payload))!.Kind);
        Assert.Equal(EventSubFrameKind.Other, Parse(Message("something_new", payload))!.Kind);

        var reconnect = Parse(Message("session_reconnect", payload));
        Assert.Equal(EventSubFrameKind.Reconnect, reconnect!.Kind);
        Assert.Null(reconnect.ReconnectUrl);

        var revocation = Parse(Message("revocation", payload));
        Assert.Equal(EventSubFrameKind.Revocation, revocation!.Kind);
        Assert.Equal("channel.follow", revocation.SubscriptionType);
        Assert.Null(revocation.RevokedBecause);
    }

    [Fact]
    public void Text_that_cant_be_read_is_skipped_not_thrown_on()
    {
        var notUtf8 = Encoding.UTF8.GetBytes("""{"metadata":{"message_id":"@","message_type":"session_keepalive"},"payload":{}}""");
        notUtf8[Array.IndexOf(notUtf8, (byte)'@')] = 0xFF;
        Assert.Null(TwitchEventSubParser.Parse(notUtf8));

        Assert.Null(Parse("""{"metadata":{"message_id":"\ud800","message_type":"session_keepalive"},"payload":{}}"""));
    }

    [Fact]
    public void A_follow()
    {
        var frame = Parse("""
            {"metadata":{"message_id":"befa7b53-d79d-478f-86b9-120f112b044e","message_type":"notification","message_timestamp":"2022-11-16T10:11:12.464757833Z","subscription_type":"channel.follow","subscription_version":"2"},
             "payload":{"subscription":{"id":"f1c2a387-161a-49f9-a165-0f21d7a4e1c4","status":"enabled","type":"channel.follow","version":"2","cost":0,"condition":{"broadcaster_user_id":"1337","moderator_user_id":"1337"},"transport":{"method":"websocket","session_id":"AQoQexAWVYKSTIu4ec_2VAxyuhAB"},"created_at":"2022-11-16T10:11:12.464757833Z"},
               "event":{"user_id":"1234","user_login":"cool_user","user_name":"Cool_User","broadcaster_user_id":"1337","broadcaster_user_login":"cooler_user","broadcaster_user_name":"Cooler_User","followed_at":"2020-07-15T18:16:11.17106713Z"}}}
            """);

        Assert.Equal(EventSubFrameKind.Notification, frame!.Kind);
        Assert.Equal("channel.follow", frame.SubscriptionType);
        Assert.Equal(new AlertEvent(AlertKind.Follow, "Cool_User"), TwitchEventSubParser.ToAlert(frame.SubscriptionType, frame.Event));
    }

    [Fact]
    public void A_new_sub_but_not_the_one_each_gifted_sub_also_sends()
    {
        Assert.Equal(
            new AlertEvent(AlertKind.Subscribe, "Cool_User") { Tier = "2" },
            Alert("channel.subscribe", """{"user_id":"1234","user_login":"cool_user","user_name":"Cool_User","broadcaster_user_id":"1337","broadcaster_user_login":"cooler_user","broadcaster_user_name":"Cooler_User","tier":"2000","is_gift":false}"""));
        Assert.Null(Alert("channel.subscribe", """{"user_id":"1234","user_login":"cool_user","user_name":"Cool_User","tier":"1000","is_gift":true}"""));
    }

    [Fact]
    public void Gifted_subs_named_or_anonymous()
    {
        Assert.Equal(
            new AlertEvent(AlertKind.GiftSubs, "Cool_User") { Amount = 2, Tier = "1" },
            Alert("channel.subscription.gift", """{"user_id":"1234","user_login":"cool_user","user_name":"Cool_User","broadcaster_user_id":"1337","broadcaster_user_login":"cooler_user","broadcaster_user_name":"Cooler_User","total":2,"tier":"1000","cumulative_total":284,"is_anonymous":false}"""));
        Assert.Equal(
            new AlertEvent(AlertKind.GiftSubs, "Anonymous") { Amount = 50, Tier = "3" },
            Alert("channel.subscription.gift", """{"user_id":null,"user_login":null,"user_name":null,"broadcaster_user_id":"1337","total":50,"tier":"3000","cumulative_total":null,"is_anonymous":true}"""));
        Assert.Null(Alert("channel.subscription.gift", """{"user_name":"Cool_User","total":0,"tier":"1000","is_anonymous":false}"""));
    }

    [Fact]
    public void A_resub_with_its_message()
    {
        Assert.Equal(
            new AlertEvent(AlertKind.Resubscribe, "Cool_User") { Amount = 15, Tier = "1", Message = "Love the stream! FevziGG" },
            Alert("channel.subscription.message", """{"user_id":"1234","user_login":"cool_user","user_name":"Cool_User","broadcaster_user_id":"1337","broadcaster_user_login":"cooler_user","broadcaster_user_name":"Cooler_User","tier":"1000","message":{"text":"Love the stream! FevziGG","emotes":[{"begin":23,"end":30,"id":"302976485"}]},"cumulative_months":15,"streak_months":1,"duration_months":6}"""));
    }

    [Fact]
    public void Cheers_named_or_anonymous()
    {
        Assert.Equal(
            new AlertEvent(AlertKind.Cheer, "Cool_User") { Amount = 1000, Message = "pogchamp" },
            Alert("channel.cheer", """{"is_anonymous":false,"user_id":"1234","user_login":"cool_user","user_name":"Cool_User","broadcaster_user_id":"1337","broadcaster_user_login":"cooler_user","broadcaster_user_name":"Cooler_User","message":"pogchamp","bits":1000}"""));
        Assert.Equal(
            new AlertEvent(AlertKind.Cheer, "Anonymous") { Amount = 100, Message = "hi" },
            Alert("channel.cheer", """{"is_anonymous":true,"user_id":null,"user_login":null,"user_name":null,"broadcaster_user_id":"1337","message":"hi","bits":100}"""));
        Assert.Null(Alert("channel.cheer", """{"is_anonymous":false,"user_name":"Cool_User","message":"no bits"}"""));
    }

    [Fact]
    public void A_raid()
    {
        Assert.Equal(
            new AlertEvent(AlertKind.Raid, "Cool_User") { Amount = 9001 },
            Alert("channel.raid", """{"from_broadcaster_user_id":"1234","from_broadcaster_user_login":"cool_user","from_broadcaster_user_name":"Cool_User","to_broadcaster_user_id":"1337","to_broadcaster_user_login":"cooler_user","to_broadcaster_user_name":"Cooler_User","viewers":9001}"""));
        Assert.Null(Alert("channel.raid", """{"viewers":3}"""));
    }

    [Fact]
    public void A_channel_point_reward()
    {
        Assert.Equal(
            new AlertEvent(AlertKind.Redemption, "Cooler_User") { Reward = "Hydrate", RewardId = "92af127c-7326-4483-a52b-b0da0be61c01", RedemptionId = "17fa2df1-ad76-4804-bfa5-a40ef63efe63", Message = "pogchamp" },
            Alert("channel.channel_points_custom_reward_redemption.add", """{"id":"17fa2df1-ad76-4804-bfa5-a40ef63efe63","broadcaster_user_id":"1337","broadcaster_user_login":"cool_user","broadcaster_user_name":"Cool_User","user_id":"9001","user_login":"cooler_user","user_name":"Cooler_User","user_input":"pogchamp","status":"unfulfilled","reward":{"id":"92af127c-7326-4483-a52b-b0da0be61c01","title":"Hydrate","cost":100,"prompt":"reward prompt"},"redeemed_at":"2020-07-15T17:16:03.17106713Z"}"""));
    }

    [Fact]
    public void A_hype_train_starting_and_ending()
    {
        Assert.Equal(
            new AlertEvent(AlertKind.HypeTrainStart, string.Empty) { Amount = 2 },
            Alert("channel.hype_train.begin", """{"id":"1b0AsbInCHZW2SQFQkCzqN07Ib2","broadcaster_user_id":"1337","broadcaster_user_login":"cool_user","broadcaster_user_name":"Cool_User","total":137,"progress":137,"goal":500,"top_contributions":[{"user_id":"123","user_login":"pogchamp","user_name":"PogChamp","type":"bits","total":50}],"level":2,"all_time_high_level":4,"all_time_high_total":2845,"shared_train_participants":null,"started_at":"2020-07-15T17:16:03.17106713Z","expires_at":"2020-07-15T17:16:11.17106713Z","type":"regular","is_shared_train":false}"""));
        Assert.Equal(
            new AlertEvent(AlertKind.HypeTrainEnd, string.Empty) { Amount = 5 },
            Alert("channel.hype_train.end", """{"id":"1b0AsbInCHZW2SQFQkCzqN07Ib2","broadcaster_user_id":"1337","total":2000,"top_contributions":[],"level":5,"started_at":"2020-07-15T17:16:03.17106713Z","ended_at":"2020-07-15T17:16:11.17106713Z","cooldown_ends_at":"2020-07-15T18:16:11.17106713Z","type":"regular","is_shared_train":false}"""));
    }

    [Fact]
    public void A_charity_donation_with_its_amount()
    {
        Assert.Equal(
            new AlertEvent(AlertKind.Charity, "Cool User") { Amount = 100, AmountText = "100.00 USD", Charity = "Example name" },
            Alert("channel.charity_campaign.donate", """{"id":"a1b2c3-aabb-4455-d1e2f3","campaign_id":"123-abc-456-def","broadcaster_user_id":"1337","broadcaster_user_name":"SunnySideUp","broadcaster_user_login":"sunnysideup","user_id":"5678","user_login":"cool_user","user_name":"Cool User","charity_name":"Example name","charity_description":"Example description","charity_logo":"https://abc.cloudfront.net/ppgf/1000/100.png","charity_website":"https://www.example.com","amount":{"value":10000,"decimal_places":2,"currency":"USD"}}"""));
        Assert.Null(Alert("channel.charity_campaign.donate", """{"user_name":"Cool User","charity_name":"Example name"}"""));
    }

    [Fact]
    public void Events_Stream_Studio_doesnt_read_make_no_alert()
    {
        Assert.Null(Alert("channel.ban", """{"user_name":"Cool_User"}"""));
        Assert.Null(Alert(null, """{"user_name":"Cool_User"}"""));
        Assert.Null(TwitchEventSubParser.ToAlert("channel.follow", default));
        Assert.Null(Alert("channel.follow", """{"user_id":"1234"}"""));
    }

    private static EventSubFrame? Parse(string json) => TwitchEventSubParser.Parse(Encoding.UTF8.GetBytes(json));

    /// <summary>A message of this type, with the payload written exactly as given (null leaves "payload" out).</summary>
    private static string Message(string type, string? payload) =>
        "{\"metadata\":{\"message_id\":\"1\",\"message_type\":\"" + type + "\",\"subscription_type\":\"channel.follow\"}"
        + (payload is null ? string.Empty : ",\"payload\":" + payload) + "}";

    private static AlertEvent? Alert(string? type, string evt)
    {
        using var document = JsonDocument.Parse(evt);
        return TwitchEventSubParser.ToAlert(type, document.RootElement.Clone());
    }
}
