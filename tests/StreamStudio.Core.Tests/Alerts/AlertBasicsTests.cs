using System.Text.Json;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Alerts;

/// <summary>The words on an alert's popup (0.12.0): her words, filled in once, with strangers' names kept harmless.</summary>
public sealed class AlertTextTests
{
    [Fact]
    public void Her_words_are_filled_in_once_so_a_name_that_looks_like_a_word_stays_as_it_is()
    {
        var alert = new AlertEvent(AlertKind.Cheer, "{amount}") { Amount = 500 };

        Assert.Equal("{amount} cheered 500 bits!", AlertText.Fill("{name} cheered {amount} bits!", alert));
    }

    [Theory]
    [InlineData(AlertKind.GiftSubs, "{name} gifted {amount} subs!", 1, "Viewer gifted 1 sub!")]
    [InlineData(AlertKind.GiftSubs, "{name} gifted {amount} subs!", 5, "Viewer gifted 5 subs!")]
    [InlineData(AlertKind.Cheer, "{name} cheered {amount} bits!", 1, "Viewer cheered 1 bit!")]
    [InlineData(AlertKind.Cheer, "{name} cheered {amount} bits!", 1000, "Viewer cheered 1,000 bits!")]
    [InlineData(AlertKind.Raid, "{name} is raiding with {amount} viewers!", 1, "Viewer is raiding with 1 viewer!")]
    [InlineData(AlertKind.Resubscribe, "{name} resubscribed for {months} months!", 1, "Viewer resubscribed for 1 month!")]
    [InlineData(AlertKind.Cheer, "{amount} bitsy", 1, "1 bitsy")]
    [InlineData(AlertKind.Cheer, "{AMOUNT} bits from { name }", 2, "2 bits from Viewer")]
    public void One_reads_as_one(AlertKind kind, string words, long amount, string expected) =>
        Assert.Equal(expected, AlertText.Fill(words, new AlertEvent(kind, "Viewer") { Amount = amount }));

    [Fact]
    public void Unknown_words_and_a_lone_brace_stay_as_she_typed_them()
    {
        var alert = new AlertEvent(AlertKind.Follow, "Viewer");

        Assert.Equal("{nmae} followed {name", AlertText.Fill("{nmae} followed {name", alert));
        Assert.Equal("Thanks Viewer {", AlertText.Fill("Thanks {name} {", alert));
    }

    [Fact]
    public void Blank_words_use_the_kinds_own()
    {
        Assert.Equal("Viewer just followed!", AlertText.Fill("   ", new AlertEvent(AlertKind.Follow, "Viewer")));
        Assert.Equal("The hype train reached level 3!", AlertText.Fill(null, new AlertEvent(AlertKind.HypeTrainEnd, string.Empty) { Amount = 3 }));
    }

    [Fact]
    public void Every_kinds_own_words_read_well_with_its_test_alert()
    {
        var expected = new Dictionary<AlertKind, string>
        {
            [AlertKind.Follow] = "TestViewer just followed!",
            [AlertKind.Subscribe] = "TestViewer just subscribed!",
            [AlertKind.Resubscribe] = "TestViewer resubscribed for 12 months!",
            [AlertKind.GiftSubs] = "TestViewer gifted 5 subs!",
            [AlertKind.Cheer] = "TestViewer cheered 100 bits!",
            [AlertKind.Raid] = "TestStreamer is raiding with 25 viewers!",
            [AlertKind.Redemption] = "TestViewer redeemed Hydrate!",
            [AlertKind.HypeTrainStart] = "A hype train has started!",
            [AlertKind.HypeTrainEnd] = "The hype train reached level 3!",
            [AlertKind.Charity] = "TestViewer donated 5.00 USD to Test Charity!",
        };

        foreach (var info in AlertCatalog.All)
        {
            var sample = AlertQueue.Sample(info.Kind);
            Assert.True(sample.Test);
            Assert.Equal(expected[info.Kind], AlertText.Fill(info.DefaultText, sample));
        }
    }

    [Fact]
    public void Missing_details_read_as_plain_words()
    {
        var alert = new AlertEvent(AlertKind.Redemption, "  ");

        Assert.Equal("Someone redeemed a reward! tier 1", AlertText.Fill("{name} redeemed {reward}! tier {tier}", alert));
        Assert.Equal("for charity", AlertText.Fill("for {charity}", new AlertEvent(AlertKind.Charity, "Viewer")));
    }

