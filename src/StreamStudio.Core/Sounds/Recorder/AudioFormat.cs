using System.Buffers.Binary;
using StreamStudio.Core.Recording;

namespace StreamStudio.Core.Sounds.Recorder;

/// <summary>How a device hands over its sound: how often, how many channels, and what each sample looks like.</summary>
/// <param name="IsFloat">The samples are 32-bit decimals (what Windows' own mixer uses); otherwise they are whole numbers of <paramref name="BitsPerSample"/> bits.</param>
public readonly record struct CaptureFormat(int SampleRate, int Channels, int BitsPerSample, bool IsFloat)
{
    public int BytesPerSample => BitsPerSample / 8;

    public int BytesPerFrame => BytesPerSample * Channels;

    /// <summary>Windows hands over 32-bit decimals or whole numbers of 16, 24 or 32 bits; anything else isn't listened to.</summary>
    public bool IsSupported =>
        SampleRate is >= 8000 and <= 384000
        && Channels is >= 1 and <= 32
        && (IsFloat ? BitsPerSample == 32 : BitsPerSample is 16 or 24 or 32);
}

/// <summary>Turns what a device hands over into the one shape the recorder works in: stereo, as decimals.</summary>
public static class AudioConverter
{
    private const float Side = 0.70710678f;

    /// <summary>The whole frames in <paramref name="byteCount"/> bytes of sound in <paramref name="format"/>.</summary>
    public static int FrameCount(CaptureFormat format, int byteCount) =>
        format.BytesPerFrame <= 0 ? 0 : byteCount / format.BytesPerFrame;

    /// <summary>
    /// Writes <paramref name="data"/> as left, right, left, right… decimals into <paramref name="stereo"/> (two for each
    /// frame), and returns the frames written. A mono sound plays on both sides. A surround one is folded down: the front
    /// pair stays as it is and the centre and the sides or back join in a little quieter. The bass channel is left out.
    /// A sample that isn't a number is silence.
    /// </summary>
    public static int ToStereo(CaptureFormat format, ReadOnlySpan<byte> data, Span<float> stereo)
    {
        if (!format.IsSupported)
        {
            throw new ArgumentException("This kind of sound can't be listened to.", nameof(format));
        }

        var frames = Math.Min(FrameCount(format, data.Length), stereo.Length / 2);
        var channels = format.Channels;
        var step = format.BytesPerSample;
        var frameBytes = format.BytesPerFrame;
        Span<float> frame = stackalloc float[Math.Min(channels, 8)];
        for (var f = 0; f < frames; f++)
        {
            var at = f * frameBytes;
            for (var c = 0; c < frame.Length; c++)
            {
                frame[c] = Sample(format, data.Slice(at + c * step, step));
            }

            float left;
            float right;
            switch (channels)
            {
                case 1:
                    left = right = frame[0];
                    break;
                case 4:
                    left = frame[0] + Side * frame[2];
                    right = frame[1] + Side * frame[3];
                    break;
                case 6:
                    left = frame[0] + Side * frame[2] + Side * frame[4];
                    right = frame[1] + Side * frame[2] + Side * frame[5];
                    break;
                case 8:
                    left = frame[0] + Side * frame[2] + Side * frame[4] + Side * frame[6];
                    right = frame[1] + Side * frame[2] + Side * frame[5] + Side * frame[7];
                    break;
                default:
                    left = frame[0];
                    right = frame[1];
                    break;
            }

            stereo[f * 2] = left;
            stereo[f * 2 + 1] = right;
        }

        return frames;
    }

    private static float Sample(CaptureFormat format, ReadOnlySpan<byte> bytes)
    {
        if (format.IsFloat)
        {
            var value = BinaryPrimitives.ReadSingleLittleEndian(bytes);
            return float.IsFinite(value) ? value : 0f;
        }

        return format.BitsPerSample switch
        {
            16 => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768f,
            24 => ((sbyte)bytes[2] << 16 | bytes[1] << 8 | bytes[0]) / 8388608f,
            _ => BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2147483648f,
        };
    }
}
