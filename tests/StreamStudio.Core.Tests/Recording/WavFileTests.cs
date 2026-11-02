using System.Buffers.Binary;
using System.Text;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>The file that gets saved: a plain 48,000 stereo 16-bit WAV, trimmed, faded at the ends and never distorted.</summary>
public sealed class WavFileTests
{
    private const int Rate = RecordingTimeline.Rate;

    [Fact]
    public void The_header_describes_a_48000_stereo_16_bit_file_of_exactly_the_right_size()
    {
        using var file = new MemoryStream();

        WavFile.Write(file, Tone.Silence(1000), 0, 1000);
        var wav = file.ToArray();

        Assert.Equal(WavFile.SizeOf(1000), wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(36 + 4000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4)));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(wav, 8, 8));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(16)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20)));
        Assert.Equal(2, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22)));
        Assert.Equal(48000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(192000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(28)));
        Assert.Equal(4, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(32)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34)));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(4000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
    }

    [Fact]
    public void The_media_library_takes_it_as_a_wav_sound()
    {
        var wav = WavFile.Render(Tone.Stereo(Rate, 440, 0.5, 0.5), 0, Rate / 2);

        var sniffed = MediaSniffer.Sniff(wav);

        Assert.NotNull(sniffed);
        Assert.Equal(MediaKind.Audio, sniffed.Kind);
        Assert.Equal(".wav", sniffed.Extension);
    }

    [Fact]
    public void A_whole_minute_is_under_the_media_librarys_limit() =>
        Assert.True(WavFile.SizeOf(RecordingTimeline.MaxFrames) < IMediaLibrary.MaxAudioBytes);

    [Fact]
    public void Samples_are_whole_numbers_with_left_first_and_the_ends_fade_in_and_out()
    {
        var stereo = Tone.Silence(2000);
        Tone.Fill(stereo, 0, 2000, 0.5f, 0.25f);

        var wav = WavFile.Render(stereo, 0, 2000);

        Assert.Equal(192, WavFile.FadeFrames);
        Assert.Equal(16384, Tone.Sample(wav, 1000, 0));
        Assert.Equal(8192, Tone.Sample(wav, 1000, 1));
        Assert.Equal(0, Tone.Sample(wav, 0, 0));
        Assert.Equal(0, Tone.Sample(wav, 0, 1));
        Assert.Equal(0, Tone.Sample(wav, 1999, 0));
        Assert.Equal(0, Tone.Sample(wav, 1999, 1));
        Assert.InRange(Tone.Sample(wav, WavFile.FadeFrames / 2, 0), 8191, 8193);
        Assert.Equal(16384, Tone.Sample(wav, WavFile.FadeFrames, 0));
        Assert.Equal(16384, Tone.Sample(wav, 2000 - WavFile.FadeFrames - 1, 0));
    }

    [Fact]
    public void A_selection_writes_only_its_part()
    {
        var stereo = Tone.Silence(3000);
        Tone.Fill(stereo, 0, 3000, 0.9f, 0.9f);
        Tone.Fill(stereo, 1000, 2000, 0.25f, 0.25f);

        var wav = WavFile.Render(stereo, 1000, 2000);

        Assert.Equal(WavFile.SizeOf(1000), wav.Length);
        Assert.Equal(8192, Tone.Sample(wav, 500, 0));
        Assert.Equal(8192, Tone.Sample(wav, 500, 1));
        for (var frame = 0; frame < 1000; frame++)
        {
            Assert.InRange(Tone.Sample(wav, frame, 0), 0, 8192);
        }
    }

    [Fact]
    public void A_selection_shorter_than_both_fades_still_fades_and_never_divides_by_nothing()
    {
        var stereo = Tone.Silence(1000);
        Tone.Fill(stereo, 0, 1000, 0.5f, 0.5f);

        foreach (var length in new[] { 0, 1, 2, 3, 100, 383, 384, 385 })
        {
            var wav = WavFile.Render(stereo, 10, 10 + length);

            Assert.Equal(WavFile.SizeOf(length), wav.Length);
            for (var frame = 0; frame < length; frame++)
            {
                Assert.InRange(Tone.Sample(wav, frame, 0), 0, 16384);
            }
        }
    }

    [Fact]
    public void A_sound_that_is_too_loud_is_turned_down_so_it_cannot_distort()
    {
        var stereo = Tone.Silence(4000);
        Tone.Fill(stereo, 0, 4000, 1.5f, -1.5f);

        var wav = WavFile.Render(stereo, 0, 4000);

        Assert.InRange(Tone.Sample(wav, 2000, 0), 32111, 32112);
        Assert.InRange(Tone.Sample(wav, 2000, 1), -32112, -32111);
    }

    [Fact]
    public void A_quiet_sound_is_not_turned_up()
    {
        var stereo = Tone.Silence(4000);
        Tone.Fill(stereo, 0, 4000, 0.1f, 0.1f);

        Assert.Equal(3277, Tone.Sample(WavFile.Render(stereo, 0, 4000), 2000, 0));
    }

    [Fact]
    public void The_loudness_of_the_part_chosen_decides_not_the_loudness_of_all_of_it()
    {
        var stereo = Tone.Silence(6000);
        Tone.Fill(stereo, 0, 1000, 2f, 2f);
        Tone.Fill(stereo, 3000, 5000, 0.5f, 0.5f);

        Assert.Equal(16384, Tone.Sample(WavFile.Render(stereo, 3000, 5000), 1000, 0));
    }

    [Fact]
    public void Nothing_goes_wrong_where_the_pieces_it_is_written_in_join()
    {
        var stereo = new float[100000 * 2];
        for (var i = 0; i < 100000; i++)
        {
            stereo[i * 2] = i / 200000f;
            stereo[i * 2 + 1] = -i / 200000f;
        }

        var wav = WavFile.Render(stereo, 0, 100000);

        foreach (var frame in new[] { 16383, 16384, 16385, 32767, 32768, 50000, 99000 })
        {
            var expected = (short)MathF.Round(frame / 200000f * 32767f);
            Assert.Equal(expected, Tone.Sample(wav, frame, 0));
            Assert.Equal(-expected, Tone.Sample(wav, frame, 1));
        }
    }

    [Fact]
    public void A_start_or_end_outside_the_recording_is_pulled_in()
    {
        var stereo = Tone.Silence(1000);
        Tone.Fill(stereo, 0, 1000, 0.25f, 0.25f);

        Assert.Equal(WavFile.SizeOf(1000), WavFile.Render(stereo, -50, 99999).Length);
        Assert.Equal(WavFile.SizeOf(0), WavFile.Render(stereo, 700, 300).Length);
        Assert.Equal(WavFile.SizeOf(0), WavFile.Render(stereo, 5000, 6000).Length);
    }

    [Fact]
    public void Rendering_gives_the_same_bytes_as_writing()
    {
        var stereo = Tone.Stereo(Rate, 440, 0.7, 0.2);
        using var file = new MemoryStream();

        WavFile.Write(file, stereo, 100, 9000);

        Assert.Equal(file.ToArray(), WavFile.Render(stereo, 100, 9000));
    }

    [Fact]
    public void A_missing_stream_is_refused() =>
        Assert.Throws<ArgumentNullException>(() => WavFile.Write(null!, Tone.Silence(10), 0, 10));
}
