using System.Net;
using System.Text.Json;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Relay;

/// <summary>
/// Who may send the picture to the relay, and whether a second sender can push hers off, in both of "Allow OBS on
/// another PC"'s modes.
/// </summary>
public sealed class MediaMtxPublisherRulesTests : IDisposable
{
    private const int IngestPort = 19350;
    private const int ApiPort = 19997;
    private static readonly MediaMtxRuntimeSecrets Secrets = new("publish-synthetic", "reader-synthetic", "api-synthetic");
    private static readonly string[] ThisPcOnly = ["127.0.0.1/32", "::1/128"];
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "test-runs", "ss-mediamtx-rules-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ThisPcOnly_ListensOnThisPcAndLetsOnlyThisPcSend()
    {
        var config = Create(new MediaMtxIngestOptions(IngestPort, OnHomeNetwork: false, []));
        using var json = JsonDocument.Parse(config.Text);
        var root = json.RootElement;

        Assert.Equal($"127.0.0.1:{IngestPort}", root.GetProperty("rtmpAddress").GetString());
        Assert.Equal(ThisPcOnly, Ips(LivePublisher(root)));
        Assert.Equal(ThisPcOnly, Ips(VerticalPublisher(root)));
        AssertHelpersStayOnThisPc(root);
    }

    [Fact]
    public void ThisPcOnly_KeepsMediaMtxsDefaultSoAReconnectingSenderReplacesItsStalledSelf()
    {
        var config = Create(new MediaMtxIngestOptions(IngestPort, OnHomeNetwork: false, []));
        using var json = JsonDocument.Parse(config.Text);

        Assert.False(json.RootElement.GetProperty("paths").GetProperty(MediaMtxConfig.LivePath).TryGetProperty("overridePublisher", out _));
        Assert.DoesNotContain("overridePublisher", config.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void HomeNetwork_ListensOnTheNetworkButLetsOnlyHerTwoPcsSend()
    {
        var config = Create(new MediaMtxIngestOptions(IngestPort, OnHomeNetwork: true, [IPAddress.Parse("192.168.1.30"), IPAddress.Parse("fe80::9")]));
        using var json = JsonDocument.Parse(config.Text);
        var root = json.RootElement;

        Assert.Equal($"0.0.0.0:{IngestPort}", root.GetProperty("rtmpAddress").GetString());
        // 0.0.0.0 takes addresses like 192.168.1.30 only, so an IPv6 address is never let in.
        Assert.Equal(["127.0.0.1/32", "::1/128", "192.168.1.30/32"], Ips(LivePublisher(root)));
        Assert.Equal(ThisPcOnly, Ips(VerticalPublisher(root)));
        AssertHelpersStayOnThisPc(root);
    }

    [Fact]
    public void HomeNetwork_BeforeHerOtherPcIsFound_LetsOnlyThisPcSend()
    {
        var config = Create(new MediaMtxIngestOptions(IngestPort, OnHomeNetwork: true, []));
        using var json = JsonDocument.Parse(config.Text);

        Assert.Equal($"0.0.0.0:{IngestPort}", json.RootElement.GetProperty("rtmpAddress").GetString());
        Assert.Equal(ThisPcOnly, Ips(LivePublisher(json.RootElement)));
    }

    [Fact]
    public void HomeNetwork_ASecondSenderCantPushHerPictureOff()
    {
        var config = Create(new MediaMtxIngestOptions(IngestPort, OnHomeNetwork: true, [IPAddress.Parse("192.168.1.30")]));
        using var json = JsonDocument.Parse(config.Text);
        var paths = json.RootElement.GetProperty("paths");

        Assert.False(paths.GetProperty(MediaMtxConfig.LivePath).GetProperty("overridePublisher").GetBoolean());
        Assert.Equal("publisher", paths.GetProperty(MediaMtxConfig.LivePath).GetProperty("source").GetString());
        // TikTok's own picture only ever comes from this PC (the built-in engine), so it keeps MediaMTX's default.
        Assert.False(paths.GetProperty(MediaMtxConfig.VerticalPath).TryGetProperty("overridePublisher", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothModes_KeepEveryPasswordOutOfTheFileAndReadOnThisPc(bool onHomeNetwork)
    {
        var config = Create(new MediaMtxIngestOptions(IngestPort, onHomeNetwork, onHomeNetwork ? [IPAddress.Parse("192.168.1.30")] : []));

        Assert.DoesNotContain(Secrets.PublishKey, config.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secrets.ReaderPassword, config.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secrets.ApiPassword, config.Text, StringComparison.Ordinal);
        Assert.Contains(MediaMtxConfig.HashPassword(Secrets.PublishKey), config.Text, StringComparison.Ordinal);
        Assert.Contains("\"rtmpEncryption\":\"no\"", config.Text, StringComparison.Ordinal);
        Assert.StartsWith($"rtmp://127.0.0.1:{IngestPort}/live?", config.ReaderUrl, StringComparison.Ordinal);
        Assert.StartsWith($"rtmp://127.0.0.1:{IngestPort}/vertical?", config.VerticalReaderUrl, StringComparison.Ordinal);
        Assert.Equal($"http://127.0.0.1:{ApiPort}", config.ApiBaseUrl);
        Assert.Equal(config.Text, File.ReadAllText(config.ConfigPath));
        Assert.False(File.Exists(config.ConfigPath + ".tmp"));
    }

    [Fact]
    public void Options_FromSettings_StartWithOnlyThisPcBeforeTheLookup()
    {
        var settings = new AppSettings();
        settings.Relay.IngestPort = IngestPort;
        settings.Relay.AllowLanIngest = true;
        settings.Relay.LanPublisherAddress = "192.168.1.30";

        var options = MediaMtxIngestOptions.From(settings);

        Assert.Equal(IngestPort, options.IngestPort);
        Assert.True(options.OnHomeNetwork);
        Assert.Empty(options.OtherPcAddresses);
    }

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, true)]
    [InlineData(true, VideoEngineKind.OwnObs, true)]
    [InlineData(true, VideoEngineKind.BuiltIn, false)]
    public void Options_FromSettings_ListenOnTheNetworkOnlyForHerOwnObs(bool allowed, VideoEngineKind? engine, bool onHomeNetwork)
    {
        var settings = new AppSettings { VideoEngine = engine };
        settings.Relay.IngestPort = IngestPort;
        settings.Relay.AllowLanIngest = allowed;

        var config = MediaMtxConfig.Create(settings, _root, ApiPort, Secrets);
        using var json = JsonDocument.Parse(config.Text);

        Assert.Equal(onHomeNetwork, MediaMtxIngestOptions.From(settings).OnHomeNetwork);
        Assert.Equal((onHomeNetwork ? "0.0.0.0:" : "127.0.0.1:") + IngestPort, json.RootElement.GetProperty("rtmpAddress").GetString());
        Assert.Equal(onHomeNetwork, config.Text.Contains("overridePublisher", StringComparison.Ordinal));
    }

    private MediaMtxConfigDocument Create(MediaMtxIngestOptions options) => MediaMtxConfig.Create(options, _root, ApiPort, Secrets);

    private static JsonElement LivePublisher(JsonElement root) => UserFor(root, "publish", MediaMtxConfig.LivePath);

    private static JsonElement VerticalPublisher(JsonElement root) => UserFor(root, "publish", MediaMtxConfig.VerticalPath);

    private static JsonElement UserFor(JsonElement root, string action, string path) =>
        Assert.Single(
            root.GetProperty("authInternalUsers").EnumerateArray(),
            u => u.GetProperty("permissions").EnumerateArray().Any(p => p.GetProperty("action").GetString() == action && p.TryGetProperty("path", out var value) && value.GetString() == path));

    private static string[] Ips(JsonElement user) => [.. user.GetProperty("ips").EnumerateArray().Select(i => i.GetString() ?? string.Empty)];

    // Reading the picture and the control API are for Stream Studio on this PC only, in both modes.
    private static void AssertHelpersStayOnThisPc(JsonElement root)
    {
        Assert.Equal($"127.0.0.1:{ApiPort}", root.GetProperty("apiAddress").GetString());
        var users = root.GetProperty("authInternalUsers").EnumerateArray().ToArray();
        Assert.Equal(4, users.Length);
        foreach (var name in new[] { "relay", "studio" })
        {
            var user = Assert.Single(users, u => u.GetProperty("user").GetString() == name);
            Assert.Equal(ThisPcOnly, Ips(user));
        }

        Assert.All(
            users.Where(u => u.GetProperty("permissions").EnumerateArray().Any(p => p.GetProperty("action").GetString() is "read" or "api")),
            u => Assert.NotEqual("publisher", u.GetProperty("user").GetString()));
    }
}
