using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>Where trimming starts: the quiet before the first sound and after the last is cut, with a little kept either side.</summary>
public sealed class TrimSuggestionTests
{
    private const int Rate = RecordingTimeline.Rate;

    [Fact]
    public void Silence_has_nothing_to_keep()
    {
        Assert.False(TrimSuggestion.TryFind(Tone.Silence(Rate), out var start, out var end));

        Assert.Equal(0, start);
        Assert.Equal(Rate, end);
    }

    [Fact]
    public void Hiss_below_the_threshold_is_not_a_sound()
    {
        var stereo = Tone.Silence(Rate);
        Tone.Fill(stereo, 0, Rate, 0.002f, -0.002f);

        Assert.False(TrimSuggestion.TryFind(stereo, out _, out _));
    }

    [Fact]
    public void Just_over_the_threshold_is_a_sound()
    {
        var stereo = Tone.Silence(Rate);
        Tone.Fill(stereo, 24000, 24100, 0f, 0.0031f);

        Assert.True(TrimSuggestion.TryFind(stereo, out _, out _));
    }

    [Fact]
    public void The_quiet_before_and_after_is_cut_with_a_little_kept_either_side()
    {
        var stereo = Tone.Silence(Rate * 5);
        Tone.Fill(stereo, 48000, 72000, 0.1f, 0.1f);

        Assert.True(TrimSuggestion.TryFind(stereo, out var start, out var end));

        Assert.Equal(48000 - TrimSuggestion.LeadFrames, start);
        Assert.Equal(72000 + TrimSuggestion.TailFrames, end);
        Assert.Equal(3840, TrimSuggestion.LeadFrames);
        Assert.Equal(9600, TrimSuggestion.TailFrames);
    }

    [Fact]
    public void A_pause_in_the_middle_is_kept()
    {
        var stereo = Tone.Silence(Rate * 5);
        Tone.Fill(stereo, 48000, 48480, 0.1f, 0.1f);
        Tone.Fill(stereo, 192000, 192480, 0.1f, 0.1f);

        Assert.True(TrimSuggestion.TryFind(stereo, out var start, out var end));

        Assert.Equal(48000 - TrimSuggestion.LeadFrames, start);
        Assert.Equal(192480 + TrimSuggestion.TailFrames, end);
    }

    [Fact]
    public void Sound_right_at_either_end_is_not_cut_into()
    {
        var stereo = Tone.Silence(Rate);
        Tone.Fill(stereo, 0, 10, 0.2f, 0.2f);
        Tone.Fill(stereo, Rate - 10, Rate, 0.2f, 0.2f);

        Assert.True(TrimSuggestion.TryFind(stereo, out var start, out var end));

        Assert.Equal(0, start);
        Assert.Equal(Rate, end);
    }

    [Fact]
    public void A_last_window_that_is_short_is_still_heard()
    {
        var stereo = Tone.Silence(1000);
        Tone.Fill(stereo, 990, 1000, 0.5f, 0.5f);

        Assert.True(TrimSuggestion.TryFind(stereo, out var start, out var end));

        Assert.Equal(0, start);
        Assert.Equal(1000, end);
    }

    [Fact]
    public void A_sound_on_the_right_side_only_is_heard()
    {
        var stereo = Tone.Silence(Rate * 2);
        Tone.Fill(stereo, 60000, 60100, 0f, -0.3f);

        Assert.True(TrimSuggestion.TryFind(stereo, out var start, out var end));

        Assert.InRange(start, 55000, 60000);
        Assert.InRange(end, 60100, 72000);
    }
}
