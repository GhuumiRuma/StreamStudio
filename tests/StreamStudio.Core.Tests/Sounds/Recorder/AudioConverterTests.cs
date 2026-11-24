using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;
using StreamStudio.Core.Tests.Recording;

namespace StreamStudio.Core.Tests.Sounds.Recorder;

/// <summary>What a device hands over (any rate, any number of channels, any sample size) becomes plain stereo decimals.</summary>
public sealed class AudioConverterTests
{
    private static float[] Convert(CaptureFormat format, byte[] data)
    {
        var stereo = new float[AudioConverter.FrameCount(format, data.Length) * 2];
        var frames = AudioConverter.ToStereo(format, data, stereo);
        Assert.Equal(stereo.Length / 2, frames);
        return stereo;
    }

    private static float[] Surround(int channels, int loud)
    {
        var values = new float[channels];
        values[loud] = 1f;
        return Convert(new CaptureFormat(48000, channels, 32, true), Tone.Bytes(values));
    }

    [Fact]
    public void Decimal_stereo_comes_out_as_it_went_in()
    {
        var stereo = Convert(new CaptureFormat(48000, 2, 32, true), Tone.Bytes(0.25f, -0.5f, 1f, 0f));

        Assert.Equal([0.25f, -0.5f, 1f, 0f], stereo);
    }

    [Fact]
    public void A_mono_sound_plays_on_both_sides()
    {
        var stereo = Convert(new CaptureFormat(44100, 1, 32, true), Tone.Bytes(0.5f, -0.25f));

        Assert.Equal([0.5f, 0.5f, -0.25f, -0.25f], stereo);
    }

    [Fact]
    public void Sixteen_bit_whole_numbers_are_scaled_to_between_minus_one_and_one()
    {
        var data = new byte[8];
        BitConverter.TryWriteBytes(data.AsSpan(0), short.MinValue);
        BitConverter.TryWriteBytes(data.AsSpan(2), (short)16384);
        BitConverter.TryWriteBytes(data.AsSpan(4), (short)0);
        BitConverter.TryWriteBytes(data.AsSpan(6), short.MaxValue);

        var stereo = Convert(new CaptureFormat(48000, 2, 16, false), data);

        Assert.Equal(-1f, stereo[0]);
        Assert.Equal(0.5f, stereo[1]);
        Assert.Equal(0f, stereo[2]);
        Assert.Equal(32767f / 32768f, stereo[3]);
    }

    [Fact]
    public void Twenty_four_bit_whole_numbers_keep_their_sign()
    {
        byte[] data = [0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x80, 0xFF, 0xFF, 0x7F, 0x00, 0x00, 0x40];

        var stereo = Convert(new CaptureFormat(48000, 2, 24, false), data);

        Assert.Equal(-1f / 8388608f, stereo[0]);
        Assert.Equal(-1f, stereo[1]);
        Assert.Equal(8388607f / 8388608f, stereo[2]);
        Assert.Equal(0.5f, stereo[3]);
    }

    [Fact]
    public void Thirty_two_bit_whole_numbers_are_scaled_too()
    {
        var data = new byte[8];
        BitConverter.TryWriteBytes(data.AsSpan(0), int.MinValue);
        BitConverter.TryWriteBytes(data.AsSpan(4), 0x40000000);

        var stereo = Convert(new CaptureFormat(48000, 2, 32, false), data);

        Assert.Equal([-1f, 0.5f], stereo);
    }

    [Fact]
    public void A_sample_that_isnt_a_number_is_silence()
    {
        var stereo = Convert(new CaptureFormat(48000, 2, 32, true), Tone.Bytes(float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0.5f));

        Assert.Equal([0f, 0f, 0f, 0.5f], stereo);
    }

    [Fact]
    public void Surround_is_folded_down_with_the_front_pair_kept_as_it_is()
    {
        const float Side = 0.70710678f;

        Assert.Equal([1f, 0f], Surround(6, 0));
        Assert.Equal([0f, 1f], Surround(6, 1));
        Assert.Equal([Side, Side], Surround(6, 2));
        Assert.Equal([0f, 0f], Surround(6, 3));
        Assert.Equal([Side, 0f], Surround(6, 4));
        Assert.Equal([0f, Side], Surround(6, 5));
    }

    [Fact]
    public void Seven_point_one_adds_its_side_speakers()
    {
        const float Side = 0.70710678f;

        Assert.Equal([Side, 0f], Surround(8, 6));
        Assert.Equal([0f, Side], Surround(8, 7));
        Assert.Equal([Side, 0f], Surround(8, 4));
        Assert.Equal([0f, 0f], Surround(8, 3));
    }

    [Fact]
    public void Four_channels_are_the_front_pair_and_the_back_pair()
    {
        const float Side = 0.70710678f;

        Assert.Equal([Side, 0f], Surround(4, 2));
        Assert.Equal([0f, Side], Surround(4, 3));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(10)]
    public void Other_numbers_of_channels_use_the_first_two(int channels)
    {
        var values = new float[channels];
        values[0] = 0.25f;
        values[1] = 0.5f;
        for (var i = 2; i < channels; i++)
        {
            values[i] = 1f;
        }

        Assert.Equal([0.25f, 0.5f], Convert(new CaptureFormat(48000, channels, 32, true), Tone.Bytes(values)));
    }

    [Fact]
    public void Half_a_frame_at_the_end_is_left_out()
    {
        var format = new CaptureFormat(48000, 2, 16, false);

        Assert.Equal(1, AudioConverter.FrameCount(format, 7));
        Assert.Equal(0, AudioConverter.FrameCount(format, 3));
    }

    [Fact]
    public void Only_as_many_frames_as_fit_are_written()
    {
        var format = new CaptureFormat(48000, 2, 32, true);
        var stereo = new float[4];

        var frames = AudioConverter.ToStereo(format, Tone.Bytes(1f, 1f, 2f, 2f, 3f, 3f), stereo);

        Assert.Equal(2, frames);
        Assert.Equal([1f, 1f, 2f, 2f], stereo);
    }

    [Theory]
    [InlineData(48000, 2, 8, false)]
    [InlineData(48000, 2, 24, true)]
    [InlineData(48000, 0, 16, false)]
    [InlineData(48000, 2, 64, true)]
    [InlineData(100, 2, 16, false)]
    public void A_kind_of_sound_that_isnt_supported_says_so(int rate, int channels, int bits, bool isFloat)
    {
        var format = new CaptureFormat(rate, channels, bits, isFloat);

        Assert.False(format.IsSupported);
        Assert.Throws<ArgumentException>(() => AudioConverter.ToStereo(format, new byte[64], new float[32]));
    }

    [Theory]
    [InlineData(48000, 2, 32, true)]
    [InlineData(44100, 1, 16, false)]
    [InlineData(96000, 6, 24, false)]
    [InlineData(192000, 8, 32, false)]
    public void What_windows_normally_hands_over_is_supported(int rate, int channels, int bits, bool isFloat) =>
        Assert.True(new CaptureFormat(rate, channels, bits, isFloat).IsSupported);
}
