using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Relay;

public sealed class RelaySupervisorTests
{
    [Fact]
    public async Task Backoff_Is_2_5_10_20_30_30()
    {
        var fx = await StartOneDestinationAsync();
        var observed = new List<int>();

        for (var i = 0; i < 6; i++)
        {
            var process = fx.Launcher.DestinationProcesses.Last();
            process.PushStdErr("connection refused");
            process.TriggerExit(1);
            await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Retrying);
            var status = fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok");
            observed.Add((int)Math.Round((status.NextRetryAt!.Value - fx.Time.GetUtcNow()).TotalSeconds));
            fx.Time.Advance(TimeSpan.FromSeconds(observed.Last()));
            await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count > i + 1);
        }

        Assert.Equal([2, 5, 10, 20, 30, 30], observed);
    }

    [Fact]
    public async Task Backoff_ResetsAfterAttemptLive30s()
    {
        var fx = await StartOneDestinationAsync();
        FailLastDestination(fx);
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Retrying);
        fx.Time.Advance(TimeSpan.FromSeconds(2));
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 2);

        var second = fx.Launcher.DestinationProcesses.Last();
        second.PushStdOut("out_time_ms=1000");
        second.PushStdOut("progress=continue");
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Live);
        fx.Time.Advance(TimeSpan.FromSeconds(31));
        second.PushStdErr("connection refused");
        second.TriggerExit(1);
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Retrying);

        var retry = fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok");
        Assert.Equal(2, (int)Math.Round((retry.NextRetryAt!.Value - fx.Time.GetUtcNow()).TotalSeconds));
    }

    [Fact]
    public async Task Backoff_NotResetForShortAttemptAfterLongOne()
    {
        var fx = await StartOneDestinationAsync();
        var first = fx.Launcher.DestinationProcesses.Last();
        first.PushStdOut("out_time_ms=1000");
        first.PushStdOut("progress=continue");
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Live);
        fx.Time.Advance(TimeSpan.FromSeconds(31));
        FailProcess(first);
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Retrying);
        fx.Time.Advance(TimeSpan.FromSeconds(2));
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 2);

        FailLastDestination(fx);
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Retrying);

        var retry = fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok");
        Assert.Equal(5, (int)Math.Round((retry.NextRetryAt!.Value - fx.Time.GetUtcNow()).TotalSeconds));
    }

    [Theory]
    [InlineData("Connection refused secret-value", "reach")]
    [InlineData("Failed to resolve hostname secret-value", "reach")]
    [InlineData("Connection timed out secret-value", "reach")]
    [InlineData("Broken pipe publishing secret-value", "TikTok keys change every session")]
    [InlineData("TLS certificate failed secret-value", "secure")]
    [InlineData("unexpected encoder sadness secret-value", "stopped streaming")]
    public async Task ErrorMapping(string stderr, string expected)
    {
        var fx = await StartOneDestinationAsync();
        fx.Masker.Register("secret-value");

        var process = fx.Launcher.DestinationProcesses.Last();
        process.PushStdErr(stderr);
        process.TriggerExit(1);
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Retrying);

        var status = fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok");
        Assert.Contains(expected, status.LastError!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret-value", status.LastErrorDetail);
        Assert.DoesNotContain("secret-value", status.LastError);
    }

    [Fact]
    public async Task LastError_StaysVisibleWhileReconnecting_ClearedWhenLive()
    {
        var fx = await StartOneDestinationAsync();
        FailLastDestination(fx, "connection refused");
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Retrying);
        var retry = fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok");

        fx.Time.Advance(TimeSpan.FromSeconds(2));
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Connecting);
        var connecting = fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok");
        Assert.Equal(retry.LastError, connecting.LastError);

        fx.Launcher.DestinationProcesses.Last().PushStdOut("out_time_ms=1000");
        fx.Launcher.DestinationProcesses.Last().PushStdOut("progress=continue");
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Live);

        Assert.Null(fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok").LastError);
    }

    [Fact]
    public async Task StartProcessThrows_IsRetrying_NotStuckConnecting()
    {
        var fx = RelayTestFixture.Create(settings: RelayTestFixture.OneDestination(DestinationMode.Copy));
        fx.Secrets.Set(SecretNames.DestinationKey("tiktok"), "key");
        fx.Launcher.ThrowForDestination = new InvalidOperationException("blocked");

        await fx.StartLiveAsync();
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Retrying);

        var status = fx.Engine.Status.Destinations.Single(d => d.Id == "tiktok");
        Assert.Contains("FFmpeg", status.LastError);
    }

    [Theory]
    [InlineData("Error while opening encoder")]
    [InlineData("No capable devices found")]
    [InlineData("Cannot load nvcuda.dll")]
    [InlineData("OpenEncodeSessionEx failed")]
    [InlineData("No device available for encoder")]
    [InlineData("Could not open encoder")]
    public async Task HardwareEncoderFailure_SwitchesToLibx264_AddsCpuWarning_RetriesImmediately(string phrase)
    {
        var fx = RelayTestFixture.Create(settings: RelayTestFixture.OneDestination(DestinationMode.Vertical));
        // Before the encoder change: it starts a background encoder check, which would otherwise find no NVENC.
        fx.Launcher.EncoderProbeExitCodes["h264_nvenc"] = 0;
        fx.Settings.Update(s => s.Relay.Encoder = EncoderPreference.Nvenc);
        fx.Secrets.Set(SecretNames.DestinationKey("tiktok"), "key");

        await fx.StartLiveAsync();
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 1);
        Assert.Contains("h264_nvenc", fx.Launcher.DestinationProcesses[0].Arguments);
        fx.Launcher.DestinationProcesses[0].PushStdErr(phrase);
        fx.Launcher.DestinationProcesses[0].TriggerExit(1);
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count == 2);

        Assert.Contains("libx264", fx.Launcher.DestinationProcesses[1].Arguments);
        Assert.Contains(fx.Engine.Status.Warnings, w => w.Contains("switched to the CPU"));
    }

    [Fact]
    public async Task QuitTimeout_SendsQThenKillsAfterShortGrace()
    {
        var fx = await StartOneDestinationAsync();
        var process = fx.Launcher.DestinationProcesses.Last();

        await fx.Engine.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(process.QuitRequested);
        Assert.True(process.Killed);
    }

    private static async Task<RelayTestFixture> StartOneDestinationAsync()
    {
        var fx = RelayTestFixture.Create(settings: RelayTestFixture.OneDestination(DestinationMode.Copy));
        fx.Secrets.Set(SecretNames.DestinationKey("tiktok"), "key");
        await fx.StartLiveAsync();
        await fx.WaitForDestinationAsync("tiktok", DestinationPhase.Connecting);
        await fx.WaitForAsync(() => fx.Launcher.DestinationProcesses.Count > 0);
        return fx;
    }

    private static void FailLastDestination(RelayTestFixture fx, string line = "connection refused") => FailProcess(fx.Launcher.DestinationProcesses.Last(), line);

    private static void FailProcess(FakeChildProcess process, string line = "connection refused")
    {
        process.PushStdErr(line);
        process.TriggerExit(1);
    }
}
