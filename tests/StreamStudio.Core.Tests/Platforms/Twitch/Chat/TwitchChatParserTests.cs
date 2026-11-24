using StreamStudio.Core.Chat;
using StreamStudio.Core.Platforms.Twitch.Chat;

namespace StreamStudio.Core.Tests.Platforms.Twitch.Chat;

public sealed class TwitchChatParserTests
{
    [Theory]
    [InlineData("AlexExample", "alexexample")]
    [InlineData("#Alex_Example", "alex_example")]
    [InlineData("https://www.twitch.tv/SomeName/", "somename")]
    [InlineData("no", null)]
    [InlineData("bad-name", null)]
    public void ParsesChannelNames(string input, string? expected) => Assert.Equal(expected, TwitchChatParser.ParseChannel(input));

    [Fact]
    public void ParsesTagsAndUnescapesValues()
    {
        var parsed = TwitchChatParser.ParseLine("@display-name=Alex\\sExample;badges=broadcaster/1,subscriber/12 :alex!u@h PRIVMSG #chan :hello there");
        Assert.Equal("PRIVMSG", parsed.Command);
        Assert.Equal("Alex Example", parsed.Tags["display-name"]);
        var message = TwitchChatParser.ToMessage(parsed, TimeProvider.System)!;
        Assert.Equal(["broadcaster", "subscriber"], message.Badges);
        Assert.Equal("hello there", message.PlainText);
    }

    [Fact]
    public void BuildsEmoteFragmentsUsingCodePoints()
    {
        var parsed = TwitchChatParser.ParseLine("@id=1;emotes=25:2-6 :user!u@h PRIVMSG #chan :😀 Kappa!");
        var message = TwitchChatParser.ToMessage(parsed, TimeProvider.System)!;
        Assert.Equal("😀 ", message.Fragments[0].Text);
        Assert.False(message.Fragments[0].IsEmote);
        Assert.Equal("Kappa", message.Fragments[1].Text);
        Assert.Equal("25", message.Fragments[1].EmoteId);
    }

    [Fact]
    public void IgnoresEmoteRangesWhoseEndPrecedesTheirStart()
    {
        var parsed = TwitchChatParser.ParseLine("@id=1;emotes=25:4-2 :user!u@h PRIVMSG #chan :hello");
        var message = TwitchChatParser.ToMessage(parsed, TimeProvider.System)!;

        Assert.Equal("hello", message.PlainText);
        Assert.DoesNotContain(message.Fragments, fragment => fragment.IsEmote);
    }

    [Fact]
    public void ParsesActionAndDeletions()
    {
        var action = TwitchChatParser.ToMessage(TwitchChatParser.ParseLine("@id=1 :me!u@h PRIVMSG #chan :\u0001ACTION waves\u0001"), TimeProvider.System)!;
        Assert.True(action.IsAction);
        Assert.Equal("waves", action.PlainText);
        var delete = TwitchChatParser.ToDeletion(TwitchChatParser.ParseLine("@target-msg-id=abc :tmi.twitch.tv CLEARMSG #chan :gone"));
        Assert.Equal("abc", delete!.MessageId);
        Assert.Equal(ChatPlatform.Twitch, delete.Platform);
        var clear = TwitchChatParser.ToDeletion(TwitchChatParser.ParseLine(":tmi.twitch.tv CLEARCHAT #chan"));
        Assert.True(clear!.All);
        Assert.Equal(ChatPlatform.Twitch, clear.Platform);
    }

    [Fact]
    public void TimeoutsAndBansRemoveThatPersonsMessages()
    {
        var timeout = TwitchChatParser.ToDeletion(TwitchChatParser.ParseLine("@ban-duration=600 :tmi.twitch.tv CLEARCHAT #chan :SomeViewer"))!;
        Assert.False(timeout.All);
        Assert.Null(timeout.MessageId);
        Assert.Equal("someviewer", timeout.UserLogin);
        Assert.Equal(ChatPlatform.Twitch, timeout.Platform);
        Assert.Null(TwitchChatParser.ToDeletion(TwitchChatParser.ParseLine(":tmi.twitch.tv CLEARMSG #chan :no id")));
    }

    [Fact]
    public void EveryMessageSaysItIsFromTwitch()
    {
        var message = TwitchChatParser.ToMessage(TwitchChatParser.ParseLine("@id=1;color=#FF0000 :viewer!u@h PRIVMSG #chan :hi"), TimeProvider.System)!;
        Assert.Equal(ChatPlatform.Twitch, message.Platform);
        Assert.Equal("Twitch", message.PlatformName);
        Assert.Equal("platform-twitch.svg", message.PlatformLogo);
        Assert.Equal("#FF0000", message.Color);
    }

    [Fact]
    public void ParserHandlesRequestedEdgeCases()
    {
        var tag = TwitchChatParser.ParseLine("@display-name=EndsWithSlash\\ :u!x@y PRIVMSG #c :hi");
        Assert.Equal("EndsWithSlash", tag.Tags["display-name"]);

        var noTags = TwitchChatParser.ParseLine(":login!u@h PRIVMSG #c :hello");
        var noTagMessage = TwitchChatParser.ToMessage(noTags, TimeProvider.System)!;
        Assert.Equal("login", noTagMessage.DisplayName);
        Assert.Null(noTagMessage.Color);
        Assert.Empty(noTagMessage.Badges);

        var adjacent = TwitchChatParser.ToMessage(TwitchChatParser.ParseLine("@id=1;color=;badges=;emotes=1:0-4/2:5-9 :u!x@y PRIVMSG #c :KappaPoggy"), TimeProvider.System)!;
        Assert.Null(adjacent.Color);
        Assert.Equal(["1", "2"], adjacent.Fragments.Where(f => f.IsEmote).Select(f => f.EmoteId).ToArray());

        var ends = TwitchChatParser.ToMessage(TwitchChatParser.ParseLine("@id=2;emotes=1:0-4/2:10-14 :u!x@y PRIVMSG #c :Kappa hey Poggy"), TimeProvider.System)!;
        Assert.Equal("1", ends.Fragments.First().EmoteId);
        Assert.Equal("2", ends.Fragments.Last().EmoteId);
    }
}
