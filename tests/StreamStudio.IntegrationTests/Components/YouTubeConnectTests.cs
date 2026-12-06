using StreamStudio.App.Components.Pages;
using StreamStudio.Core.Platforms;

namespace StreamStudio.IntegrationTests.Components;

public sealed class YouTubeConnectTests
{
    [Theory]
    [InlineData(ChannelConnection.NotSetUp, ChannelConnection.NotSetUp, false)]
    [InlineData(ChannelConnection.NotConnected, ChannelConnection.NotConnected, false)]
    [InlineData(ChannelConnection.NeedsReconnect, ChannelConnection.NeedsReconnect, false)]
    [InlineData(ChannelConnection.Connecting, ChannelConnection.Connected, false)]
    [InlineData(ChannelConnection.Connecting, ChannelConnection.NotConnected, true)]
    [InlineData(ChannelConnection.Connected, ChannelConnection.NeedsReconnect, true)]
    public void Saved_credentials_are_restored_only_after_leaving_an_active_connection(
        ChannelConnection previous,
        ChannelConnection current,
        bool expected)
    {
        Assert.Equal(expected, YouTubeConnect.ShouldRestoreCredentials(previous, current));
    }
}
