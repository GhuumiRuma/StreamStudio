using System.Globalization;
using StreamStudio.Core.Presentation;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Presentation;

public sealed class FormValuesTests
{
    [Theory]
    [InlineData("typed", "before", "typed")]
    [InlineData("", "before", "")]
    [InlineData(null, "before", "before")]
    [InlineData(null, null, "")]
    public void TextIsWhatTheFieldSentOrTheFallbackWhenItSentNothing(string? sent, string? fallback, string expected) =>
        Assert.Equal(expected, FormValues.Text(sent, fallback));

    [Fact]
    public void OnlyATickedBoxIsChecked()
    {
        Assert.True(FormValues.Checked(true));
        Assert.False(FormValues.Checked(false));
        Assert.False(FormValues.Checked("true"));
        Assert.False(FormValues.Checked(null));
    }

    [Theory]
    [InlineData("12.5", 7, 12.5)]
    [InlineData("-3", 7, -3)]
    [InlineData("", 7, 7)]
    [InlineData("abc", 7, 7)]
    [InlineData(null, 7, 7)]
    public void NumbersThatCantBeReadKeepTheFallback(string? sent, double fallback, double expected) =>
        InCulture(CultureInfo.InvariantCulture, () => Assert.Equal(expected, FormValues.Number(sent, fallback)));

    [Theory]
    [InlineData("-5", 0, 0)]
    [InlineData("8", 12, 12)]
    [InlineData("30", 12, 30)]
    [InlineData("x", 12, 1)]
    public void ANumberNeverGoesBelowItsMinimum(string sent, double min, double expected) =>
        InCulture(CultureInfo.InvariantCulture, () => Assert.Equal(expected, FormValues.Number(sent, 1, min)));

    [Theory]
    [InlineData("150", 100)]
    [InlineData("4", 10)]
    [InlineData("55", 55)]
    [InlineData("", 26)]
    public void ANumberCanBeKeptBetweenTwoLimits(string sent, double expected) =>
        InCulture(CultureInfo.InvariantCulture, () => Assert.Equal(expected, FormValues.Number(sent, 26, 10, 100)));

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("en-US")]
    public void NumbersAreReadAsTheBrowserSendsThemWhateverThePcsLanguage(string language) =>
        InCulture(CultureInfo.GetCultureInfo(language), () =>
        {
            // Number and range fields always send "." before the decimals.
            Assert.Equal(0.35, FormValues.Number("0.35", 1));
            Assert.Equal(0.35, FormValues.Number("0.35", 1, 0));
            Assert.Equal(0.35, FormValues.Number("0.35", 1, 0, 1));
            Assert.Equal(-12.5, FormValues.Number("-12.5", 1));
            Assert.Equal(-3, FormValues.Int("-3", 1));
            Assert.Equal(1500, FormValues.IntOrNull("1500"));
            Assert.Equal(250, FormValues.PositiveOrNull("250"));
        });

    [Fact]
    public void WholeNumbersFallBackOrBecomeNull()
    {
        Assert.Equal(42, FormValues.Int("42", 3));
        Assert.Equal(3, FormValues.Int("4.5", 3));
        Assert.Equal(3, FormValues.Int(null, 3));
        Assert.Equal(0, FormValues.IntOrNull("0"));
        Assert.Null(FormValues.IntOrNull(""));
        Assert.Null(FormValues.IntOrNull("x"));
    }

    [Theory]
    [InlineData("5", 5)]
    [InlineData("0", null)]
    [InlineData("-1", null)]
    [InlineData("", null)]
    [InlineData("soon", null)]
    public void OnlyAWholeNumberAboveZeroIsPositive(string sent, int? expected) =>
        Assert.Equal(expected, FormValues.PositiveOrNull(sent));

    [Fact]
    public void AChoiceIsOneOfItsListsOrTheFallback()
    {
        Assert.Equal(SocialLayout.Static, FormValues.Choice("Static", SocialLayout.Scroll));
        Assert.Equal(SocialLayout.Scroll, FormValues.Choice("Sideways", SocialLayout.Scroll));
        Assert.Equal(SocialLayout.Scroll, FormValues.Choice(null, SocialLayout.Scroll));
    }

    [Fact]
    public void ABlankFieldIsNothingAndOnlyTrimToNullTakesTheSpacesOff()
    {
        Assert.Null(FormValues.EmptyToNull(" "));
        Assert.Null(FormValues.EmptyToNull(null));
        Assert.Equal(" Scene 2 ", FormValues.EmptyToNull(" Scene 2 "));
        Assert.Null(FormValues.TrimToNull("  "));
        Assert.Equal("Scene 2", FormValues.TrimToNull(" Scene 2 "));
    }

    private static void InCulture(CultureInfo culture, Action check)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            check();
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
