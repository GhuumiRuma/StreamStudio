using StreamStudio.Core.Alerts;
using StreamStudio.Core.Platforms.Twitch;
using StreamStudio.Core.Presentation.Alerts;
using StreamStudio.Core.Presentation.Platforms;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Presentation;

/// <summary>The Alerts page's words (0.12.0): plain, short and true.</summary>
public sealed class AlertsWordsTests
{
    [Fact]
    public void Every_line_is_plain_words()
    {
        var words = new List<string?>
        {
            AlertsWords.DoubleUpNote,
            AlertsWords.ListenNote,
            AlertsWords.TipsNote,
            AlertsWords.PopupWhereNote,
            AlertsWords.NoSoundHint(new AlertRule { Enabled = true, ShowPopup = true }),
            AlertsWords.NoSoundHint(new AlertRule { Enabled = true, ShowPopup = false }),
            ChannelWords.AlertsNeedApproval,
            ChannelWords.ApprovingNote,
            ChannelWords.WhatItCanDo,
            AlertsWords.MissingText([TwitchScopes.Followers, TwitchScopes.Subscriptions, TwitchScopes.Bits, TwitchScopes.Redemptions, TwitchScopes.HypeTrain, TwitchScopes.Charity]),
            AlertsWords.RefusedText(Enum.GetValues<AlertKind>()),
            AlertsWords.SkippedText(1),
            AlertsWords.SkippedText(7),
            AlertsWords.QueueLine(new AlertQueueStatus(new AlertHistoryItem("a", AlertKind.Follow, "Ann just followed!", DateTimeOffset.UnixEpoch, false), 3, true, 0)),
            AlertsWords.QueueLine(AlertQueueStatus.Idle),
        };
        var enabled = new AlertSettings { Enabled = true };
        foreach (var listening in Enum.GetValues<AlertsListening>())
        {
            var status = new AlertsStatus(listening, [], []);
            words.Add(AlertsWords.StatusLine(status, enabled));
            words.Add(AlertsWords.StatusLine(status, new AlertSettings()));
            words.Add(AlertsWords.Chip(status).Text);
        }

        foreach (var result in Enum.GetValues<AlertAddResult>()) words.Add(AlertsWords.TestResult(result));
        words.Add(AlertsWords.SecondsHint);
        foreach (var info in AlertCatalog.All)
        {
            words.Add(AlertsWords.WordsHint(info.Kind));
            words.Add(info.Description);
            words.Add(info.MinimumLabel);
        }

        string[] jargon = ["error", "exception", "http", "oauth", "token", "scope", "eventsub", "websocket", "subscription", "null", "401", "403", "429", "500"];
        Assert.All(words.OfType<string>(), line =>
        {
            Assert.False(string.IsNullOrWhiteSpace(line));
            Assert.All(jargon, word => Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase));
        });
        Assert.All(Enum.GetValues<AlertsListening>(), listening => Assert.NotEqual(string.Empty, AlertsWords.StatusLine(new AlertsStatus(listening, [], []), enabled)));
    }

    [Fact]
    public void What_she_approves_is_listed_in_her_words()
    {
        Assert.Null(AlertsWords.MissingText([]));
        Assert.Equal(
            "When you connect again, Twitch asks you to let Stream Studio see your new followers.",
            AlertsWords.MissingText([TwitchScopes.Followers]));
        Assert.Equal(
            "When you connect again, Twitch asks you to let Stream Studio see your cheers, see your hype trains and see your new followers.",
            AlertsWords.MissingText([TwitchScopes.Bits, TwitchScopes.HypeTrain, TwitchScopes.Followers]));
        Assert.Null(AlertsWords.RefusedText([]));
        Assert.Equal("Twitch isn't sending: follows and cheers.", AlertsWords.RefusedText([AlertKind.Follow, AlertKind.Cheer]));
    }

    [Fact]
    public void Off_says_whether_alerts_or_every_kind_is_off()
    {
        Assert.StartsWith("Alerts are off.", AlertsWords.StatusLine(AlertsStatus.Off, new AlertSettings()), StringComparison.Ordinal);
        Assert.StartsWith("Every kind of alert is off.", AlertsWords.StatusLine(AlertsStatus.Off, new AlertSettings { Enabled = true }), StringComparison.Ordinal);
        Assert.Equal((AlertsChip.Ok, "Listening"), AlertsWords.Chip(new AlertsStatus(AlertsListening.Listening, [], [])));
        Assert.Equal((AlertsChip.Neutral, "Waiting for live"), AlertsWords.Chip(new AlertsStatus(AlertsListening.WaitingForLive, [], [])));
    }

    [Fact]
    public void The_queue_line_says_whats_on_and_whats_waiting()
    {
        Assert.Equal("Nothing playing right now.", AlertsWords.QueueLine(AlertQueueStatus.Idle));
        var playing = new AlertHistoryItem("a", AlertKind.Follow, "Ann just followed!", DateTimeOffset.UnixEpoch, false);
        Assert.Equal("Playing: Ann just followed! 1 alert waiting.", AlertsWords.QueueLine(new AlertQueueStatus(playing, 1, false, 0)));
        Assert.Equal(
            "Nothing playing right now. 4 alerts waiting. Paused: new alerts wait until you resume.",
            AlertsWords.QueueLine(new AlertQueueStatus(null, 4, true, 0)));
        Assert.Null(AlertsWords.SkippedText(0));
        Assert.Null(AlertsWords.TestResult(AlertAddResult.Queued));
        Assert.Equal("Pick a sound or turn on the popup first.", AlertsWords.TestResult(AlertAddResult.NothingToShow));
    }

    [Fact]
    public void The_seconds_hint_says_a_sound_longer_than_the_time_is_stopped()
    {
        Assert.Equal("A sound that's longer than this is stopped when the time is up.", AlertsWords.SecondsHint);
    }

    [Fact]
    public void A_kind_that_is_on_without_a_sound_says_so()
    {
        var popupOnly = AlertsWords.NoSoundHint(new AlertRule { Enabled = true, ShowPopup = true });
        Assert.StartsWith("No sound yet, so viewers only see the popup.", popupOnly, StringComparison.Ordinal);

        var nothing = AlertsWords.NoSoundHint(new AlertRule { Enabled = true, ShowPopup = false });
        Assert.StartsWith("No sound and no popup, so nothing happens", nothing, StringComparison.Ordinal);
        Assert.NotEqual(popupOnly, nothing);
    }

    [Fact]
    public void A_kind_that_is_off_or_has_a_sound_says_nothing()
    {
        Assert.Null(AlertsWords.NoSoundHint(new AlertRule { Enabled = false }));
        Assert.Null(AlertsWords.NoSoundHint(new AlertRule { Enabled = true, SoundMediaId = "abc123.wav" }));
        Assert.Null(AlertsWords.NoSoundHint(new AlertRule { Enabled = true, ShowPopup = false, SoundMediaId = "abc123.wav" }));
    }

    [Fact]
    public void Every_new_rule_starts_without_a_sound_so_the_ones_that_are_on_get_the_hint()
    {
        Assert.All(AlertCatalog.All, info =>
        {
            var rule = AlertCatalog.NewRule(info.Kind);
            Assert.Null(rule.SoundMediaId);
            Assert.Equal(info.OnByDefault, AlertsWords.NoSoundHint(rule) is not null);
        });
    }
}
