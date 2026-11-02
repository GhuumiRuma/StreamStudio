using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Relay;

/// <summary>
/// With the built-in engine, TikTok gets the engine's own vertical picture (her TikTok layout), and the relay only
/// forwards it. It falls back to the middle of the normal picture, as before, when that can't work.
/// </summary>
public sealed class RelayVerticalPictureTests
{
    private static AppSettings BuiltIn(DestinationMode tiktokMode, Action<AppSettings>? mutate = null) => RelayTestFixture.DefaultSettings(s =>
    {
        s.VideoEngine = VideoEngineKind.BuiltIn;
        s.Destinations =
        [
            new() { Id = "tiktok", Kind = DestinationKind.TikTok, DisplayName = "TikTok", Enabled = true, ServerUrl = "rtmp://example/live", Mode = tiktokMode },
        ];
        mutate?.Invoke(s);
    });

    private static RelayTestFixture WithKey(AppSettings settings, bool attachPicture = true)
    {
        var fx = RelayTestFixture.Create(settings, attachPicture: attachPicture);
        fx.Secrets.Set(SecretNames.DestinationKey("tiktok"), "tiktok-key");
        return fx;
    }

    private static string Input(FakeChildProcess process) => process.Arguments[process.Arguments.ToList().IndexOf("-i") + 1];

    private static bool IsReencode(FakeChildProcess process) => process.Arguments.Contains("-c:v");