    [Fact]
    public void A_strangers_name_is_one_short_plain_line()
    {
        var hostile = "Evil\u202Egnirts\u200B\r\n\tname\u0007" + new string('x', 80);

        var name = AlertText.Fill("{name}", new AlertEvent(AlertKind.Follow, hostile));

        Assert.DoesNotContain('\u202E', name);
        Assert.DoesNotContain('\u200B', name);
        Assert.DoesNotContain('\n', name);
        Assert.DoesNotContain('\u0007', name);
        Assert.StartsWith("Evilgnirts name", name, StringComparison.Ordinal);
        Assert.Equal(AlertText.MaxNameLength, name.Length);
        Assert.EndsWith("…", name, StringComparison.Ordinal);
    }

    [Fact]
    public void Cleaning_keeps_emoji_whole()
    {
        Assert.Equal("hi 👨‍👩‍👧 there", AlertText.Clean("hi   👨‍👩‍👧\tthere", 100));
        Assert.Equal("ab…", AlertText.Clean("ab😀😀", 4));
        Assert.Equal(string.Empty, AlertText.Clean(null, 10));
        Assert.Equal(string.Empty, AlertText.Clean("\u200B\u2060\uFEFF", 10));
    }

    [Theory]
    [InlineData(500, 2, "usd", "5.00 USD")]
    [InlineData(1234567, 2, "EUR", "12,345.67 EUR")]
    [InlineData(25, 0, "JPY", "25 JPY")]
    [InlineData(500, 2, "dollars", "5.00")]
    [InlineData(500, 2, null, "5.00")]
    public void Money_reads_as_its_amount_and_currency(long value, int places, string? currency, string expected) =>
        Assert.Equal(expected, AlertText.Money(value, places, currency));

    [Theory]
    [InlineData("1000", "1")]
    [InlineData("2000", "2")]
    [InlineData("3000", "3")]
    [InlineData("prime", null)]
    [InlineData(null, null)]
    public void Tiers_read_as_their_number(string? twitch, string? expected) => Assert.Equal(expected, AlertText.Tier(twitch));
}

/// <summary>Her alert settings in studio.json (0.12.0): checked on load like every other setting.</summary>
public sealed class AlertSettingsTests
{
    [Theory]
    [InlineData("""{"schemaVersion":1,"soundboards":[]}""")]
    [InlineData("""{"schemaVersion":1,"alerts":null}""")]
    [InlineData("""{"schemaVersion":1,"alerts":{"enabled":false,"rules":null,"box":null}}""")]
    public void A_studio_file_from_before_alerts_gets_every_kind_with_alerts_off(string json)
    {
        var state = StudioService.Normalize(JsonSerializer.Deserialize<StudioState>(json, StudioJson.File)!);

        Assert.False(state.Alerts.Enabled);
        Assert.False(state.Alerts.ListenWhenNotLive);
        Assert.Equal(AlertCatalog.All.Select(static info => info.Kind), state.Alerts.Rules.Select(static rule => rule.Kind));
        foreach (var info in AlertCatalog.All)
        {
            var rule = state.Alerts.Rule(info.Kind)!;
            Assert.Equal(info.OnByDefault, rule.Enabled);
            Assert.Equal(info.DefaultText, rule.Text);
            Assert.Null(rule.SoundMediaId);
            Assert.True(rule.ShowPopup);
        }

        Assert.Equal(new AlertSettings().Box.X, state.Alerts.Box.X);
        Assert.Empty(AlertCatalog.ScopesNeeded(state.Alerts));
    }

