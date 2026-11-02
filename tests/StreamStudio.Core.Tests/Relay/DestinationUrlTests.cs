using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tests.Relay;

public sealed class DestinationUrlTests
{
    [Fact]
    public void BuildPreservesTikTokQueryString()
    {
        var result = DestinationUrl.Build(" rtmp://push.example.com/live/ ", " stream-123?expire=1700000000&sign=abc ", new DestinationSettings { DisplayName = "TikTok", Kind = DestinationKind.TikTok });
        Assert.True(result.Success, result.Error);
        Assert.Equal("rtmp://push.example.com/live/stream-123?expire=1700000000&sign=abc", result.Target);
    }

    [Fact]
    public void CleanRemovesWhitespaceQuotesAndZeroWidthCharacters() => Assert.Equal("rtmps://server/app/key", DestinationUrl.Clean(" \"rtmps://server/\u200Bapp/\nkey\" "));

    [Theory]
    [InlineData("http://example.com/app", "key", "Use an RTMP or RTMPS server address.")]
    [InlineData("rtmp:///app", "key", "Use an RTMP server address with a host name.")]
    [InlineData("rtmp://example.com/app", "", "Paste your Twitch stream key.")]
    public void BuildReturnsFriendlyErrors(string server, string key, string error)
    {
        var result = DestinationUrl.Build(server, key, new DestinationSettings { DisplayName = "Twitch", Kind = DestinationKind.Twitch });
        Assert.False(result.Success);
        Assert.Equal(error, result.Error);
    }

    [Fact]
    public void SplitPastedFullUrlSeparatesServerAndKey()
    {
        var parts = DestinationUrl.SplitPasted("rtmps://live.tiktok.com/live/stream-123?expire=1&sign=fake");
        Assert.Equal("rtmps://live.tiktok.com/live", parts.Server);
        Assert.Equal("stream-123?expire=1&sign=fake", parts.Key);
    }

    [Theory]
    [InlineData("rtmps://SERVER.example/app/", "/folder/key?x=1&y=2", "rtmps://SERVER.example/app/folder/key?x=1&y=2")]
    [InlineData("RTMP://server.example/app", "key/with/slash?raw=yes", "RTMP://server.example/app/key/with/slash?raw=yes")]
    public void BuildHandlesSlashesUppercaseAndVerbatimKeys(string server, string key, string expected)
    {
        var result = DestinationUrl.Build(server, key, new DestinationSettings { DisplayName = "Custom", Kind = DestinationKind.Custom });
        Assert.True(result.Success, result.Error);
        Assert.Equal(expected, result.Target);
    }

    [Theory]
    [InlineData("https://example.com/app")]
    [InlineData("http://example.com/app")]
    [InlineData("rtsp://example.com/app")]
    public void BuildRejectsNonRtmpSchemes(string server)
    {
        var result = DestinationUrl.Build(server, "key", new DestinationSettings { DisplayName = "Custom", Kind = DestinationKind.Custom });
        Assert.False(result.Success);
    }

    [Fact]
    public void BuildWarnsForServerInKeyAndSoftKeyHints()
    {
        var twitch = DestinationUrl.Build("rtmp://live.twitch.tv/app", "not-live", new DestinationSettings { DisplayName = "Twitch", Kind = DestinationKind.Twitch });
        Assert.Contains("Twitch keys usually start with live_.", twitch.Warnings);
        var kick = DestinationUrl.Build("rtmp://kick.example/app", "not-sk", new DestinationSettings { DisplayName = "Kick", Kind = DestinationKind.Kick });
        Assert.Contains("Kick keys usually start with sk_.", kick.Warnings);
        var pasted = DestinationUrl.Build("rtmp://x/app", "rtmp://other/app/key", new DestinationSettings { DisplayName = "Custom", Kind = DestinationKind.Custom });
        Assert.Contains("Looks like you pasted the server into the key box.", pasted.Warnings);
    }
}
