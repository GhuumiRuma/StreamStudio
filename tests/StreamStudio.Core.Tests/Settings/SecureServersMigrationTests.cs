using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Settings;

/// <summary>
/// 0.8.0 moves Twitch and YouTube servers that still have the old defaults (no secure connection) to the secure ones,
/// once, and keeps everything else she set, including any server she typed herself.
/// </summary>
public sealed class SecureServersMigrationTests : IDisposable
{
    // Her 0.7.0 settings (synthetic): her own OBS sending to Stream Studio on port 1936, Twitch and YouTube on the old
    // defaults, TikTok on its own server, and OBS on another PC allowed.
    private const string Her070Settings = """
        {
          "schemaVersion": 1,
          "firstRunCompleted": true,
          "videoEngine": "ownObs",
          "relay": { "ingestPort": 1936, "allowLanIngest": true, "encoder": "nvenc", "verticalPreset": "light", "obsVideoBitrateKbps": 6000 },
          "obs": { "host": "127.0.0.1", "port": 4455 },
          "destinations": [
            { "id": "twitch", "kind": "twitch", "displayName": "Twitch", "enabled": true, "serverUrl": "rtmp://live.twitch.tv/app", "mode": "copy" },
            { "id": "tiktok", "kind": "tikTok", "displayName": "TikTok", "enabled": true, "serverUrl": "rtmp://push-rtmp.tiktok.example/game/", "mode": "vertical" },
            { "id": "youtube", "kind": "youTube", "displayName": "YouTube", "enabled": false, "serverUrl": "rtmp://a.rtmp.youtube.com/live2", "mode": "copy" },
            { "id": "kick", "kind": "kick", "displayName": "Kick", "enabled": false, "serverUrl": "rtmps://example.global-contribute.live-video.net/app", "mode": "copy" },
            { "id": "custom1", "kind": "custom", "displayName": "My server", "enabled": false, "serverUrl": "rtmp://192.168.1.50/live", "mode": "verticalFit" }
          ]
        }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-settings-secure-" + Guid.NewGuid().ToString("N"));

    private AppPaths Paths => AppPaths.ForRoot(_root);

    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Her070SettingsMoveToTheSecureServersAndKeepEverythingElse()
    {
        var service = Load(Her070Settings);

        AssertHer070Settings(service);
        Assert.Null(service.LoadWarning);
    }

    [Fact]
    public void TheMoveIsSavedWithHerNextChangeAndSurvivesARestart()
    {
        var first = Load(Her070Settings);

        first.Update(s => s.Relay.ObsVideoBitrateKbps = 6000);
        var saved = File.ReadAllText(Paths.SettingsFile);
        var again = new SettingsService(Paths, NullLogger<SettingsService>.Instance);

        Assert.Contains("\"secureServersApplied\": true", saved, StringComparison.Ordinal);
        Assert.DoesNotContain(DestinationSettings.LegacyTwitchDefaultServer, saved, StringComparison.Ordinal);
        AssertHer070Settings(again);
    }

    [Fact]
    public void UntilSheChangesSomethingTheMoveHappensAgainAtEachStart()
    {
        Load(Her070Settings);

        var again = new SettingsService(Paths, NullLogger<SettingsService>.Instance);

        AssertHer070Settings(again);
    }

    [Theory]
    [InlineData("twitch", "rtmp://live-fra.twitch.tv/app")]
    [InlineData("twitch", "rtmp://live.twitch.tv/app/")]
    [InlineData("twitch", "RTMP://LIVE.TWITCH.TV/APP")]
    [InlineData("twitch", "rtmp://live.twitch.tv/app?bandwidthtest=true")]
    [InlineData("twitch", "rtmp://ingest.global-contribute.live-video.net/app")]
    [InlineData("twitch", "rtmp://192.168.1.50/live")]
    [InlineData("youtube", "rtmp://b.rtmp.youtube.com/live2?backup=1")]
    [InlineData("youtube", "rtmp://a.rtmp.youtube.com/live2/")]
    [InlineData("youtube", "rtmp://a.rtmp.youtube.com/live")]
    public void ServersSheTypedHerselfAreNeverChanged(string id, string server)
    {
        var service = Load(Settings((id, server)));

        Assert.Equal(server, Destination(service, id).ServerUrl);
        Assert.True(service.Current.SecureServersApplied);
    }

    [Fact]
    public void TheOldDefaultsAreOnlyMovedForTwitchAndYouTube()
    {
        var service = Load(Settings(
            ("kick", DestinationSettings.LegacyTwitchDefaultServer),
            ("custom1", DestinationSettings.LegacyTwitchDefaultServer),
            ("custom2", DestinationSettings.LegacyYouTubeDefaultServer)));

        Assert.Equal(DestinationSettings.LegacyTwitchDefaultServer, Destination(service, "kick").ServerUrl);
        Assert.Equal(DestinationSettings.LegacyTwitchDefaultServer, Destination(service, "custom1").ServerUrl);
        Assert.Equal(DestinationSettings.LegacyYouTubeDefaultServer, Destination(service, "custom2").ServerUrl);
    }

    [Fact]
    public void SpacesAroundTheOldDefaultAreTidiedFirst()
    {
        var service = Load(Settings(("twitch", "  rtmp://live.twitch.tv/app "), ("youtube", "\trtmp://a.rtmp.youtube.com/live2\n")));

        Assert.Equal(DestinationSettings.TwitchDefaultServer, Destination(service, "twitch").ServerUrl);
        Assert.Equal(DestinationSettings.YouTubeDefaultServer, Destination(service, "youtube").ServerUrl);
    }

    [Fact]
    public void TheMoveHappensOnlyOnce()
    {
        var json = Settings(("twitch", DestinationSettings.LegacyTwitchDefaultServer), ("youtube", DestinationSettings.LegacyYouTubeDefaultServer))
            .Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1, \"secureServersApplied\": true,", StringComparison.Ordinal);

        var service = Load(json);

        Assert.Equal(DestinationSettings.LegacyTwitchDefaultServer, Destination(service, "twitch").ServerUrl);
        Assert.Equal(DestinationSettings.LegacyYouTubeDefaultServer, Destination(service, "youtube").ServerUrl);
    }

    [Fact]
    public void AnOldServerSheChoosesAgainAfterTheMoveIsKept()
    {
        var service = Load(Her070Settings);

        service.Update(s => s.Destinations.Single(d => d.Id == "twitch").ServerUrl = DestinationSettings.LegacyTwitchDefaultServer);
        var again = new SettingsService(Paths, NullLogger<SettingsService>.Instance);

        Assert.Equal(DestinationSettings.LegacyTwitchDefaultServer, Destination(again, "twitch").ServerUrl);
        Assert.Equal(DestinationSettings.YouTubeDefaultServer, Destination(again, "youtube").ServerUrl);
    }

    [Fact]
    public void ANewInstallStartsWithTheSecureServers()
    {
        Paths.EnsureCreated();

        var service = new SettingsService(Paths, NullLogger<SettingsService>.Instance);

        Assert.Equal(DestinationSettings.TwitchDefaultServer, Destination(service, "twitch").ServerUrl);
        Assert.Equal(DestinationSettings.YouTubeDefaultServer, Destination(service, "youtube").ServerUrl);
        Assert.True(service.Current.SecureServersApplied);
        Assert.False(service.Current.Relay.AllowLanIngest);
        Assert.Null(service.Current.Relay.LanPublisherAddress);
    }

    [Fact]
    public void TheDefaultsAreTheOfficialSecureAddresses()
    {
        Assert.Equal("rtmps://ingest.global-contribute.live-video.net/app", DestinationSettings.TwitchDefaultServer);
        Assert.Equal("rtmps://a.rtmps.youtube.com/live2", DestinationSettings.YouTubeDefaultServer);
        Assert.Equal("rtmp://live.twitch.tv/app", DestinationSettings.LegacyTwitchDefaultServer);
        Assert.Equal("rtmp://a.rtmp.youtube.com/live2", DestinationSettings.LegacyYouTubeDefaultServer);

        var defaults = DestinationSettings.CreateDefaults();
        Assert.Equal(DestinationSettings.TwitchDefaultServer, defaults.Single(d => d.Id == "twitch").ServerUrl);
        Assert.Equal(DestinationSettings.YouTubeDefaultServer, defaults.Single(d => d.Id == "youtube").ServerUrl);
        Assert.All(defaults, d => Assert.False(d.Enabled));
        Assert.All(defaults.Where(d => d.ServerUrl.Length > 0), d => Assert.StartsWith("rtmps://", d.ServerUrl, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\"  gaming-pc  \"", "gaming-pc")]
    [InlineData("\"192.168.1.20\"", "192.168.1.20")]
    [InlineData("\"   \"", null)]
    [InlineData("\"\"", null)]
    [InlineData("null", null)]
    public void HerOtherPcsNameIsTidied(string json, string? expected)
    {
        var service = Load($$"""{ "schemaVersion": 1, "relay": { "allowLanIngest": true, "lanPublisherAddress": {{json}} } }""");

        Assert.True(service.Current.Relay.AllowLanIngest);
        Assert.Equal(expected, service.Current.Relay.LanPublisherAddress);
    }

    [Fact]
    public void ANameLongerThanAnyRealOneIsDropped()
    {
        var service = Load($$"""{ "schemaVersion": 1, "relay": { "allowLanIngest": true, "lanPublisherAddress": "{{new string('a', 254)}}" } }""");

        Assert.Null(service.Current.Relay.LanPublisherAddress);
    }

    [Fact]
    public void AllowOBSOnAnotherPcFrom070LoadsWithoutAnOtherPcName()
    {
        var service = Load("""{ "schemaVersion": 1, "videoEngine": "ownObs", "relay": { "allowLanIngest": true, "ingestPort": 1935 }, "obs": { "host": "192.168.1.20", "port": 4455 } }""");

        Assert.Null(service.LoadWarning);
        Assert.True(service.Current.Relay.AllowLanIngest);
        Assert.Null(service.Current.Relay.LanPublisherAddress);
        Assert.Equal("192.168.1.20", service.Current.Obs.Host);
        Assert.Equal(4455, service.Current.Obs.Port);
    }

    private static void AssertHer070Settings(SettingsService service)
    {
        var s = service.Current;
        Assert.True(s.FirstRunCompleted);
        Assert.Equal(VideoEngineKind.OwnObs, s.VideoEngine);
        Assert.True(s.SecureServersApplied);
        Assert.Equal(1936, s.Relay.IngestPort);
        Assert.True(s.Relay.AllowLanIngest);
        Assert.Null(s.Relay.LanPublisherAddress);
        Assert.Equal(EncoderPreference.Nvenc, s.Relay.Encoder);
        Assert.Equal(VerticalPreset.Light, s.Relay.VerticalPreset);
        Assert.Equal(6000, s.Relay.ObsVideoBitrateKbps);
        Assert.Equal("127.0.0.1", s.Obs.Host);
        Assert.Equal(6, s.Destinations.Count);

        var twitch = Destination(service, "twitch");
        Assert.True(twitch.Enabled);
        Assert.Equal(DestinationSettings.TwitchDefaultServer, twitch.ServerUrl);
        Assert.Equal(DestinationMode.Copy, twitch.Mode);

        var tiktok = Destination(service, "tiktok");
        Assert.True(tiktok.Enabled);
        Assert.Equal("rtmp://push-rtmp.tiktok.example/game/", tiktok.ServerUrl);
        Assert.Equal(DestinationMode.Vertical, tiktok.Mode);

        var youtube = Destination(service, "youtube");
        Assert.False(youtube.Enabled);
        Assert.Equal(DestinationSettings.YouTubeDefaultServer, youtube.ServerUrl);

        Assert.Equal("rtmps://example.global-contribute.live-video.net/app", Destination(service, "kick").ServerUrl);

        var custom = Destination(service, "custom1");
        Assert.Equal("My server", custom.DisplayName);
        Assert.Equal("rtmp://192.168.1.50/live", custom.ServerUrl);
        Assert.Equal(DestinationMode.VerticalFit, custom.Mode);
    }

    private static DestinationSettings Destination(SettingsService service, string id) => service.Current.Destinations.Single(d => d.Id == id);

    private static string Settings(params (string Id, string Server)[] servers)
    {
        var destinations = string.Join(",\n", servers.Select(s => $$"""{ "id": "{{s.Id}}", "enabled": true, "serverUrl": {{System.Text.Json.JsonSerializer.Serialize(s.Server)}} }"""));
        return $$"""
            {
              "schemaVersion": 1,
              "destinations": [{{destinations}}]
            }
            """;
    }

    private SettingsService Load(string json)
    {
        var paths = Paths;
        paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, json);
        return new SettingsService(paths, NullLogger<SettingsService>.Instance);
    }
}
