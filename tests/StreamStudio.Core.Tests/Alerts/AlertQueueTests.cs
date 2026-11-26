using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Alerts;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tests.Storage;

namespace StreamStudio.Core.Tests.Alerts;

/// <summary>
/// The alert queue (0.12.0): one alert at a time, in order, with a quiet gap; tests and replays going ahead of the alerts
/// waiting; a sound stopped when its alert's time is up; her minimums and switches; pause, skip and clear; a cap so a flood
/// of follows can't take over the stream; and the Recent alerts list.
/// </summary>
public sealed class AlertQueueTests
{
    [Fact]
    public void Alerts_play_one_at_a_time_in_order_with_a_quiet_gap()
    {
        using var rig = new QueueRig();

        Assert.Equal(AlertAddResult.Queued, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann")));
        Assert.Equal(AlertAddResult.Queued, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob")));

        Assert.Equal(["show Ann just followed!"], rig.Events.Calls);
        Assert.Equal("Ann just followed!", rig.Queue.Status.Playing?.Text);
        Assert.Equal(1, rig.Queue.Status.Waiting);

        rig.Time.Advance(TimeSpan.FromSeconds(5.9));
        Assert.Single(rig.Events.Calls);
        rig.Time.Advance(TimeSpan.FromSeconds(0.1));
        Assert.Equal(["show Ann just followed!", "end Ann just followed! stopped"], rig.Events.Calls);
        Assert.Null(rig.Queue.Status.Playing);

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["show Ann just followed!", "end Ann just followed! stopped", "show Bob just followed!"], rig.Events.Calls);
        Assert.Equal(0, rig.Queue.Status.Waiting);
    }

    [Fact]
    public void A_listener_that_throws_is_logged_and_skips_the_listeners_after_it()
    {
        using var rig = new QueueRig();
        var later = 0;
        rig.Queue.Changed += (sender, _) =>
        {
            Assert.Same(rig.Queue, sender);
            throw new InvalidOperationException("The page broke.");
        };
        rig.Queue.Changed += (_, _) => later++;

        Assert.Equal(AlertAddResult.Queued, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann")));

        Assert.Equal(["show Ann just followed!"], rig.Events.Calls);
        Assert.Equal(0, later);
        Assert.Contains(rig.Log.Lines, line => line.StartsWith("Debug: Something that shows the alert queue couldn't update.", StringComparison.Ordinal) && line.Contains("The page broke.", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_alert_is_built_from_her_rule_for_its_kind()
    {
        var sound = MediaIds.New(".mp3");
        var picture = MediaIds.New(".gif");
        using var rig = new QueueRig(state =>
        {
            state.MasterVolume = 0.8;
            state.Alerts.Box = new LayoutBox { X = 40, Y = 40, Width = 600, Height = 230 };
            var cheer = state.Alerts.Rule(AlertKind.Cheer)!;
            cheer.SoundMediaId = sound;
            cheer.Volume = 0.5;
            cheer.Seconds = 4;
            cheer.ImageMediaId = picture;
            cheer.Text = "{name} sent {amount} bits";
        });

        rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "Ann") { Amount = 250, Message = "  great\nstream  " });

        var shown = Assert.Single(rig.Events.Shown);
        Assert.Equal(AlertKind.Cheer, shown.Kind);
        Assert.True(shown.ShowPopup);
        Assert.Equal("Ann sent 250 bits", shown.Text);
        Assert.Equal("great stream", shown.Message);
        Assert.Equal(sound, shown.SoundMediaId);
        Assert.Equal(0.4, shown.Volume, 6);
        Assert.Equal(picture, shown.ImageMediaId);
        Assert.Equal(MediaKind.Image, shown.ImageKind);
        Assert.Equal(TimeSpan.FromSeconds(4), shown.Duration);
        Assert.Equal((40d, 40d, 600d, 230d), (shown.Box.X, shown.Box.Y, shown.Box.Width, shown.Box.Height));
        Assert.NotSame(rig.Studio.Current.Alerts.Box, shown.Box);
        Assert.False(shown.Test);
        Assert.Equal(12, shown.Id.Length);
    }

    [Fact]
    public void Only_cheers_resubs_and_rewards_show_the_viewers_own_words_and_only_with_a_popup()
    {
        using var rig = new QueueRig(state =>
        {
            state.Alerts.GapSeconds = 0;
            state.Alerts.Rule(AlertKind.Cheer)!.SoundMediaId = MediaIds.New(".mp3");
            state.Alerts.Rule(AlertKind.Cheer)!.ShowPopup = false;
            state.Alerts.Rule(AlertKind.Cheer)!.ImageMediaId = MediaIds.New(".png");
        });

        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann") { Message = "hello" });
        rig.Time.Advance(TimeSpan.FromSeconds(6));
        rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "Bob") { Amount = 100, Message = "hello" });

        Assert.Null(rig.Events.Shown[0].Message);
        var soundOnly = rig.Events.Shown[1];
        Assert.False(soundOnly.ShowPopup);
        Assert.Null(soundOnly.Message);
        Assert.Null(soundOnly.ImageMediaId);
        Assert.NotNull(soundOnly.SoundMediaId);
    }

    [Fact]
    public void Kinds_that_are_off_and_amounts_under_her_minimum_dont_play_but_her_tests_do()
    {
        using var rig = new QueueRig(state =>
        {
            state.Alerts.Enabled = false;
            state.Alerts.Rule(AlertKind.Cheer)!.Minimum = 1000;
            state.Alerts.Rule(AlertKind.Follow)!.Minimum = 5;
            state.Alerts.Rule(AlertKind.Raid)!.Enabled = false;
        });

        Assert.Equal(AlertAddResult.Off, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann")));
        Assert.Equal(AlertAddResult.Queued, rig.Queue.Test(AlertKind.Follow));

        rig.Studio.Change(state => state.Alerts.Enabled = true);
        Assert.Equal(AlertAddResult.BelowMinimum, rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "Bob") { Amount = 999 }));
        Assert.Equal(AlertAddResult.Queued, rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "Bob") { Amount = 1000 }));
        Assert.Equal(AlertAddResult.Queued, rig.Queue.Test(AlertKind.Cheer));
        Assert.Equal(AlertAddResult.Off, rig.Queue.Add(new AlertEvent(AlertKind.Raid, "Cal") { Amount = 50 }));
        Assert.Equal(AlertAddResult.Queued, rig.Queue.Test(AlertKind.Raid));

        // Follows have no amount, so a minimum doesn't apply to them.
        Assert.Equal(AlertAddResult.Queued, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Dee")));
    }

    [Fact]
    public void An_alert_with_no_sound_and_no_popup_says_so_instead_of_playing()
    {
        using var rig = new QueueRig(state => state.Alerts.Rule(AlertKind.Follow)!.ShowPopup = false);

        Assert.Equal(AlertAddResult.NothingToShow, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann")));
        Assert.Equal(AlertAddResult.NothingToShow, rig.Queue.Test(AlertKind.Follow));
        Assert.Empty(rig.Events.Calls);
        Assert.Empty(rig.Queue.Recent);
    }

    [Fact]
    public void Skip_takes_the_alert_off_and_stops_its_sound_then_the_next_follows_after_the_gap()
    {
        using var rig = new QueueRig();
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob"));

        rig.Queue.Skip();
        Assert.Equal(["show Ann just followed!", "end Ann just followed! stopped"], rig.Events.Calls);

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("show Bob just followed!", rig.Events.Calls[^1]);

        // Ann's old time running out changes nothing.
        rig.Time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(3, rig.Events.Calls.Count);
        rig.Queue.Skip();
        rig.Queue.Skip();
        Assert.Equal(["show Ann just followed!", "end Ann just followed! stopped", "show Bob just followed!", "end Bob just followed! stopped"], rig.Events.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_an_alerts_time_is_up_its_sound_is_stopped_so_it_cant_play_into_the_next_alert(bool showPopup)
    {
        // The queue doesn't know how long a sound is: a sound longer than the alert's seconds is cut when they run out.
        using var rig = new QueueRig(state =>
        {
            var follow = state.Alerts.Rule(AlertKind.Follow)!;
            follow.SoundMediaId = MediaIds.New(".mp3");
            follow.ShowPopup = showPopup;
            follow.Seconds = 2;
        });
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob"));

        rig.Time.Advance(TimeSpan.FromSeconds(1.9));
        Assert.Equal(["show Ann just followed!"], rig.Events.Calls);
        rig.Time.Advance(TimeSpan.FromSeconds(0.1));
        Assert.Equal(["show Ann just followed!", "end Ann just followed! stopped"], rig.Events.Calls);

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(["show Ann just followed!", "end Ann just followed! stopped", "show Bob just followed!"], rig.Events.Calls);
    }

    [Fact]
    public void Paused_alerts_wait_while_tests_and_replays_still_play()
    {
        using var rig = new QueueRig();
        rig.Queue.SetPaused(true);

        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        Assert.Empty(rig.Events.Calls);
        Assert.Equal(new AlertQueueStatus(null, 1, true, 0), rig.Queue.Status);

        rig.Queue.Test(AlertKind.Raid);
        Assert.Equal(["show TestStreamer is raiding with 25 viewers!"], rig.Events.Calls);
        Assert.True(rig.Events.Shown[0].Test);
        rig.Time.Advance(TimeSpan.FromSeconds(6));
        rig.Time.Advance(TimeSpan.FromSeconds(1));

        var ann = rig.Queue.Recent.Single(item => !item.Test);
        Assert.True(rig.Queue.Replay(ann.Id));
        Assert.Equal("show Ann just followed!", rig.Events.Calls[^1]);
        rig.Time.Advance(TimeSpan.FromSeconds(6));
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, rig.Queue.Status.Waiting);

        rig.Queue.SetPaused(false);
        Assert.Equal("show Ann just followed!", rig.Events.Calls[^1]);
        Assert.Equal(0, rig.Queue.Status.Waiting);
        Assert.False(rig.Queue.Replay("not-an-alert"));
    }

    [Fact]
    public void A_test_goes_ahead_of_the_alerts_waiting_after_the_alert_on_stream_and_the_gap()
    {
        using var rig = new QueueRig();
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Cal"));

        Assert.Equal(AlertAddResult.Queued, rig.Queue.Test(AlertKind.Raid));
        Assert.Equal(["show Ann just followed!"], rig.Events.Calls);
        Assert.Equal(3, rig.Queue.Status.Waiting);

        // Neither the alert on stream nor the quiet gap after it is cut short.
        rig.Time.Advance(TimeSpan.FromSeconds(5.9));
        Assert.Single(rig.Events.Calls);
        rig.Time.Advance(TimeSpan.FromSeconds(0.1));
        Assert.Equal(["show Ann just followed!", "end Ann just followed! stopped"], rig.Events.Calls);
        rig.Time.Advance(TimeSpan.FromSeconds(0.9));
        Assert.Equal(2, rig.Events.Calls.Count);

        rig.Time.Advance(TimeSpan.FromSeconds(0.1));
        Assert.Equal("show TestStreamer is raiding with 25 viewers!", rig.Events.Calls[^1]);
        Assert.True(rig.Events.Shown[1].Test);
        Assert.Equal(2, rig.Queue.Status.Waiting);

        PlayOut(rig);
        Assert.Equal("show Bob just followed!", rig.Events.Calls[^1]);
        PlayOut(rig);
        Assert.Equal(["Ann just followed!", "TestStreamer is raiding with 25 viewers!", "Bob just followed!", "Cal just followed!"], Played(rig));
    }

    [Fact]
    public void A_replay_also_goes_ahead_of_the_alerts_waiting()
    {
        using var rig = new QueueRig();
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Cal"));

        var ann = rig.Queue.Recent.Single(item => item.Text == "Ann just followed!");
        Assert.True(rig.Queue.Replay(ann.Id));
        Assert.Equal(["show Ann just followed!"], rig.Events.Calls);
        Assert.Equal(3, rig.Queue.Status.Waiting);

        PlayOut(rig);
        PlayOut(rig);
        PlayOut(rig);

        Assert.Equal(["Ann just followed!", "Ann just followed!", "Bob just followed!", "Cal just followed!"], Played(rig));
        Assert.Equal([false, true, false, false], rig.Events.Shown.Select(show => show.Test).ToArray());
        Assert.NotEqual(ann.Id, rig.Events.Shown[1].Id);
    }

    [Fact]
    public void Tests_and_replays_play_in_the_order_she_asked_and_real_alerts_keep_theirs()
    {
        using var rig = new QueueRig();
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob"));
        rig.Queue.Test(AlertKind.Raid);
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Cal"));
        rig.Queue.Test(AlertKind.Cheer);
        Assert.True(rig.Queue.Replay(rig.Queue.Recent.Single(item => item.Text == "Ann just followed!").Id));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Dee"));

        for (var i = 0; i < 6; i++) PlayOut(rig);

        Assert.Equal(
            [
                "Ann just followed!",
                "TestStreamer is raiding with 25 viewers!",
                "TestViewer cheered 100 bits!",
                "Ann just followed!",
                "Bob just followed!",
                "Cal just followed!",
                "Dee just followed!",
            ],
            Played(rig));
        Assert.Equal([false, true, true, true, false, false, false], rig.Events.Shown.Select(show => show.Test).ToArray());
    }

    [Fact]
    public void While_paused_a_waiting_test_still_goes_next_and_the_real_alerts_keep_waiting()
    {
        using var rig = new QueueRig();
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob"));
        rig.Queue.SetPaused(true);
        rig.Queue.Test(AlertKind.Raid);

        PlayOut(rig);
        Assert.Equal("show TestStreamer is raiding with 25 viewers!", rig.Events.Calls[^1]);
        PlayOut(rig);
        Assert.Equal(["Ann just followed!", "TestStreamer is raiding with 25 viewers!"], Played(rig));
        Assert.Equal(1, rig.Queue.Status.Waiting);

        rig.Queue.SetPaused(false);
        Assert.Equal("show Bob just followed!", rig.Events.Calls[^1]);
    }

    [Fact]
    public void Clearing_drops_whats_waiting_and_the_alert_on_stream_finishes()
    {
        using var rig = new QueueRig();
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Cal"));

        rig.Queue.ClearWaiting();
        rig.Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(["show Ann just followed!", "end Ann just followed! stopped"], rig.Events.Calls);
        Assert.Equal(AlertQueueStatus.Idle, rig.Queue.Status);
    }

    [Fact]
    public void A_flood_of_follows_is_cut_short_and_other_alerts_still_come_through()
    {
        using var rig = new QueueRig();
        for (var i = 0; i < AlertQueue.FollowsPerMinute; i++)
        {
            Assert.Equal(AlertAddResult.Queued, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "bot" + i)));
        }

        Assert.Equal(AlertAddResult.TooMany, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "one too many")));
        Assert.Equal(1, rig.Queue.Status.Skipped);
        Assert.Equal(AlertAddResult.Queued, rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "Ann") { Amount = 100 }));

        rig.Time.Advance(AlertQueue.FollowWindow);
        Assert.Equal(AlertAddResult.Queued, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "a real follower")));
        Assert.True(rig.Log.Has("skipped because too many came in at once"));
        Assert.False(rig.Log.Has("one too many"));
    }

    [Fact]
    public void At_most_thirty_alerts_wait()
    {
        using var rig = new QueueRig();
        for (var i = 0; i <= AlertQueue.MaxWaiting; i++)
        {
            Assert.Equal(AlertAddResult.Queued, rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "viewer" + i) { Amount = 100 }));
        }

        Assert.Equal(AlertAddResult.TooMany, rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "late") { Amount = 100 }));
        Assert.Equal(AlertQueue.MaxWaiting, rig.Queue.Status.Waiting);
        Assert.Equal(AlertAddResult.TooMany, rig.Queue.Test(AlertKind.Raid));
    }

    [Fact]
    public void Turning_a_kind_off_drops_its_alerts_that_are_waiting()
    {
        using var rig = new QueueRig();
        rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "Ann") { Amount = 100 });
        rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "Bob") { Amount = 100 });
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Cal"));
        rig.Queue.Test(AlertKind.Cheer);

        rig.Studio.Change(state => state.Alerts.Rule(AlertKind.Cheer)!.Enabled = false);
        Assert.Equal(2, rig.Queue.Status.Waiting);
        rig.Time.Advance(TimeSpan.FromSeconds(6));
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("show TestViewer cheered 100 bits!", rig.Events.Calls[^1]);

        // Cal is still waiting behind her test; turning everything off drops Cal but not a test.
        rig.Queue.Test(AlertKind.Follow);
        rig.Studio.Change(state => state.Alerts.Enabled = false);
        Assert.Equal(1, rig.Queue.Status.Waiting);
        rig.Time.Advance(TimeSpan.FromSeconds(6));
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("show TestViewer just followed!", rig.Events.Calls[^1]);
    }

    [Fact]
    public void Recent_alerts_keep_the_newest_twenty_newest_first()
    {
        using var rig = new QueueRig();
        for (var i = 1; i <= 25; i++) rig.Queue.Add(new AlertEvent(AlertKind.Cheer, "viewer" + i) { Amount = i * 100 });

        var recent = rig.Queue.Recent;
        Assert.Equal(AlertQueue.MaxRecent, recent.Count);
        Assert.Equal("viewer25 cheered 2,500 bits!", recent[0].Text);
        Assert.Equal("viewer6 cheered 600 bits!", recent[^1].Text);
        Assert.All(recent, item => Assert.Equal(rig.Time.GetUtcNow(), item.At));
    }

    [Fact]
    public void With_no_gap_the_next_alert_starts_as_the_last_one_ends()
    {
        using var rig = new QueueRig(state => state.Alerts.GapSeconds = 0);
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob"));

        rig.Time.Advance(TimeSpan.FromSeconds(6));

        Assert.Equal(["show Ann just followed!", "end Ann just followed! stopped", "show Bob just followed!"], rig.Events.Calls);
    }

    [Fact]
    public void Nothing_plays_once_Stream_Studio_is_closing()
    {
        var rig = new QueueRig();
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Ann"));
        rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Bob"));
        rig.Dispose();

        rig.Time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(["show Ann just followed!"], rig.Events.Calls);
        Assert.Equal(AlertAddResult.Off, rig.Queue.Add(new AlertEvent(AlertKind.Follow, "Cal")));
    }

    private static string[] Played(QueueRig rig) => [.. rig.Events.Shown.Select(show => show.Text)];

    // One alert's six seconds, then the quiet second after it. The fake clock needs a separate step for each timer.
    private static void PlayOut(QueueRig rig)
    {
        rig.Time.Advance(TimeSpan.FromSeconds(6));
        rig.Time.Advance(TimeSpan.FromSeconds(1));
    }

    private sealed class QueueRig : IDisposable
    {
        public QueueRig(Action<StudioState>? setup = null)
        {
            var state = StudioService.Normalize(StudioState.CreateDefault());
            state.Alerts.Enabled = true;
            setup?.Invoke(state);
            Studio = new AlertStudio(StudioService.Normalize(state));
            Queue = new AlertQueue(Studio, Events, Time, new Platforms.Recorder<AlertQueue>(Log));
        }

        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 11, 1, 18, 0, 0, TimeSpan.Zero));

        public RecordingEvents Events { get; } = new();

        public Platforms.SharedLog Log { get; } = new();

        public AlertStudio Studio { get; }

        public AlertQueue Queue { get; }

        public void Dispose() => Queue.Dispose();
    }
}

