using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Tests.Recording;

namespace StreamStudio.Core.Tests.Sounds.Recorder;

/// <summary>
/// Sound from any device comes out at 48,000 a second without being bent: the same loudness, at the same moments, with
/// whatever the new rate can't hold taken out (not turned into a whistle), and the same however it is cut into pieces.
/// </summary>
public sealed class AudioResamplerTests
{
    private const int Rate = AudioResampler.OutputRate;

    private static float[] Run(int inputRate, float[] input, int chunkFrames)
    {
        var resampler = new AudioResampler(inputRate);
        var output = new List<float>();
        for (var at = 0; at < input.Length; at += chunkFrames * 2)
        {
            var length = Math.Min(chunkFrames * 2, input.Length - at);
            output.AddRange(resampler.Process(input.AsSpan(at, length)).ToArray());
        }

        return output.ToArray();
    }

    private static float[] Run(int inputRate, float[] input) => Run(inputRate, input, 480);

    [Theory]
    [InlineData(44100)]
    [InlineData(22050)]
    [InlineData(96000)]
    [InlineData(8000)]
    [InlineData(16000)]
    [InlineData(192000)]
    [InlineData(32000)]
    public void A_tone_keeps_its_loudness_and_pitch(int inputRate)
    {
        var output = Run(inputRate, Tone.Stereo(inputRate, 1000, 0.5, 2.0));

        Assert.InRange(output.Length / 2, Rate * 2 - 300, Rate * 2);
        Assert.InRange(Tone.Level(output, Rate, 1000, 24000, 24000), 0.495, 0.505);
        Assert.InRange(Tone.Level(output, Rate, 1000, 24000, 24000, channel: 1), 0.495, 0.505);
        Assert.True(Tone.Level(output, Rate, 1100, 24000, 24000) < 0.01);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(96000)]
    [InlineData(16000)]
    public void Every_output_frame_is_the_sound_at_that_moment(int inputRate)
    {
        var input = Tone.Stereo(inputRate, 1000, 0.5, 1.0);

        var output = Run(inputRate, input);

        var worst = 0.0;
        for (var k = 300; k < output.Length / 2 - 300; k++)
        {
            var expected = 0.5 * Math.Sin(2 * Math.PI * 1000 * k / Rate);
            worst = Math.Max(worst, Math.Abs(output[k * 2] - expected));
        }

        Assert.True(worst < 0.01, $"The output strays {worst} from the tone it came from.");
    }

    [Theory]
    [InlineData(44100, 4410)]
    [InlineData(96000, 9600)]
    [InlineData(8000, 800)]
    public void A_click_stays_at_the_same_moment(int inputRate, int clickFrame)
    {
        var input = new float[inputRate * 2];
        input[clickFrame * 2] = 1f;
        input[clickFrame * 2 + 1] = -1f;

        var output = Run(inputRate, input);

        var loudest = 0;
        for (var k = 0; k < output.Length / 2; k++)
        {
            if (Math.Abs(output[k * 2]) > Math.Abs(output[loudest * 2]))
            {
                loudest = k;
            }
        }

        Assert.Equal(Rate / 10, loudest);
        Assert.True(output[loudest * 2] > 0.3f);
        Assert.True(output[loudest * 2 + 1] < -0.3f);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(96000)]
    [InlineData(22050)]
    [InlineData(8000)]
    [InlineData(44101)]
    public void However_the_sound_is_cut_into_pieces_the_result_is_the_same(int inputRate)
    {
        var input = Tone.Stereo(inputRate, 440, 0.4, 0.5);
        var rng = new Random(7);
        for (var i = 0; i < input.Length; i++)
        {
            input[i] += (float)(rng.NextDouble() - 0.5) * 0.05f;
        }

        var whole = Run(inputRate, input, input.Length / 2);

        foreach (var chunk in new[] { 1, 7, 100, 441, 4096 })
        {
            Assert.Equal(whole, Run(inputRate, input, chunk));
        }
    }