    [Fact]
    public void Bad_values_from_a_saved_file_are_put_right()
    {
        var media = MediaIds.New(".mp3");
        var state = StudioState.CreateDefault();
        state.Alerts = new AlertSettings
        {
            GapSeconds = 50,
            Box = null!,
            Rules =
            [
                new AlertRule { Kind = AlertKind.Follow, Enabled = true, Volume = 3, Seconds = 0, Minimum = -5, Text = "  ", SoundMediaId = "../secrets.dat", SoundName = "x" },
                new AlertRule { Kind = AlertKind.Follow, Enabled = false, Text = "the second follow rule is dropped" },
                new AlertRule { Kind = AlertKind.Cheer, Volume = double.NaN, Seconds = 99, Text = "line one\r\nline two " + new string('w', 300), SoundMediaId = media, SoundName = "  Boom\n" },
                new AlertRule { Kind = AlertKind.Raid, ImageMediaId = media, ImageKind = MediaKind.Audio, SoundName = "no sound, so no name" },
                null!,
            ],
        };

        StudioService.Normalize(state);

        var alerts = state.Alerts;
        Assert.Equal(10, alerts.GapSeconds);
        Assert.NotNull(alerts.Box);
        Assert.Equal(AlertCatalog.All.Count, alerts.Rules.Count);
        var follow = alerts.Rule(AlertKind.Follow)!;
        Assert.True(follow.Enabled);
        Assert.Equal(1, follow.Volume);
        Assert.Equal(StudioService.MinAlertSeconds, follow.Seconds);
        Assert.Equal(0, follow.Minimum);
        Assert.Equal(AlertCatalog.Of(AlertKind.Follow).DefaultText, follow.Text);
        Assert.Null(follow.SoundMediaId);
        Assert.Null(follow.SoundName);

        var cheer = alerts.Rule(AlertKind.Cheer)!;
        Assert.Equal(0, cheer.Volume);
        Assert.Equal(StudioService.MaxAlertSeconds, cheer.Seconds);
        Assert.StartsWith("line one line two www", cheer.Text, StringComparison.Ordinal);
        Assert.Equal(AlertText.MaxTemplateLength, cheer.Text.Length);
        Assert.Equal(media, cheer.SoundMediaId);
        Assert.Equal("Boom", cheer.SoundName);

        var raid = alerts.Rule(AlertKind.Raid)!;
        Assert.Equal(MediaKind.Image, raid.ImageKind);
        Assert.Null(raid.SoundName);
    }

    [Fact]
    public void Alert_sounds_and_pictures_are_kept_by_the_media_cleanup()
    {
        var sound = MediaIds.New(".wav");
        var picture = MediaIds.New(".gif");
        var state = StudioService.Normalize(StudioState.CreateDefault());
        state.Alerts.Rule(AlertKind.Follow)!.SoundMediaId = sound;
        state.Alerts.Rule(AlertKind.Raid)!.ImageMediaId = picture;

        var kept = MediaReferences.ReferencedIds(state).ToArray();

        Assert.Contains(sound, kept);
        Assert.Contains(picture, kept);
    }

    [Fact]
    public void Sound_reward_mappings_survive_saving_and_keep_their_media()
    {
        var media = MediaIds.New(".wav");
        var state = StudioService.Normalize(StudioState.CreateDefault());
        state.Alerts.SoundRewards.Add(new SoundReward
        {
            BroadcasterId = "42",
            ClientIdFingerprint = "client-fingerprint",
            RewardId = "reward",
            SoundMediaId = media,
            SoundName = "Bell",
            Volume = 2,
        });

        var saved = JsonSerializer.Serialize(state, StudioJson.File);
        var loaded = StudioService.Normalize(JsonSerializer.Deserialize<StudioState>(saved, StudioJson.File)!);

        var reward = Assert.Single(loaded.Alerts.SoundRewards);
        Assert.Equal("42", reward.BroadcasterId);
        Assert.Equal("client-fingerprint", reward.ClientIdFingerprint);
        Assert.Equal("reward", reward.RewardId);
        Assert.Equal("Bell", reward.SoundName);
        Assert.Equal(1, reward.Volume);
        Assert.Contains(media, MediaReferences.ReferencedIds(loaded));
    }

