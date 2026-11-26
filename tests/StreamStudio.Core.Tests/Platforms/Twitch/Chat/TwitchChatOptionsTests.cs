using StreamStudio.Core.Storage;
using StreamStudio.Core.Platforms.Twitch.Chat;

namespace StreamStudio.Core.Tests.Platforms.Twitch.Chat;

public sealed class TwitchChatOptionsTests
{
    private static readonly Uri Twitch = new("wss://irc-ws.chat.twitch.tv:443");

    [Fact]
    public void HerAppAlwaysUsesTwitch()
    {
        Assert.Equal(Twitch, TwitchChatOptions.ForEnvironment(_ => null).Endpoint);
        // Without a test data root, the stand-in address is ignored.
        Assert.Equal(Twitch, TwitchChatOptions.ForEnvironment(Variables(dataRoot: null, "ws://127.0.0.1:19850/")).Endpoint);
        Assert.Equal(Twitch, TwitchChatOptions.ForEnvironment(Variables(dataRoot: " ", "ws://127.0.0.1:19850/")).Endpoint);
    }

    [Theory]
    [InlineData("ws://127.0.0.1:19850/")]
    [InlineData("ws://[::1]:19851/")]
    public void ATestCopyCanUseAStandInOnThisPc(string address)
    {
        var options = TwitchChatOptions.ForEnvironment(Variables(@"C:\temp\ss-e2e\data", address));

        Assert.Equal(new Uri(address), options.Endpoint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("wss://irc-ws.chat.twitch.tv:443")]
    [InlineData("ws://irc-ws.chat.twitch.tv:80")]
    [InlineData("ws://localhost:19850/")]
    [InlineData("ws://192.168.1.20:19850/")]
    [InlineData("http://127.0.0.1:19850/")]
    [InlineData("wss://127.0.0.1:19850/")]
    public void ATestCopyIgnoresAnythingButAStandInOnThisPc(string? address)
    {
        Assert.Equal(Twitch, TwitchChatOptions.ForEnvironment(Variables(@"C:\temp\ss-e2e\data", address)).Endpoint);
    }

    private static Func<string, string?> Variables(string? dataRoot, string? address) => name => name switch
    {
        AppPaths.DataRootVariable => dataRoot,
        TwitchChatOptions.TestEndpointVariable => address,
        _ => null,
    };
}
