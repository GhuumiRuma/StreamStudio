using System.Globalization;
using System.Net;
using System.Net.Sockets;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Relay;

public sealed class RelayHelperTests
{
    [Fact]
    public void MediaMtxConfigUsesHashesDisablesMoqAndAvoidsDeprecatedKeys()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-relay-unit-" + Guid.NewGuid().ToString("N"));
        var settings = new AppSettings();
        settings.Relay.IngestPort = 19350;
        var config = MediaMtxConfig.Create(settings, AppPaths.ForRoot(root).RuntimeDir, 19997, new MediaMtxRuntimeSecrets("publish-secret", "reader-secret", "api-secret"));
        Assert.Contains("\"moq\":false", config.Text);
        // MediaMTX 1.21 deprecated the per-path "playback" key and runOnReady*. The global playback server defaults to off, so we omit the key.
        Assert.DoesNotContain("\"playback\"", config.Text);
        Assert.DoesNotContain("publish-secret", config.Text);
        Assert.DoesNotContain("reader-secret", config.Text);
        Assert.DoesNotContain("runOnReady", config.Text);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void MediaMtxConfig_takes_TikToks_own_picture_only_from_this_PC_and_lets_the_relay_read_it()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-relay-unit-" + Guid.NewGuid().ToString("N"));
        var settings = new AppSettings();
        settings.Relay.IngestPort = 19350;
        settings.Relay.AllowLanIngest = true;
        var config = MediaMtxConfig.Create(settings, AppPaths.ForRoot(root).RuntimeDir, 19997, new MediaMtxRuntimeSecrets("publish-secret", "reader-secret", "api-secret"));
        using var json = System.Text.Json.JsonDocument.Parse(config.Text);
        var users = json.RootElement.GetProperty("authInternalUsers").EnumerateArray().ToArray();

