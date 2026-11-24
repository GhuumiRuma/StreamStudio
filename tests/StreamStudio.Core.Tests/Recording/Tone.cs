using System.Buffers.Binary;
using StreamStudio.Core.Audio;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Sounds.Recorder;

namespace StreamStudio.Core.Tests.Recording;

/// <summary>Made-up sound for the recorder's tests.</summary>
internal static class Tone
{
    /// <summary>A sine at <paramref name="hz"/>, the same on both sides, <paramref name="seconds"/> long at <paramref name="rate"/> a second.</summary>
    public static float[] Stereo(int rate, double hz, double amplitude, double seconds)
    {
        var frames = (int)Math.Round(rate * seconds);
        var data = new float[frames * 2];
        for (var i = 0; i < frames; i++)
        {
            var value = (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / rate));
            data[i * 2] = value;
            data[i * 2 + 1] = value;
        }

        return data;
    }

    /// <summary>The same sound in the bytes a device hands over: 32-bit decimals.</summary>
    public static byte[] Bytes(params float[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), values[i]);
        }

        return bytes;
    }

    /// <summary><paramref name="frames"/> frames of nothing.</summary>
    public static float[] Silence(int frames) => new float[frames * 2];

    /// <summary><paramref name="frames"/> frames of the same value on both sides.</summary>
    public static float[] Constant(float value, int frames)
    {
        var data = new float[frames * 2];
        Array.Fill(data, value);
        return data;
    }

    /// <summary>Sets the frames from <paramref name="fromFrame"/> up to <paramref name="toFrame"/> of <paramref name="stereo"/>.</summary>
    public static void Fill(float[] stereo, int fromFrame, int toFrame, float left, float right)
    {
        for (var i = fromFrame; i < toFrame; i++)
        {
            stereo[i * 2] = left;
            stereo[i * 2 + 1] = right;
        }
    }

    /// <summary>One sample of a WAV file this app wrote (16 bits, stereo, after the 44-byte header).</summary>
    public static short Sample(byte[] wav, int frame, int channel) =>
        BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(WavFile.HeaderBytes + frame * 4 + channel * 2));

    /// <summary>
    /// How loud <paramref name="hz"/> is in <paramref name="frames"/> frames of <paramref name="stereo"/> from
    /// <paramref name="from"/>, as the size of the sine that matches it. Exact when the stretch holds whole cycles.
    /// </summary>
    public static double Level(ReadOnlySpan<float> stereo, int rate, double hz, int from, int frames, int channel = 0)
    {
        double real = 0;
        double imaginary = 0;
        for (var i = 0; i < frames; i++)
        {
            var x = stereo[(from + i) * 2 + channel];
            var angle = 2 * Math.PI * hz * (from + i) / rate;
            real += x * Math.Cos(angle);
            imaginary += x * Math.Sin(angle);
        }

        return 2 * Math.Sqrt(real * real + imaginary * imaginary) / frames;
    }
}