    [Fact]
    public void Her_alerts_survive_saving_and_loading()
    {
        var state = StudioService.Normalize(StudioState.CreateDefault());
        state.Alerts.Enabled = true;
        state.Alerts.ListenWhenNotLive = true;
        state.Alerts.GapSeconds = 3;
        var cheer = state.Alerts.Rule(AlertKind.Cheer)!;
        cheer.Minimum = 100;
        cheer.Text = "{name} sent {amount} bits";
        cheer.ImageKind = MediaKind.Video;

        var saved = JsonSerializer.Serialize(state, StudioJson.File);
        var loaded = StudioService.Normalize(JsonSerializer.Deserialize<StudioState>(saved, StudioJson.File)!);

        Assert.True(loaded.Alerts.Enabled);
        Assert.True(loaded.Alerts.ListenWhenNotLive);
        Assert.Equal(3, loaded.Alerts.GapSeconds);
        Assert.Equal(100, loaded.Alerts.Rule(AlertKind.Cheer)!.Minimum);
        Assert.Equal("{name} sent {amount} bits", loaded.Alerts.Rule(AlertKind.Cheer)!.Text);
        Assert.Equal(MediaKind.Video, loaded.Alerts.Rule(AlertKind.Cheer)!.ImageKind);
        Assert.Contains("\"kind\": \"giftSubs\"", saved, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_permissions_for_the_kinds_that_are_on_are_needed()
    {
        var alerts = StudioService.Normalize(StudioState.CreateDefault()).Alerts;
        Assert.Empty(AlertCatalog.ScopesNeeded(alerts));

        alerts.Enabled = true;
        Assert.Equal(
            [TwitchScopes.Bits, TwitchScopes.HypeTrain, TwitchScopes.Subscriptions, TwitchScopes.Followers],
            AlertCatalog.ScopesNeeded(alerts));

        foreach (var rule in alerts.Rules) rule.Enabled = rule.Kind == AlertKind.Raid;
        Assert.Empty(AlertCatalog.ScopesNeeded(alerts));

        alerts.Rule(AlertKind.Redemption)!.Enabled = true;
        alerts.Rule(AlertKind.Charity)!.Enabled = true;
        Assert.Equal([TwitchScopes.Charity, TwitchScopes.Redemptions], AlertCatalog.ScopesNeeded(alerts));
        Assert.Empty(AlertCatalog.ScopesNeeded(null));
    }

    [Fact]
    public void What_Twitch_sends_follows_what_she_approved()
    {
        Assert.Empty(AlertCatalog.Allowed(null));
        Assert.Equal([AlertKind.Raid], AlertCatalog.Allowed(new HashSet<string> { TwitchScopes.Broadcast }));
        Assert.Equal(
            [AlertKind.Follow, AlertKind.Raid],
            AlertCatalog.Allowed(new HashSet<string> { TwitchScopes.Broadcast, TwitchScopes.Followers }));
        var everything = AlertCatalog.All.Select(static info => info.Scope).OfType<string>().ToHashSet();
        Assert.Equal(AlertCatalog.All.Select(static info => info.Kind), AlertCatalog.Allowed(everything));
    }

    [Fact]
    public void Permissions_are_asked_for_once_each_with_the_stream_titles_first()
    {
        Assert.Equal("channel:manage:broadcast", TwitchScopes.Join([TwitchScopes.Broadcast]));
        Assert.Equal(
            "channel:manage:broadcast bits:read moderator:read:followers",
            TwitchScopes.Join([TwitchScopes.Followers, TwitchScopes.Bits, TwitchScopes.Broadcast, TwitchScopes.Followers, " "]));
        Assert.Equal("bits:read", TwitchScopes.Join([TwitchScopes.Bits]));
    }

    [Fact]
    public void Every_kind_has_its_own_Twitch_event_and_plain_words()
    {
        Assert.Equal(Enum.GetValues<AlertKind>(), AlertCatalog.All.Select(static info => info.Kind));
        Assert.Equal(AlertCatalog.All.Count, AlertCatalog.All.Select(static info => info.EventType).Distinct().Count());
        foreach (var info in AlertCatalog.All)
        {
            Assert.Same(info, AlertCatalog.ForEvent(info.EventType));
            Assert.False(string.IsNullOrWhiteSpace(info.Name));
            Assert.False(string.IsNullOrWhiteSpace(info.Emoji));
            Assert.False(string.IsNullOrWhiteSpace(info.Words));
            Assert.True(info.DefaultText.Length <= AlertText.MaxTemplateLength);
            if (info.Scope is { } scope) Assert.DoesNotContain("more of your channel", TwitchScopes.Words(scope), StringComparison.Ordinal);
        }

        Assert.Null(AlertCatalog.ForEvent("channel.ban"));
        Assert.Null(AlertCatalog.ForEvent(null));
    }
}