        var verticalPublisher = Assert.Single(users, u => u.GetProperty("permissions").EnumerateArray().Any(p => p.GetProperty("action").GetString() == "publish" && p.GetProperty("path").GetString() == "vertical"));
        Assert.Equal("publisher", verticalPublisher.GetProperty("user").GetString());
        Assert.Equal(new string?[] { "127.0.0.1/32", "::1/128" }, verticalPublisher.GetProperty("ips").EnumerateArray().Select(i => i.GetString()).ToArray());
        var relay = Assert.Single(users, u => u.GetProperty("user").GetString() == "relay");
        Assert.Equal(new string?[] { "live", "vertical" }, relay.GetProperty("permissions").EnumerateArray().Select(p => p.GetProperty("path").GetString()).ToArray());
        Assert.True(json.RootElement.GetProperty("paths").TryGetProperty("vertical", out _));
        Assert.Equal("rtmp://127.0.0.1:19350/vertical?user=relay&pass=reader-secret", config.VerticalReaderUrl);
        Assert.Equal("rtmp://127.0.0.1:19350/live?user=relay&pass=reader-secret", config.ReaderUrl);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void TikToks_own_picture_is_forwarded_as_it_is_without_an_encoder()
    {
        var dest = new DestinationSettings { Id = "tiktok", DisplayName = "TikTok", Kind = DestinationKind.TikTok, Mode = DestinationMode.Vertical };
        var plan = FfmpegArgs.BuildVerticalCopy("rtmp://127.0.0.1/vertical", dest, "rtmp://dest/live/key", 6000);

        Assert.Equal(FfmpegArgs.CopyEncoder, plan.Encoder);
        Assert.Equal(6000, plan.VideoBitrateKbps);
        Assert.Equal(DestinationMode.Vertical, plan.Mode);
        Assert.Equal("rtmp://127.0.0.1/vertical", plan.Arguments[plan.Arguments.ToList().IndexOf("-i") + 1]);
        Assert.Contains("copy", plan.Arguments);
        Assert.DoesNotContain("-vf", plan.Arguments);
        Assert.DoesNotContain("-c:v", plan.Arguments);
        Assert.DoesNotContain("-c:a", plan.Arguments);
        Assert.Equal("rtmp://dest/live/key", plan.Arguments[^1]);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void FfmpegCopyUsesMapZeroAndCopyCodec()
    {
        var dest = new DestinationSettings { Id = "twitch", DisplayName = "Twitch", Kind = DestinationKind.Twitch, Mode = DestinationMode.Copy };
        var plan = FfmpegArgs.Build("rtmp://127.0.0.1/live", dest, "rtmp://dest/app/key", new RelaySettings(), "libx264");
        Assert.Contains("-map", plan.Arguments);
        Assert.Contains("-c", plan.Arguments);
        Assert.Contains("copy", plan.Arguments);
        Assert.DoesNotContain("-vf", plan.Arguments);
        Assert.DoesNotContain("-c:v", plan.Arguments);
        Assert.Equal(0, plan.VideoBitrateKbps);
    }

    [Fact]
    public void FfmpegVerticalCapsBitrateAndUsesNvenc()
    {
        var dest = new DestinationSettings { Id = "tiktok", DisplayName = "TikTok", Kind = DestinationKind.TikTok, Mode = DestinationMode.Vertical };
        var relay = new RelaySettings { ObsVideoBitrateKbps = 4500, VerticalPreset = VerticalPreset.Best };
        var plan = FfmpegArgs.Build("rtmp://127.0.0.1/live", dest, "rtmp://dest/live/stream-123", relay, "h264_nvenc", new IngestInfo("H264", 1920, 1080, "MPEG-4 Audio", 1));
        Assert.Equal(4500, plan.VideoBitrateKbps);
        Assert.Contains("h264_nvenc", plan.Arguments);
        Assert.Contains("scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920,setsar=1", plan.Arguments);
    }

    [Fact]
    public void FfmpegLightVerticalFitAndEncoderFlagsAreBuilt()
    {
        var dest = new DestinationSettings { Id = "tiktok", DisplayName = "TikTok", Kind = DestinationKind.TikTok, Mode = DestinationMode.VerticalFit };
        var relay = new RelaySettings { VerticalPreset = VerticalPreset.Light, ObsVideoBitrateKbps = 8000 };
        var plan = FfmpegArgs.Build("rtmp://in/live", dest, "rtmp://out/live/key", relay, "h264_amf");
        Assert.Equal(3000, plan.VideoBitrateKbps);
        Assert.Contains("scale=720", string.Join(' ', plan.Arguments));
        Assert.Contains("boxblur", string.Join(' ', plan.Arguments));
        Assert.Contains("h264_amf", plan.Arguments);
        Assert.Contains("-rc", plan.Arguments);
    }

    [Theory]
    [InlineData("h264_nvenc", "-forced-idr")]
    [InlineData("h264_qsv", "h264_qsv")]
    [InlineData("libx264", "nal-hrd=cbr")]
    public void FfmpegEncoderSpecificFlags(string encoder, string expected)
    {
        var dest = new DestinationSettings { Id = "tiktok", DisplayName = "TikTok", Kind = DestinationKind.TikTok, Mode = DestinationMode.Vertical };
        var plan = FfmpegArgs.Build("rtmp://in/live", dest, "rtmp://out/live/key", new RelaySettings(), encoder);
        Assert.Contains(expected, plan.Arguments);
    }

    [Fact]
    public void ProgressParserReadsSpeedBitrateAndOutputTime()
    {
        var parser = new FfmpegProgressParser();
        Assert.Null(parser.AddLine("bitrate=1234.5kbits/s"));
        Assert.Null(parser.AddLine("out_time_us=2000000"));
        Assert.Null(parser.AddLine("speed=1.25x"));
        var progress = parser.AddLine("progress=continue");
        Assert.NotNull(progress);
        Assert.Equal(1234.5, progress.BitrateKbps);
        Assert.Equal(1.25, progress.Speed);
        Assert.Equal(TimeSpan.FromSeconds(2), progress.OutputTime);
    }

    [Fact]
    public void BandwidthEstimateShowsDestinationSum()
    {
        var settings = new AppSettings();
        settings.Destinations[0].Enabled = true;
        settings.Destinations[1].Enabled = true;
        settings.Destinations[1].Mode = DestinationMode.Vertical;
        var engine = RelayEngineFactory.Create(settings);
        var estimate = engine.EstimateBandwidth(settings);
        Assert.Equal(12320, estimate.TotalKbps);
        Assert.Contains("2 platforms", estimate.Summary);
    }

    [Fact]
    public void ObsStreamKeyExistsBeforeToolsAreReady()
    {
        var engine = RelayEngineFactory.Create(new AppSettings());
        Assert.Matches("live\\?user=publisher&pass=.{32,}", engine.ObsStreamKey);
    }

    [Fact]
    public void RelayApiPortIsPinnedOnlyInATestCopy()
    {
        var pinned = Enumerable.Range(19600, 100).First(IsFreeLoopbackPort);
        var text = pinned.ToString(CultureInfo.InvariantCulture);
        Func<string, string?> Environment(string? dataRoot, string? port) => name =>
            name == AppPaths.DataRootVariable ? dataRoot : name == RelayEngine.TestApiPortVariable ? port : null;

        // Her real app has no data root of its own: the pin is ignored and the OS picks a free port.
        Assert.NotEqual(pinned, RelayEngine.ChooseApiPort(Environment(null, text)));
        Assert.Equal(pinned, RelayEngine.ChooseApiPort(Environment(@"C:\test-root", text)));
        Assert.InRange(RelayEngine.ChooseApiPort(Environment(@"C:\test-root", "80")), 1024, 65535);
        Assert.InRange(RelayEngine.ChooseApiPort(Environment(@"C:\test-root", "not a port")), 1024, 65535);

        var busy = new TcpListener(IPAddress.Loopback, pinned);
        busy.Start();
        try
        {
            Assert.NotEqual(pinned, RelayEngine.ChooseApiPort(Environment(@"C:\test-root", text)));
        }
        finally
        {
            busy.Stop();
        }
    }

    private static bool IsFreeLoopbackPort(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
