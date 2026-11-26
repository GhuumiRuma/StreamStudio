using StreamStudio.Core.Presentation;

namespace StreamStudio.Core.Tests.Presentation;

public sealed class DurationTextTests
{
    [Theory]
    [InlineData(5, "0:05")]
    [InlineData(724, "12:04")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(3723, "1:02:03")]
    [InlineData(90000, "25:00:00")]
    public void A_length_reads_like_a_clock(int seconds, string expected) =>
        Assert.Equal(expected, DurationText.Clock(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Part_seconds_are_cut_off_and_never_rounded_up() =>
        Assert.Equal("0:07", DurationText.Clock(TimeSpan.FromSeconds(7.9)));

    [Fact]
    public void A_negative_length_reads_as_nothing_yet()
    {
        Assert.Equal("0:00", DurationText.Clock(TimeSpan.FromSeconds(-4)));
        Assert.Equal("0:00", DurationText.Clock(-4.5));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void A_length_that_is_not_a_number_reads_as_nothing_yet(double seconds) =>
        Assert.Equal("0:00", DurationText.Clock(seconds));
}
