using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.GoLive;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Presentation.GoLive;

public sealed class GoLivePresenterTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 26, 19, 0, 0, TimeSpan.Zero);
    private readonly FixedTimeProvider _time = new(Now);

    [Fact]
    public void StatusHeaderShowsLiveCount()
    {
        var status = new RelayStatus(RelayPhase.Live, Now.AddMinutes(-12), null,
        [
            new DestinationStatus("twitch", "Twitch", DestinationKind.Twitch, DestinationMode.Copy, DestinationPhase.Live, Now.AddMinutes(-12), 6100, 1, 1, null, null, null, false, null),
            new DestinationStatus("tiktok", "TikTok", DestinationKind.TikTok, DestinationMode.Vertical, DestinationPhase.Connecting, null, null, null, 1, null, null, null, false, null),
        ], null, []);

        Assert.Equal("Live on 1 of 2", GoLivePresenter.StatusHeader(status, _time));
        Assert.Equal("12:00", GoLivePresenter.LiveDuration(status, _time));
    }

    [Fact]
    public void StatusHeaderShowsReconnectingWhenObsIsPublishingButNoDestinationsAreLive()
    {
        var status = new RelayStatus(RelayPhase.Live, Now.AddSeconds(-37), new IngestInfo("h264", 1920, 1080, "aac", 42),
        [
            new DestinationStatus("twitch", "Twitch", DestinationKind.Twitch, DestinationMode.Copy, DestinationPhase.Retrying, null, null, null, 1, Now.AddSeconds(4), "Sink offline", "detail", false, null),
            new DestinationStatus("tiktok", "TikTok", DestinationKind.TikTok, DestinationMode.Vertical, DestinationPhase.Retrying, null, null, null, 1, Now.AddSeconds(4), "Sink offline", "detail", false, null),
        ], null, []);

        Assert.Equal("Reconnecting to 2 platforms…", GoLivePresenter.StatusHeader(status, _time));
        Assert.Equal("0:37", GoLivePresenter.LiveDuration(status, _time));
    }

    [Fact]
    public void DestinationChipFormatsRetryAndLiveMbps()
    {
        var destination = new DestinationSettings { Id = "tiktok", DisplayName = "TikTok", Kind = DestinationKind.TikTok, Enabled = true };
        var retry = new DestinationStatus("tiktok", "TikTok", DestinationKind.TikTok, DestinationMode.Vertical, DestinationPhase.Retrying, null, null, null, 2, Now.AddSeconds(5), "Stream key rejected", "detail", false, null);
        Assert.Equal("Retrying in 5 s", GoLivePresenter.DestinationChip(destination, retry, _time));

        var live = retry with { Phase = DestinationPhase.Live, LiveSince = Now.AddSeconds(-75), BitrateKbps = 6123, NextRetryAt = null, LastError = null };
        Assert.Equal("Live · 1:15 · 6.1 Mbps", GoLivePresenter.DestinationChip(destination, live, _time));
    }

    [Fact]
    public void TikTokKeyAgeWarnsAfterTwelveHours()
    {
        Assert.Equal("Updated 3 min ago ✓ · used next time you go live", GoLivePresenter.TikTokKeyAge(Now.AddMinutes(-3), Now));
        Assert.Equal("Updated 13 hr ago ⚠ · TikTok keys usually change every stream", GoLivePresenter.TikTokKeyAge(Now.AddHours(-13), Now));
    }

    [Fact]
    public void VerticalEncoderNoteNamesTheGraphicsCardWithoutWarning()
    {
        var note = GoLivePresenter.DescribeVerticalEncoder(new EncoderInfo("h264_nvenc", "NVIDIA graphics card (NVENC)", true, null), null);

        Assert.False(note.IsWarning);
        Assert.Equal("TikTok's vertical video is re-encoded on your NVIDIA graphics card (NVENC).", note.Text);
        Assert.DoesNotContain("processor", note.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stutter", note.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VerticalEncoderNoteKeepsTheProcessorAdviceForX264()
    {
        var fallback = GoLivePresenter.DescribeVerticalEncoder(new EncoderInfo("libx264", "CPU (x264)", false, "Vertical video will use your CPU; if the stream stutters choose Light."), null);
        Assert.True(fallback.IsWarning);
        Assert.Equal("Vertical video will use your CPU; if the stream stutters choose Light.", fallback.Text);

        var chosen = GoLivePresenter.DescribeVerticalEncoder(new EncoderInfo("libx264", "CPU (x264)", false, null), null);
        Assert.False(chosen.IsWarning);
        Assert.Contains("processor", chosen.Text, StringComparison.Ordinal);
        Assert.Contains("switch TikTok to Landscape", chosen.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void VerticalEncoderNoteWhileCheckingAndAfterAFailedCheck()
    {
        var checking = GoLivePresenter.DescribeVerticalEncoder(null, null);
        Assert.False(checking.IsWarning);
        Assert.Equal("Checking the best encoder for vertical video…", checking.Text);

        var failed = GoLivePresenter.DescribeVerticalEncoder(new EncoderInfo("h264_nvenc", "NVIDIA graphics card (NVENC)", true, null), "FFmpeg isn't installed yet.");
        Assert.True(failed.IsWarning);
        Assert.Equal("FFmpeg isn't installed yet.", failed.Text);
    }

    [Fact]
    public void TikTokKeyAgeDistinguishesOfflineInUseAndPending()
    {
        var updatedAt = Now.AddMinutes(-4);
        var live = new RelayStatus(RelayPhase.Live, Now.AddMinutes(-1), new IngestInfo("h264", 1920, 1080, "aac", 1), [], null, []);
        var inUse = new DestinationStatus("tiktok", "TikTok", DestinationKind.TikTok, DestinationMode.Vertical, DestinationPhase.Live, Now.AddMinutes(-1), 5000, 1, 1, null, null, null, false, null);
        var pending = inUse with { PendingChanges = true };

        Assert.Equal("Updated 4 min ago ✓ · used next time you go live", GoLivePresenter.TikTokKeyAge(updatedAt, Now));
        Assert.Equal("Updated 4 min ago ✓ · in use now", GoLivePresenter.TikTokKeyAge(updatedAt, Now, live, inUse));
        Assert.Equal("Updated just now ✓ · used next time you go live", GoLivePresenter.TikTokKeyAge(Now, Now, live, pending));
    }

    [Fact]
    public void PasteFlowSplitsFullUrlButPreservesTikTokQueryKey()
    {
        var split = GoLivePresenter.SplitPaste("rtmp://example.test/live/stream-123?expire=1700000000&sign=fakefakefake", null);

        Assert.Equal("rtmp://example.test/live", split.Server);
        Assert.Equal("stream-123?expire=1700000000&sign=fakefakefake", split.Key);

        var keyOnly = GoLivePresenter.SplitPaste("stream-123?expire=1700000000&sign=fakefakefake", "rtmp://example.test/live");
        Assert.Null(keyOnly.Server);
        Assert.Equal("stream-123?expire=1700000000&sign=fakefakefake", keyOnly.Key);
    }

    [Fact]
    public void ChecklistFindsPlatformAndStaleTikTokWarnings()
    {
        var settings = new AppSettings();
        var twitch = settings.Destinations.First(d => d.Id == DestinationSettings.TwitchId);
        twitch.Enabled = true;
        twitch.ServerUrl = DestinationSettings.TwitchDefaultServer;
        var tiktok = settings.Destinations.First(d => d.Id == DestinationSettings.TikTokId);
        tiktok.Enabled = true;
        tiktok.ServerUrl = "rtmp://example.test/live";
        tiktok.KeyUpdatedAt = Now.AddHours(-13);

        var items = GoLivePresenter.BuildChecklist(settings, new ToolsStatus(ToolsState.Ready, "1", "2", false, null), RelayStatus.Initial, ObsStatus.Disconnected, false, id => id == "twitch" ? "live_123" : null, Now);

        Assert.Contains(items, i => i.Id == "platforms" && i.State == PreflightState.Ok);
        Assert.Contains(items, i => i.Id == "tiktok-key" && i.State == PreflightState.Warning);
    }

    [Fact]
    public void ChecklistTreatsLiveIngestAsObsPointedAtStreamStudio()
    {
        var settings = new AppSettings();
        var status = new RelayStatus(RelayPhase.Live, Now.AddSeconds(-10), new IngestInfo("h264", 1920, 1080, "aac", 100), [], null, []);

        var items = GoLivePresenter.BuildChecklist(settings, new ToolsStatus(ToolsState.Ready, "1", "2", false, null), status, ObsStatus.Disconnected, false, _ => null, Now);

        Assert.Contains(items, i => i.Id == "obs-connected" && i.State == PreflightState.Info && i.Text.StartsWith("Remote control is off:", StringComparison.Ordinal));
        Assert.Contains(items, i => i.Id == "obs-settings" && i.State == PreflightState.Ok && i.Text == "OBS is sending video to Stream Studio.");
    }

    [Fact]
    public void ChatNotesComeRightAfterThePlatforms()
    {
        var settings = new AppSettings();
        var tools = new ToolsStatus(ToolsState.Ready, "1", "2", false, null);
        PreflightItem[] chat = [new("chat-tiktok", PreflightState.Warning, "Twitch chat shows on your TikTok picture."), new("chat-others", PreflightState.Info, "YouTube gets your Twitch picture.")];

        settings.Destinations.First(d => d.Id == DestinationSettings.TikTokId).Enabled = true;
        var withTikTok = GoLivePresenter.BuildChecklist(settings, tools, RelayStatus.Initial, ObsStatus.Disconnected, false, _ => null, Now, chat);
        Assert.Equal(["tools", "platforms", "tiktok-key", "chat-tiktok", "chat-others"], withTikTok.Take(5).Select(i => i.Id));

        settings.Destinations.First(d => d.Id == DestinationSettings.TikTokId).Enabled = false;
        var withoutTikTok = GoLivePresenter.BuildChecklist(settings, tools, RelayStatus.Initial, ObsStatus.Disconnected, false, _ => null, Now, chat);
        Assert.Equal(["tools", "platforms", "chat-tiktok", "chat-others"], withoutTikTok.Take(4).Select(i => i.Id));

        var none = GoLivePresenter.BuildChecklist(settings, tools, RelayStatus.Initial, ObsStatus.Disconnected, false, _ => null, Now);
        Assert.DoesNotContain(none, i => i.Id.StartsWith("chat", StringComparison.Ordinal));
    }

    [Fact]
    public void ChecklistForOBSOnAnotherPc_AsksToAllowIt_ThenPointsToSetup_WithoutReadingItsStreamSettings()
    {
        var settings = new AppSettings();
        var tools = new ToolsStatus(ToolsState.Ready, "1", "2", false, null);
        var remote = new ObsStatus(ObsConnectionState.Connected, null, "30.2", "5.4.0", false, 1920, 1080, null, true, true) { OnAnotherComputer = true };

        var notAllowed = GoLivePresenter.BuildChecklist(settings, tools, RelayStatus.Initial, remote, false, _ => null, Now).Single(i => i.Id == "obs-settings");
        settings.Relay.AllowLanIngest = true;
        var allowed = GoLivePresenter.BuildChecklist(settings, tools, RelayStatus.Initial, remote, false, _ => null, Now).Single(i => i.Id == "obs-settings");
        var sending = GoLivePresenter.BuildChecklist(settings, tools, new RelayStatus(RelayPhase.Live, Now.AddSeconds(-10), new IngestInfo("h264", 1920, 1080, "aac", 100), [], null, []), remote, false, _ => null, Now).Single(i => i.Id == "obs-settings");
        var thisPc = GoLivePresenter.BuildChecklist(settings, tools, RelayStatus.Initial, remote with { OnAnotherComputer = false }, false, _ => null, Now).Single(i => i.Id == "obs-settings");

        Assert.Equal(new PreflightItem("obs-settings", PreflightState.Warning, "OBS is on another PC. Turn on “Allow OBS on another PC” so it can send its picture here.", "Settings", "/settings"), notAllowed);
        Assert.Equal(new PreflightItem("obs-settings", PreflightState.Info, "OBS is on another PC: run OBS setup once, or check Settings → Stream in OBS on that PC.", "OBS setup", "/obs"), allowed);
        Assert.Equal((PreflightState.Ok, "OBS is sending video to Stream Studio."), (sending.State, sending.Text));
        Assert.Equal((PreflightState.Warning, "Point OBS at Stream Studio before going live."), (thisPc.State, thisPc.Text));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
