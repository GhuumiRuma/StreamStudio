using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// 0.7.0's Sharp and smooth (1080p, 60 frames a second, 6000 kbps) live with the built-in engine, with TikTok's Best
/// picture following Twitch (1080x1920, up to 60 frames a second), both to the test server on 127.0.0.1. Same phases and
/// opt-ins as the live editing test, and it never starts while anyone on this PC is live.
/// </summary>
public sealed partial class LayoutEditorPerfTests
{
    private static readonly LiveSetup SharpAndSmooth = new(
        "Sharp and smooth while live",
        "the Sharp and smooth test",
        "ss07-perf-",
        ObsQualityPreset.SharpSmooth.Height,
        ObsQualityPreset.SharpSmooth.Fps,
        ObsQualityPreset.SharpSmooth.BitrateKbps,
        1080,
        1920,
        FfmpegArgs.VerticalBitrateKbps(new RelaySettings { VerticalPreset = VerticalPreset.Best, ObsVideoBitrateKbps = ObsQualityPreset.SharpSmooth.BitrateKbps }),
        VerticalPicturePlan.TikTokMaxFps);

    [Fact(Timeout = 900000)]
    public async Task SharpAndSmoothDropsNoFrames()
    {
        // TikTok's picture is never better than Twitch's: no sharper, no smoother and no more data.
        Assert.True(SharpAndSmooth.TikTokWidth <= SharpAndSmooth.TwitchHeight, "TikTok's picture would be sharper than Twitch's.");
        Assert.True(SharpAndSmooth.TikTokMaxFps <= SharpAndSmooth.TwitchFps, "TikTok's picture would be smoother than Twitch's.");
        Assert.True(SharpAndSmooth.TikTokKbps <= SharpAndSmooth.TwitchKbps, "TikTok's picture would use more data than Twitch's.");

        var result = await RunLiveAsync(SharpAndSmooth, TestContext.Current.CancellationToken);
        Assert.Equal(3, result.Phases.Count);
        foreach (var phase in result.Phases)
        {
            Assert.True(phase.ActiveFps > 58, Invariant($"{phase.Name}: the engine should keep 60 fps while live, but averaged {phase.ActiveFps:0.0}."));
            Assert.True(phase.Lagged + phase.EncoderSkipped + phase.Dropped == 0,
                Invariant($"{phase.Name}: {phase.Lagged} frames lagged, {phase.EncoderSkipped} were skipped by the encoder and {phase.Dropped} were dropped on the way out."));
            Assert.True(phase.TwitchKbps > 0 && phase.TikTokKbps > 0, Invariant($"{phase.Name}: Twitch sent {phase.TwitchKbps:0} kbps and TikTok {phase.TikTokKbps:0} kbps."));
            if (phase.Drag is { } drag)
            {
                Assert.True(drag.Moves > 0, $"{phase.Name}: nothing moved.");
                Assert.True(drag.Failures == 0, Invariant($"{phase.Name}: {drag.Failures} of {drag.Moves} moves failed, the first with: {drag.FirstFailure}"));
            }
        }

        var tiktok = result.TikTok ?? throw new Xunit.Sdk.XunitException("The engine's log has no frame counts for TikTok's stream.");
        Assert.True(tiktok.Sent > 0, "TikTok's stream sent no frames.");
        Assert.True(tiktok.Lagged + tiktok.Dropped == 0, Invariant($"While TikTok's stream was live, {tiktok.Lagged} frames lagged and {tiktok.Dropped} were dropped on the way out."));
        Assert.True(result.EncodingLag == 0, Invariant($"{result.EncodingLag} frames were skipped because an encoder fell behind."));
    }
}
