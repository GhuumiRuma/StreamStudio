using System.Text;
using StreamStudio.Core.Audio;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>Made-up sound files for My recordings' tests.</summary>
internal static class TestSounds
{
    private const int Rate = RecordingTimeline.Rate;

    /// <summary>
    /// A WAV the way the recorder makes it (48,000 a second, stereo, 16 bits), <paramref name="seconds"/> long. The same
    /// arguments always give the same bytes, and a different <paramref name="hz"/> gives a different file.
    /// </summary>
    public static byte[] Wav(double seconds = 0.5, double hz = 440)
    {
        var frames = (int)Math.Round(Rate * seconds);
        return WavFile.Render(Tone.Stereo(Rate, hz, 0.5, seconds), 0, frames);
    }

    /// <summary>
    /// A WAV the way other programs make them: any rate, mono or stereo, with an extra chunk between the format and the
    /// sound. <paramref name="fill"/> is what the sound is made of, so two of these can be told apart.
    /// </summary>
    public static byte[] OtherWav(int rate, int channels, int frames, byte fill = 1)
    {
        var blockAlign = channels * 2;
        var dataBytes = frames * blockAlign;
        var data = new byte[dataBytes];
        Array.Fill(data, fill);

        using var memory = new MemoryStream();
        using (var writer = new BinaryWriter(memory, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write(4 + (8 + 16) + (8 + 8) + (8 + dataBytes));
            writer.Write("WAVE"u8);
            writer.Write("fmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)channels);
            writer.Write(rate);
            writer.Write(rate * blockAlign);
            writer.Write((short)blockAlign);
            writer.Write((short)16);
            writer.Write("LIST"u8);
            writer.Write(8);
            writer.Write("INFOtest"u8);
            writer.Write("data"u8);
            writer.Write(dataBytes);
            writer.Write(data);
        }

        return memory.ToArray();
    }

    /// <summary>Enough of an MP3 for Stream Studio to know what it is: it starts with an ID3 tag. <paramref name="tag"/> tells two apart.</summary>
    public static byte[] Mp3(string tag = "one") => Padded("ID3", tag);

    /// <summary>Enough of an OGG file for Stream Studio to know what it is. <paramref name="tag"/> tells two apart.</summary>
    public static byte[] Ogg(string tag = "one") => Padded("OggS", tag);

    /// <summary>The start of a picture, which is not a sound.</summary>
    public static byte[] Png()
    {
        var bytes = new byte[64];
        byte[] magic = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        magic.CopyTo(bytes, 0);
        return bytes;
    }

    /// <summary>Plain words, which are not a sound.</summary>
    public static byte[] Words() => Encoding.UTF8.GetBytes("just some words, not a sound");

    private static byte[] Padded(string magic, string tag)
    {
        var bytes = new byte[256];
        Encoding.ASCII.GetBytes(magic).CopyTo(bytes, 0);
        Encoding.ASCII.GetBytes(tag).CopyTo(bytes, magic.Length);
        return bytes;
    }
}
