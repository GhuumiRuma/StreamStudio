using StreamStudio.Core.Audio;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Tests.Recording;

namespace StreamStudio.Core.Tests.Audio;

/// <summary>The picture she trims by: how loud each part of a recording is.</summary>
public sealed class WaveformTests
{
    [Fact]
    public void Silence_and_nothing_give_a_flat_picture()
    {
        Assert.Equal(Waveform.Bars, Waveform.Build(Tone.Silence(5000)).Length);
        Assert.All(Waveform.Build(Tone.Silence(5000)), bar => Assert.Equal(0f, bar));
        Assert.All(Waveform.Build([]), bar => Assert.Equal(0f, bar));
    }

    [Fact]
    public void The_loudest_part_reaches_the_top_and_the_rest_is_in_proportion()
    {
        var stereo = Tone.Silence(240);
        Tone.Fill(stereo, 0, 120, 0.2f, 0.1f);
        Tone.Fill(stereo, 120, 240, -0.4f, 0f);

        var bars = Waveform.Build(stereo);

        Assert.All(bars[..120], bar => Assert.Equal(0.5f, bar, 0.0001f));
        Assert.All(bars[120..], bar => Assert.Equal(1f, bar, 0.0001f));
    }

    [Fact]
    public void A_very_quiet_recording_is_not_stretched_to_fill_the_picture()
    {
        var stereo = Tone.Silence(240);
        Tone.Fill(stereo, 0, 240, 0.01f, 0.01f);

        Assert.All(Waveform.Build(stereo), bar => Assert.Equal(0.2f, bar, 0.0001f));
    }

    [Fact]
    public void A_blip_shows_up_in_its_own_bar_and_on_either_channel()
    {
        var stereo = Tone.Silence(24000);
        stereo[(12050 * 2) + 1] = 0.9f;

        var bars = Waveform.Build(stereo);

        Assert.Equal(1f, bars[120], 0.0001f);
        Assert.Equal(1, bars.Count(bar => bar > 0));
    }

    [Fact]
    public void A_recording_with_fewer_frames_than_bars_still_works()
    {
        var stereo = Tone.Silence(10);
        Tone.Fill(stereo, 4, 5, 0.5f, 0.5f);

        var bars = Waveform.Build(stereo);

        Assert.Equal(Waveform.Bars, bars.Length);
        Assert.All(bars, bar => Assert.InRange(bar, 0f, 1f));
        Assert.Contains(1f, bars);
    }

    [Fact]
    public void The_number_of_bars_can_be_chosen_but_not_none()
    {
        Assert.Equal(7, Waveform.Build(Tone.Silence(100), 7).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => Waveform.Build(Tone.Silence(100), 0));
    }

    [Fact]
    public void The_peak_is_the_loudest_sample_ignoring_what_is_not_a_number()
    {
        Assert.Equal(0.7f, Waveform.Peak([float.NaN, 0.5f, float.PositiveInfinity, -0.7f, 0.1f]));
        Assert.Equal(0f, Waveform.Peak([]));
    }
}
