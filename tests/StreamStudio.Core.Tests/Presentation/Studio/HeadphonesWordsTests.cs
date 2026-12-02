using StreamStudio.Core.Presentation.Studio;

namespace StreamStudio.Core.Tests.Presentation.Studio;

public sealed class HeadphonesWordsTests
{
    [Fact]
    public void Every_sentence_in_HeadphonesWords_is_plain_words()
    {
        string[] banned = ["error", "exception", "http", "oauth", "token", "scope", "401", "null", "json", "obs"];
        string[] texts =
        [
            HeadphonesWords.NotFound,
            HeadphonesWords.PlaysThroughWindowsDefault,
            HeadphonesWords.CouldntSwitch("Desk speakers"),
            HeadphonesWords.PlaysThrough("Desk speakers"),
        ];
        foreach (var text in texts)
        {
            foreach (var word in banned) Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void The_sentences_keep_their_wording()
    {
        Assert.Equal("Couldn't switch to A. ", HeadphonesWords.CouldntSwitch("A"));
        Assert.Equal("Listening in now plays through A.", HeadphonesWords.PlaysThrough("A"));
    }
}
