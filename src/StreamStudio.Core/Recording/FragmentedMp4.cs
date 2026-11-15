using System.Buffers.Binary;

namespace StreamStudio.Core.Recording;

/// <summary>Freezes only complete movie fragments near the end, without copying an hours-long recording.</summary>
internal static class FragmentedMp4
{
    private sealed record Box(long Offset, long Size, int Header, string Type);
    private sealed record Fragment(long Offset, long End, ulong DecodeTime, bool Keyframe);

    public static async Task SnapshotTailAsync(string sourcePath, string targetPath, TimeSpan duration, CancellationToken ct, long? byteLimit = null)
    {
        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var limit = Math.Min(source.Length, byteLimit ?? source.Length);
        Box? movie = null;
        var headers = new List<Box>();
        var fragments = new List<Fragment>();
        uint videoId = 0;
        uint timescale = 0;
        Box? pending = null;
        ulong? decodeTime = null;
        var keyframe = false;
        for (long offset = 0; offset < limit;)
        {
            ct.ThrowIfCancellationRequested();
            var box = ReadBox(source, offset, limit);
            if (box is null) break;
            if (box.Type is "ftyp" or "moov")
            {
                headers.Add(box);
                if (box.Type == "moov")
                {
                    movie = box;
                    (videoId, timescale) = VideoTrack(ReadPayload(source, box));
                }
            }
            else if (box.Type == "moof")
            {
                pending = box;
                (decodeTime, keyframe) = VideoTiming(ReadPayload(source, box), videoId);
            }
            else if (box.Type == "mdat" && pending is not null && decodeTime is { } time)
            {
                fragments.Add(new Fragment(pending.Offset, box.Offset + box.Size, time, keyframe));
                pending = null;
            }

            offset += box.Size;
        }

        if (movie is null || timescale == 0 || fragments.Count == 0)
            throw new InvalidDataException("The recording does not have a complete video fragment yet.");

        var cutoff = (double)fragments[^1].DecodeTime / timescale - duration.TotalSeconds;
        var first = Math.Max(0, fragments.FindLastIndex(f => f.Keyframe && (double)f.DecodeTime / timescale <= cutoff));
        using var target = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[64 * 1024];
        foreach (var header in headers) await CopyRangeAsync(source, target, header.Offset, header.Size, buffer, ct).ConfigureAwait(false);
        foreach (var fragment in fragments.Skip(first))
            await CopyRangeAsync(source, target, fragment.Offset, fragment.End - fragment.Offset, buffer, ct).ConfigureAwait(false);
    }