/// <summary>Her studio, changed by a test the way the studio service changes it (a new state, then Changed).</summary>
internal sealed class AlertStudio(StudioState state) : InMemoryStudio(state, StudioService.Normalize)
{
    public void Change(Action<StudioState> mutate) => Update(StudioAreas.Alerts, mutate);
}

/// <summary>What the overlay was asked to do with alerts.</summary>
internal sealed class RecordingEvents : IStudioEvents
{
    private readonly object _gate = new();
    private readonly List<string> _calls = [];
    private readonly List<AlertShow> _shown = [];

    public IReadOnlyList<string> Calls { get { lock (_gate) return [.. _calls]; } }

    public IReadOnlyList<AlertShow> Shown { get { lock (_gate) return [.. _shown]; } }

    public void PlaySound(string soundId)
    {
    }

    public void PreviewSound(string soundId)
    {
    }

    public void StopAllSounds()
    {
    }

    public void Celebrate(string goalId)
    {
    }

    public void ShowAlert(AlertShow alert)
    {
        lock (_gate)
        {
            _shown.Add(alert);
            _calls.Add("show " + alert.Text);
        }
    }

    public int StickerTriggers { get { lock (_gate) return _stickerTriggers; } }

    private int _stickerTriggers;

    public void TriggerStickers(StickerTrigger? trigger)
    {
        lock (_gate) _stickerTriggers++;
    }

    public void EndAlert(string alertId, bool stopSound)
    {
        lock (_gate)
        {
            var text = _shown.LastOrDefault(alert => alert.Id == alertId)?.Text ?? alertId;
            _calls.Add($"end {text} {(stopSound ? "stopped" : "done")}");
        }
    }
}