    [Fact]
    public void A_steady_level_comes_out_at_the_same_level()
    {
        foreach (var inputRate in new[] { 44100, 96000, 8000, 44101 })
        {
            var input = new float[inputRate];
            Array.Fill(input, 0.5f);

            var output = Run(inputRate, input);

            for (var k = 300; k < output.Length / 2 - 200; k++)
            {
                Assert.InRange(output[k * 2], 0.49999f, 0.50001f);
                Assert.InRange(output[k * 2 + 1], 0.49999f, 0.50001f);
            }
        }
    }

    [Fact]
    public void A_sound_too_high_for_the_new_rate_is_removed_instead_of_turning_into_a_whistle()
    {
        var output = Run(96000, Tone.Stereo(96000, 30000, 0.5, 1.5));

        // 30 kHz would fold back down to 18 kHz.
        Assert.True(Tone.Level(output, Rate, 18000, 4000, 24000) < 0.5 * 0.001, "The 30 kHz tone leaked through.");
        Assert.True(Tone.Level(output, Rate, 18000, 4000, 24000, channel: 1) < 0.5 * 0.001);
    }

    [Fact]
    public void A_sound_that_fits_goes_through_untouched_when_going_down()
    {
        var output = Run(96000, Tone.Stereo(96000, 5000, 0.5, 1.5));

        Assert.InRange(Tone.Level(output, Rate, 5000, 4000, 24000), 0.495, 0.505);
    }

    [Fact]
    public void Sound_going_up_gets_no_copies_of_itself_higher_up()
    {
        var output = Run(8000, Tone.Stereo(8000, 1000, 0.5, 2.0));

        Assert.InRange(Tone.Level(output, Rate, 1000, 24000, 24000), 0.495, 0.505);
        foreach (var image in new[] { 7000, 9000, 15000, 17000 })
        {
            Assert.True(Tone.Level(output, Rate, image, 24000, 24000) < 0.5 * 0.001, $"A copy of the tone showed up at {image} Hz.");
        }
    }

    [Fact]
    public void A_rate_that_does_not_divide_into_48000_is_still_exact_enough()
    {
        var output = Run(44101, Tone.Stereo(44101, 1000, 0.5, 2.0));

        Assert.InRange(output.Length / 2, Rate * 2 - 200, Rate * 2);
        Assert.InRange(Tone.Level(output, Rate, 1000, 24000, 24000), 0.495, 0.505);
    }

    [Fact]
    public void Sound_already_at_48000_passes_through_as_it_is()
    {
        var resampler = new AudioResampler(Rate);
        var input = Tone.Stereo(Rate, 440, 0.5, 0.25);

        Assert.True(resampler.PassThrough);
        Assert.Equal(input, Run(Rate, input, 333));
        Assert.Equal(input, Run(Rate, input, 1));
    }

    [Fact]
    public void Starting_over_forgets_what_came_before()
    {
        var resampler = new AudioResampler(44100);
        var input = Tone.Stereo(44100, 700, 0.5, 0.3);
        var first = resampler.Process(input).ToArray();

        resampler.Process(Tone.Stereo(44100, 3000, 0.9, 0.1));
        resampler.Reset();
        var again = resampler.Process(input).ToArray();

        Assert.Equal(first, again);
    }

    [Fact]
    public void A_piece_with_nothing_in_it_gives_nothing_back_and_a_half_frame_is_ignored()
    {
        var resampler = new AudioResampler(44100);

        Assert.Equal(0, resampler.Process([]).Length);
        Assert.Equal(0, resampler.Process(new float[1]).Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    [InlineData(768001)]
    public void A_rate_nothing_has_is_refused(int rate) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new AudioResampler(rate));

    [Fact]
    public void A_minute_of_sound_in_small_pieces_comes_out_a_minute_long()
    {
        var resampler = new AudioResampler(44100);
        var chunk = Tone.Stereo(44100, 1000, 0.5, 0.01);
        long produced = 0;
        for (var i = 0; i < 6000; i++)
        {
            produced += resampler.Process(chunk).Length / 2;
        }

        // Six thousand pieces of 10 ms is a minute.
        Assert.InRange(produced, Rate * 60L - 100, Rate * 60L);
    }
}