    private static Box? ReadBox(Stream stream, long offset, long limit)
    {
        if (limit - offset < 8) return null;
        stream.Position = offset;
        Span<byte> bytes = stackalloc byte[16];
        stream.ReadExactly(bytes[..8]);
        long size = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        var header = 8;
        if (size == 1)
        {
            if (limit - offset < 16) return null;
            stream.ReadExactly(bytes[8..]);
            var extended = BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]);
            if (extended > long.MaxValue) throw new InvalidDataException("Invalid movie box size.");
            size = (long)extended;
            header = 16;
        }

        // A zero-size/open-ended box is not a completed fragment.
        if (size == 0 || size > limit - offset) return null;
        if (size < header) throw new InvalidDataException("Invalid movie box size.");
        return new Box(offset, size, header, System.Text.Encoding.ASCII.GetString(bytes[4..8]));
    }

    private static byte[] ReadPayload(Stream source, Box box)
    {
        if (box.Size - box.Header > 4 * 1024 * 1024) throw new InvalidDataException("Movie metadata is too large.");
        var data = new byte[(int)(box.Size - box.Header)];
        source.Position = box.Offset + box.Header;
        source.ReadExactly(data);
        return data;
    }

    private static List<(string Type, byte[] Data)> Children(byte[] data)
    {
        var children = new List<(string, byte[])>();
        using var stream = new MemoryStream(data, writable: false);
        for (long offset = 0; offset < data.Length;)
        {
            var box = ReadBox(stream, offset, data.Length) ?? throw new InvalidDataException("Incomplete movie metadata.");
            children.Add((box.Type, ReadPayload(stream, box)));
            offset += box.Size;
        }

        return children;
    }

    private static (uint Id, uint Timescale) VideoTrack(byte[] movie)
    {
        foreach (var track in Children(movie).Where(b => b.Type == "trak"))
        {
            var children = Children(track.Data);
            var tkhd = children.FirstOrDefault(b => b.Type == "tkhd").Data;
            var mdia = children.FirstOrDefault(b => b.Type == "mdia").Data;
            if (tkhd is null || tkhd.Length == 0 || mdia is null) continue;
            var media = Children(mdia);
            var handler = media.FirstOrDefault(b => b.Type == "hdlr").Data;
            var mdhd = media.FirstOrDefault(b => b.Type == "mdhd").Data;
            if (handler is null || handler.Length < 12 || !handler.AsSpan(8, 4).SequenceEqual("vide"u8) || mdhd is null || mdhd.Length == 0)
                continue;
            var trackOffset = tkhd[0] == 1 ? 20 : 12;
            var timeOffset = mdhd[0] == 1 ? 20 : 12;
            if (tkhd.Length < trackOffset + 4 || mdhd.Length < timeOffset + 4)
                throw new InvalidDataException("Incomplete movie track.");
            return (BinaryPrimitives.ReadUInt32BigEndian(tkhd.AsSpan(trackOffset)),
                BinaryPrimitives.ReadUInt32BigEndian(mdhd.AsSpan(timeOffset)));
        }

        throw new InvalidDataException("The recording has no video track.");
    }

    private static (ulong? Time, bool Keyframe) VideoTiming(byte[] movieFragment, uint videoId)
    {
        foreach (var track in Children(movieFragment).Where(b => b.Type == "traf"))
        {
            var children = Children(track.Data);
            var tfhd = children.FirstOrDefault(b => b.Type == "tfhd").Data;
            var tfdt = children.FirstOrDefault(b => b.Type == "tfdt").Data;
            var trun = children.FirstOrDefault(b => b.Type == "trun").Data;
            if (tfhd is null || tfhd.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(tfhd.AsSpan(4)) != videoId || tfdt is null)
                continue;
            if (tfdt.Length < 8 || (tfdt[0] == 1 && tfdt.Length < 12))
                throw new InvalidDataException("Incomplete movie timing.");
            var time = tfdt[0] == 1
                ? BinaryPrimitives.ReadUInt64BigEndian(tfdt.AsSpan(4))
                : BinaryPrimitives.ReadUInt32BigEndian(tfdt.AsSpan(4));
            uint sampleFlags = 0;
            var flags = BinaryPrimitives.ReadUInt32BigEndian(tfhd) & 0x00ffffff;
            var offset = 8 + ((flags & 1) != 0 ? 8 : 0) + ((flags & 2) != 0 ? 4 : 0)
                + ((flags & 8) != 0 ? 4 : 0) + ((flags & 16) != 0 ? 4 : 0);
            if ((flags & 32) != 0) sampleFlags = UInt32At(tfhd, offset);
            if (trun is not null)
            {
                flags = UInt32At(trun, 0) & 0x00ffffff;
                offset = 8 + ((flags & 1) != 0 ? 4 : 0);
                if ((flags & 4) != 0) sampleFlags = UInt32At(trun, offset);
                else if ((flags & 0x400) != 0)
                    sampleFlags = UInt32At(trun, offset + ((flags & 0x100) != 0 ? 4 : 0) + ((flags & 0x200) != 0 ? 4 : 0));
            }
            return (time, (sampleFlags & 0x10000) == 0);
        }

        return (null, false);
    }

    private static uint UInt32At(byte[] data, int offset) => data.Length >= offset + 4
        ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset))
        : throw new InvalidDataException("Incomplete movie sample flags.");

    private static async Task CopyRangeAsync(Stream source, Stream target, long offset, long count, byte[] buffer, CancellationToken ct)
    {
        source.Position = offset;
        while (count > 0)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count)), ct).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("The recording changed while making a clip.");
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            count -= read;
        }
    }
}