    [Theory]
    [InlineData(EncoderPreference.X264, "x264")]
    [InlineData(EncoderPreference.Auto, "auto")]
    [InlineData(EncoderPreference.Nvenc, "nvenc")]
    [InlineData(EncoderPreference.Qsv, null)]
    [InlineData(EncoderPreference.Amf, null)]
    public void The_engine_makes_TikToks_picture_with_the_encoder_she_chose_when_it_can(EncoderPreference preference, string? expected)
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical, s => s.Relay.Encoder = preference));

        var plan = fx.Engine.PlanVerticalPicture();

        Assert.Equal(expected, plan?.Encoder);
        if (plan is not null)
        {
            Assert.Equal((1080, 1920, 60), (plan.Width, plan.Height, plan.MaxFps));
            Assert.Equal(FfmpegArgs.VerticalBitrateKbps(fx.Settings.Current.Relay), plan.BitrateKbps);
            Assert.StartsWith("vertical?user=publisher&pass=", plan.Key, StringComparison.Ordinal);
            Assert.Equal(fx.Engine.VerticalStreamKey, plan.Key);
            Assert.DoesNotContain(plan.Key, plan.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_Light_size_is_720x1280_at_up_to_30_frames_a_second()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical, s => s.Relay.VerticalPreset = VerticalPreset.Light));

        var plan = fx.Engine.PlanVerticalPicture();

        Assert.NotNull(plan);
        Assert.Equal((720, 1280, 30), (plan.Width, plan.Height, plan.MaxFps));
        Assert.Equal(30, plan.ToJson()["maxFps"]!.GetValue<int>());
    }

    [Fact]
    public void The_Best_size_is_1080x1920_at_up_to_60_frames_a_second_what_TikTok_LIVE_recommends()
    {
        var plan = WithKey(BuiltIn(DestinationMode.Vertical)).Engine.PlanVerticalPicture();

        Assert.NotNull(plan);
        Assert.Equal(60, VerticalPicturePlan.TikTokMaxFps);
        Assert.Equal((1080, 1920, VerticalPicturePlan.TikTokMaxFps), (plan.Width, plan.Height, plan.MaxFps));
        Assert.Equal(60, plan.ToJson()["maxFps"]!.GetValue<int>());
        Assert.Contains("up to 60 fps", plan.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1280, 720, VerticalPreset.Best, 720, 1280, 60)]
    [InlineData(1280, 720, VerticalPreset.Light, 720, 1280, 30)]
    [InlineData(1920, 1080, VerticalPreset.Best, 1080, 1920, 60)]
    [InlineData(2560, 1440, VerticalPreset.Best, 1080, 1920, 60)]
    public async Task While_Twitchs_picture_is_below_1080p_TikToks_picture_is_the_Light_size_so_its_never_sharper_than_Twitch(
        int twitchWidth, int twitchHeight, VerticalPreset preset, int width, int height, int maxFps)
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical, s => s.Relay.VerticalPreset = preset));

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        fx.Api.Live = RelayTestFixture.Live(width: twitchWidth, height: twitchHeight);
        fx.Time.Advance(TimeSpan.FromSeconds(1));
        await fx.WaitForPhaseAsync(RelayPhase.Live);
        await fx.WaitForConnectingProcessAsync("tiktok");

        var start = Assert.Single(fx.Picture.Starts);
        Assert.Equal((width, height, maxFps), (start.Width, start.Height, start.MaxFps));
        Assert.Equal(FfmpegArgs.VerticalBitrateKbps(fx.Settings.Current.Relay), start.BitrateKbps);
        Assert.False(IsReencode(Assert.Single(fx.Launcher.DestinationProcesses)));
    }

    public static TheoryData<string, VerticalPreset> EveryQualityAndTikTokSize()
    {
        var data = new TheoryData<string, VerticalPreset>();
        foreach (var quality in ObsQualityPreset.All)
        {
            data.Add(quality.Id, VerticalPreset.Best);
            data.Add(quality.Id, VerticalPreset.Light);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryQualityAndTikTokSize))]
    public async Task TikToks_picture_is_never_sharper_smoother_or_higher_in_bitrate_than_Twitchs(string qualityId, VerticalPreset tiktok)
    {
        var quality = ObsQualityPreset.Find(qualityId)!;
        var fx = WithKey(BuiltIn(DestinationMode.Vertical, s =>
        {
            s.Relay.VerticalPreset = tiktok;
            s.Relay.ObsVideoBitrateKbps = quality.BitrateKbps;
        }));
        var twitchWidth = quality.Height * 16 / 9;

        await fx.Engine.StartAsync(TestContext.Current.CancellationToken);
        fx.Api.Live = RelayTestFixture.Live(width: twitchWidth, height: quality.Height);
        fx.Time.Advance(TimeSpan.FromSeconds(1));
        await fx.WaitForPhaseAsync(RelayPhase.Live);
        await fx.WaitForConnectingProcessAsync("tiktok");

        var plan = Assert.Single(fx.Picture.Starts);
        var because = $"{quality.Title} with TikTok {tiktok}: {plan}";
        Assert.True((long)plan.Width * plan.Height <= (long)twitchWidth * quality.Height, because);
        Assert.True(Math.Min(plan.Width, plan.Height) <= quality.Height, because);
        Assert.True(plan.MaxFps is > 0 and <= VerticalPicturePlan.TikTokMaxFps, because);
        Assert.True(plan.BitrateKbps <= quality.BitrateKbps, because);
    }

    [Fact]
    public void There_is_no_picture_to_make_with_her_own_OBS_without_a_ready_middle_destination_or_without_the_engine()
    {
        Assert.Null(WithKey(BuiltIn(DestinationMode.Vertical, s => s.VideoEngine = VideoEngineKind.OwnObs)).Engine.PlanVerticalPicture());
        Assert.Null(WithKey(BuiltIn(DestinationMode.Vertical, s => s.VideoEngine = null)).Engine.PlanVerticalPicture());
        Assert.Null(WithKey(BuiltIn(DestinationMode.VerticalFit)).Engine.PlanVerticalPicture());
        Assert.Null(WithKey(BuiltIn(DestinationMode.Copy)).Engine.PlanVerticalPicture());
        Assert.Null(WithKey(BuiltIn(DestinationMode.Vertical, s => s.Destinations[0].Enabled = false)).Engine.PlanVerticalPicture());
        Assert.Null(WithKey(BuiltIn(DestinationMode.Vertical, s => s.Destinations[0].ServerUrl = " ")).Engine.PlanVerticalPicture());
        Assert.Null(WithKey(BuiltIn(DestinationMode.Vertical), attachPicture: false).Engine.PlanVerticalPicture());
        Assert.Null(RelayTestFixture.Create(BuiltIn(DestinationMode.Vertical)).Engine.PlanVerticalPicture());
    }

    [Fact]
    public async Task TikTok_forwards_the_engines_picture_and_Twitch_copies_so_the_relay_encodes_nothing()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical, s => s.Destinations.Add(
            new() { Id = "twitch", Kind = DestinationKind.Twitch, DisplayName = "Twitch", Enabled = true, ServerUrl = DestinationSettings.TwitchDefaultServer, Mode = DestinationMode.Copy })));
        fx.Secrets.Set(SecretNames.DestinationKey("twitch"), "twitch-key");

        await fx.StartLiveAsync();
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 2);

        Assert.All(fx.Launcher.DestinationProcesses, p => Assert.False(IsReencode(p), string.Join(' ', p.Arguments)));
        var tiktok = fx.Launcher.DestinationProcesses.Single(p => p.SendsToKey("tiktok-key"));
        Assert.Contains("/vertical?user=relay", Input(tiktok), StringComparison.Ordinal);
        var twitch = fx.Launcher.DestinationProcesses.Single(p => p.SendsToKey("twitch-key"));
        Assert.Contains("/live?user=relay", Input(twitch), StringComparison.Ordinal);
        Assert.Single(fx.Picture.Starts);
        Assert.True(fx.Picture.On);
        Assert.Empty(fx.Picture.ProcessesAtStop);
        await fx.WaitForAsync(() => fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok").Encoder == FfmpegArgs.CopyEncoder);
    }

    [Fact]
    public async Task When_the_engine_cant_start_the_picture_TikTok_gets_the_middle_and_the_picture_stops_first()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical));
        fx.Picture.Accept = false;

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("tiktok");

        var process = Assert.Single(fx.Launcher.DestinationProcesses);
        Assert.True(IsReencode(process));
        Assert.Contains("/live?user=relay", Input(process), StringComparison.Ordinal);
        Assert.Single(fx.Picture.Starts);
        Assert.Equal(0, fx.Picture.ProcessesAtStop[0]);
        await fx.WaitForAsync(() => fx.Engine.Status.Warnings.Any(w => w.Contains("TikTok shows the middle of your picture for the rest of this stream, including any chat in it,", StringComparison.Ordinal)));
        // A status built by the 1-second poll just before the switch can land just after it, so wait for the next one.
        await fx.WaitForAsync(() => fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok").Encoder == "libx264");
    }

    [Fact]
    public async Task When_the_picture_never_reaches_the_relay_TikTok_gets_the_middle_after_ten_seconds()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical));
        fx.Picture.Arrives = false;

        await fx.StartLiveAsync();
        await fx.WaitForAsync(() => fx.Picture.Starts.Count == 1);
        Assert.Empty(fx.Launcher.DestinationProcesses);
        fx.Time.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Empty(fx.Launcher.DestinationProcesses);
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 1, TimeSpan.FromSeconds(1));

        Assert.True(IsReencode(fx.Launcher.DestinationProcesses[0]));
        Assert.Equal(0, fx.Picture.ProcessesAtStop[0]);
        Assert.False(fx.Picture.On);
    }

    [Fact]
    public async Task When_the_picture_stops_mid_stream_it_is_asked_for_again_and_given_up_after_three_asks()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical));
        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("tiktok");
        var first = Assert.Single(fx.Launcher.DestinationProcesses);

        // The engine's picture stops, so FFmpeg's input ends.
        fx.Api.Vertical = null;
        first.TriggerExit(1);
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 2, TimeSpan.FromSeconds(1));
        Assert.Equal(2, fx.Picture.Starts.Count);
        Assert.False(IsReencode(fx.Launcher.DestinationProcesses[1]));

        // It stops again and doesn't come back.
        fx.Picture.Arrives = false;
        fx.Api.Vertical = null;
        fx.Launcher.DestinationProcesses[1].TriggerExit(1);
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 3, TimeSpan.FromSeconds(1));

        Assert.Equal(RelayEngine.MaxVerticalPictureAsks, fx.Picture.Starts.Count);
        Assert.True(IsReencode(fx.Launcher.DestinationProcesses[2]));
        Assert.False(fx.Picture.On);
        Assert.Equal(2, fx.Picture.ProcessesAtStop[^1]);

        // The re-encode keeps going for the rest of the stream, without asking again.
        fx.Launcher.DestinationProcesses[2].TriggerExit(1);
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 4, TimeSpan.FromSeconds(1));
        Assert.True(IsReencode(fx.Launcher.DestinationProcesses[3]));
        Assert.Equal(RelayEngine.MaxVerticalPictureAsks, fx.Picture.Starts.Count);
    }

    [Fact]
    public async Task With_the_blurred_fit_TikTok_re_encodes_and_a_picture_the_engine_may_remember_stops_first()
    {
        var fx = WithKey(BuiltIn(DestinationMode.VerticalFit));

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("tiktok");

        var process = Assert.Single(fx.Launcher.DestinationProcesses);
        Assert.Contains("boxblur", string.Join(' ', process.Arguments), StringComparison.Ordinal);
        Assert.Empty(fx.Picture.Starts);
        Assert.Equal(0, fx.Picture.ProcessesAtStop[0]);
    }

    [Fact]
    public async Task With_her_own_OBS_TikTok_gets_the_middle_as_before_and_the_engine_is_never_asked()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical, s => s.VideoEngine = VideoEngineKind.OwnObs));

        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("tiktok");
        fx.Api.Live = null;
        fx.Time.Advance(TimeSpan.FromSeconds(1));
        await fx.WaitForPhaseAsync(RelayPhase.WaitingForObs);

        Assert.True(IsReencode(Assert.Single(fx.Launcher.DestinationProcesses)));
        Assert.Empty(fx.Picture.Starts);
        Assert.Empty(fx.Picture.ProcessesAtStop);
        Assert.Equal(0, fx.Api.VerticalCalls);
    }

    [Fact]
    public async Task Ending_the_stream_stops_the_picture()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical));
        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("tiktok");
        Assert.True(fx.Picture.On);

        fx.Api.Live = null;
        fx.Time.Advance(TimeSpan.FromSeconds(1));
        await fx.WaitForPhaseAsync(RelayPhase.WaitingForObs);

        Assert.False(fx.Picture.On);
        Assert.Single(fx.Picture.ProcessesAtStop);
    }

    [Fact]
    public async Task Apply_now_asks_for_the_picture_again_with_her_new_size()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical));
        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("tiktok");

        fx.Settings.Update(s => s.Relay.VerticalPreset = VerticalPreset.Light);
        await fx.Engine.ApplyNowAsync("tiktok", TestContext.Current.CancellationToken);
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 2);

        Assert.Equal(2, fx.Picture.Starts.Count);
        Assert.Equal((720, 1280, 30), (fx.Picture.Starts[1].Width, fx.Picture.Starts[1].Height, fx.Picture.Starts[1].MaxFps));
        Assert.False(IsReencode(fx.Launcher.DestinationProcesses[1]));
        Assert.True(fx.Picture.On);
    }

    [Fact]
    public async Task Turning_TikTok_off_mid_stream_stops_the_picture_and_turning_it_on_brings_it_back()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical));
        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("tiktok");

        fx.Settings.Update(s => s.Destinations.Single().Enabled = false);
        await fx.Engine.ApplyNowAsync("tiktok", TestContext.Current.CancellationToken);
        Assert.False(fx.Picture.On);

        fx.Settings.Update(s => s.Destinations.Single().Enabled = true);
        await fx.Engine.ApplyNowAsync("tiktok", TestContext.Current.CancellationToken);
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 2);
        Assert.True(fx.Picture.On);
        Assert.False(IsReencode(fx.Launcher.DestinationProcesses[1]));
    }

    [Fact]
    public async Task Switching_TikTok_to_the_blurred_fit_mid_stream_stops_the_picture_before_the_re_encode()
    {
        var fx = WithKey(BuiltIn(DestinationMode.Vertical));
        await fx.StartLiveAsync();
        await fx.WaitForConnectingProcessAsync("tiktok");

        fx.Settings.Update(s => s.Destinations.Single().Mode = DestinationMode.VerticalFit);
        await fx.Engine.ApplyNowAsync("tiktok", TestContext.Current.CancellationToken);
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 2);

        Assert.False(fx.Picture.On);
        Assert.Equal(1, fx.Picture.ProcessesAtStop[0]);
        Assert.True(IsReencode(fx.Launcher.DestinationProcesses[1]));
    }
}
