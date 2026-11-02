using System.Buffers.Binary;
using System.Text;

namespace StreamStudio.Core.Recording;

/// <summary>
/// Writes a recording as a WAV file: 48,000 a second, stereo, 16 bits. Every player reads it, and so does the media
/// library, which takes sounds by what's inside them.
/// </summary>
public static class WavFile
{
    public const int HeaderBytes = 44;

    private const int Rate = RecordingTimeline.Rate;
    private const int ChunkFrames = 16384;

    /// <summary>The two ends fade over this many frames (4 ms), so a cut never clicks.</summary>
    public const int FadeFrames = Rate / 250;

    /// <summary>
    /// What goes above this is turned down to it so it can't distort. A quiet recording isn't turned up: that would
    /// make the hiss louder too.
    /// </summary>
    public const float Ceiling = 0.98f;

    /// <summary>How big the file is for <paramref name="frames"/> frames, in bytes.</summary>
    public static long SizeOf(int frames) => HeaderBytes + (long)frames * 4;

    /// <summary>Writes the frames of <paramref name="stereo"/> from <paramref name="startFrame"/> up to, not including, <paramref name="endFrame"/>.</summary>
    public static void Write(Stream output, ReadOnlySpan<float> stereo, int startFrame, int endFrame)
    {
        ArgumentNullException.ThrowIfNull(output);
        var frames = stereo.Length / 2;
        startFrame = Math.Clamp(startFrame, 0, frames);
        endFrame = Math.Clamp(endFrame, startFrame, frames);
        var count = endFrame - startFrame;
        var selection = stereo[(startFrame * 2)..(endFrame * 2)];
        var peak = Waveform.Peak(selection);
        var gain = peak > Ceiling ? Ceiling / peak : 1f;
        var fade = Math.Min(FadeFrames, count / 2);

        Span<byte> header = stackalloc byte[HeaderBytes];
        WriteHeader(header, count);
        output.Write(header);

        var buffer = new byte[ChunkFrames * 4];
        for (var done = 0; done < count;)
        {
            var chunk = Math.Min(ChunkFrames, count - done);
            for (var i = 0; i < chunk; i++)
            {
                var frame = done + i;
                var level = gain;
                if (frame < fade)
                {
                    level *= (float)frame / fade;
                }
                else if (frame >= count - fade)
                {
                    level *= (float)(count - 1 - frame) / fade;
                }

                for (var channel = 0; channel < 2; channel++)
                {
                    var value = (int)MathF.Round(selection[frame * 2 + channel] * level * 32767f);
                    BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i * 4 + channel * 2), (short)Math.Clamp(value, short.MinValue, short.MaxValue));
                }
            }

            output.Write(buffer, 0, chunk * 4);
            done += chunk;
        }
    }

    /// <summary>The same file, in memory (for playing it back).</summary>
    public static byte[] Render(ReadOnlySpan<float> stereo, int startFrame, int endFrame)
    {
        var frames = stereo.Length / 2;
        startFrame = Math.Clamp(startFrame, 0, frames);
        endFrame = Math.Clamp(endFrame, startFrame, frames);
        using var memory = new MemoryStream((int)SizeOf(endFrame - startFrame));
        Write(memory, stereo, startFrame, endFrame);
        return memory.ToArray();
    }

    private static void WriteHeader(Span<byte> header, int frames)
    {
        var dataBytes = checked(frames * 4);
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + dataBytes);
        "WAVEfmt "u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], 2);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], Rate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], 4);
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], dataBytes);
    }
}

/// <summary>What a recorded sound is called, made safe to use as a file's name.</summary>
public static class RecordingNames
{
    public const string DefaultName = "My recording";
    public const int MaxLength = 60;

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    /// <summary>
    /// What she typed, with anything a file's name can't hold turned into a space, extra spaces and trailing dots
    /// removed, and no more than <see cref="MaxLength"/> characters. Nothing left is <see cref="DefaultName"/>. Names
    /// Windows keeps for itself ("CON") get "My " in front.
    /// </summary>
    public static string Sanitize(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder();
        var space = true;
        foreach (var character in name ?? string.Empty)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character) || Array.IndexOf(invalid, character) >= 0)
            {
                if (!space)
                {
                    builder.Append(' ');
                    space = true;
                }

                continue;
            }

            builder.Append(character);
            space = false;
        }

        var cleaned = builder.ToString().Trim();
        var firstPart = cleaned.Split('.', 2)[0].TrimEnd();
        if (DeviceNames.Contains(firstPart))
        {
            cleaned = "My " + cleaned;
        }

        if (cleaned.Length > MaxLength)
        {
            var cut = MaxLength;
            if (char.IsHighSurrogate(cleaned[cut - 1]))
            {
                cut--;
            }

            cleaned = cleaned[..cut];
        }

        cleaned = cleaned.TrimEnd(' ', '.');
        return cleaned.Length == 0 ? DefaultName : cleaned;
    }
}
