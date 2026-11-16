using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace StreamStudio.Core.Recording;

/// <summary>Freezes only complete movie fragments near the end, without copying an hours-long recording.</summary>
/// <remarks>
/// Finding the fragments reads only each top-level box's header, and only fragments near the end are parsed, newest
/// first. With a <see cref="FragmentIndex"/> kept for a recording that's still growing, the next clip only reads the
/// boxes written since the last one.
/// </remarks>
internal static class FragmentedMp4
{
    private const int MaxMetadataSize = 4 * 1024 * 1024;
    private const int CopyBufferSize = 256 * 1024;
    private static readonly uint Ftyp = FourCc("ftyp"u8);
    private static readonly uint Moov = FourCc("moov"u8);
    private static readonly uint Moof = FourCc("moof"u8);
    private static readonly uint Mdat = FourCc("mdat"u8);
    private static readonly uint Trak = FourCc("trak"u8);
    private static readonly uint Tkhd = FourCc("tkhd"u8);
    private static readonly uint Mdia = FourCc("mdia"u8);
    private static readonly uint Hdlr = FourCc("hdlr"u8);
    private static readonly uint Mdhd = FourCc("mdhd"u8);
    private static readonly uint Traf = FourCc("traf"u8);
    private static readonly uint Tfhd = FourCc("tfhd"u8);
    private static readonly uint Tfdt = FourCc("tfdt"u8);
    private static readonly uint Trun = FourCc("trun"u8);

    internal readonly record struct Box(long Offset, long Size, int Header, uint Type);

    /// <summary>A moof box and the end of the mdat after it. <see cref="VideoId"/> is the video track known when it was read.</summary>
    internal readonly record struct Fragment(long Offset, long Size, int Header, uint VideoId, long End);

    public static async Task SnapshotTailAsync(string sourcePath, string targetPath, TimeSpan duration, CancellationToken ct,
        long? byteLimit = null, FragmentIndex? index = null)
    {
        using var source = File.OpenHandle(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = RandomAccess.GetLength(source);
        var limit = Math.Min(length, byteLimit ?? length);
        index ??= new FragmentIndex();
        if (!index.IsFor(sourcePath, limit)) index.Reset(sourcePath);
        Scan(source, index, limit, ct);
        List<Fragment>? fragments;
        while ((fragments = Select(source, index, duration, ct)) is null)
        {
            // The recording's times went backwards, so a fragment dropped by an earlier clip may be needed again.
            index.Reset(sourcePath);
            Scan(source, index, limit, ct);
        }

        var total = index.Headers.Sum(h => h.Size) + fragments.Sum(f => f.End - f.Offset);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, PreallocationSize = total };
        using var target = new FileStream(targetPath, options);
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            foreach (var header in index.Headers) await CopyRangeAsync(source, target, header.Offset, header.Size, buffer, ct).ConfigureAwait(false);

            // Fragments are normally back to back, so neighbours are copied as one range.
            for (var i = 0; i < fragments.Count;)
            {
                var start = fragments[i].Offset;
                var end = fragments[i].End;
                while (++i < fragments.Count && fragments[i].Offset == end) end = fragments[i].End;
                await CopyRangeAsync(source, target, start, end - start, buffer, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads the header of each top-level box the index hasn't seen yet, up to the last complete one.</summary>
    private static void Scan(SafeFileHandle source, FragmentIndex index, long limit, CancellationToken ct)
    {
        Span<byte> header = stackalloc byte[16];
        for (var offset = index.ScannedTo; offset < limit;)
        {
            ct.ThrowIfCancellationRequested();
            if (ReadBox(source, offset, limit, header) is not { } box) break;
            if (box.Type == Ftyp)
            {
                index.Headers.Add(box);
            }
            else if (box.Type == Moov)
            {
                var (videoId, timescale) = VideoTrack(source, box);
                index.Headers.Add(box);
                index.HasMovie = true;
                index.VideoId = videoId;
                index.Timescale = timescale;
            }
            else if (box.Type == Moof)
            {
                index.Pending = new Fragment(box.Offset, box.Size, box.Header, index.VideoId, End: 0);
            }
            else if (box.Type == Mdat && index.Pending is { } fragment)
            {
                index.Fragments.Add(fragment with { End = box.Offset + box.Size });
                index.Pending = null;
            }

            offset += box.Size;
            index.ScannedTo = offset;
        }
    }

    /// <summary>
    /// The fragments a clip copies, oldest first: from the last keyframe at least <paramref name="duration"/> before the
    /// newest fragment, or all of them when there's no such keyframe. Null when a dropped fragment might be needed.
    /// </summary>
    private static List<Fragment>? Select(SafeFileHandle source, FragmentIndex index, TimeSpan duration, CancellationToken ct)
    {
        if (!index.HasMovie || index.Timescale == 0)
            throw new InvalidDataException("The recording does not have a complete video fragment yet.");

        var timescale = index.Timescale;
        var selected = new List<Fragment>();
        double? cutoff = null;
        var first = -1;
        for (var i = index.Fragments.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var fragment = index.Fragments[i];
            var (decodeTime, keyframe) = VideoTiming(source, fragment);
            if (decodeTime is not { } time) continue;
            selected.Add(fragment);
            if (cutoff is null)
            {
                cutoff = (double)time / timescale - duration.TotalSeconds;
                if (index.KeptFrom is { } kept && (cutoff < kept.Cutoff || timescale != kept.Timescale)) return null;
            }

            if (keyframe && (double)time / timescale <= cutoff)
            {
                first = i;
                break;
            }
        }

        if (selected.Count == 0)
            throw new InvalidDataException("The recording does not have a complete video fragment yet.");

        if (first > 0)
        {
            // A later clip's cutoff is no earlier than this one, so it starts at this keyframe or a newer one.
            index.Fragments.RemoveRange(0, first);
            index.KeptFrom = (cutoff!.Value, timescale);
        }

        selected.Reverse();
        return selected;
    }

    private static Box? ReadBox(SafeFileHandle source, long offset, long limit, Span<byte> bytes)
    {
        if (limit - offset < 8) return null;
        ReadExactly(source, bytes[..8], offset);
        long size = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        var header = 8;
        if (size == 1)
        {
            if (limit - offset < 16) return null;
            ReadExactly(source, bytes[8..16], offset + 8);
            var extended = BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]);
            if (extended > long.MaxValue) throw new InvalidDataException("Invalid movie box size.");
            size = (long)extended;
            header = 16;
        }

        // A zero-size/open-ended box is not a completed fragment.
        if (size == 0 || size > limit - offset) return null;
        if (size < header) throw new InvalidDataException("Invalid movie box size.");
        return new Box(offset, size, header, BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]));
    }

    private static (uint Id, uint Timescale) VideoTrack(SafeFileHandle source, Box movie)
    {
        var payload = RentPayload(source, movie.Offset, movie.Size, movie.Header, out var length);
        try
        {
            return VideoTrack(payload.AsSpan(0, length));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    private static (ulong? Time, bool Keyframe) VideoTiming(SafeFileHandle source, Fragment fragment)
    {
        var payload = RentPayload(source, fragment.Offset, fragment.Size, fragment.Header, out var length);
        try
        {
            return VideoTiming(payload.AsSpan(0, length), fragment.VideoId);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    private static byte[] RentPayload(SafeFileHandle source, long offset, long size, int header, out int length)
    {
        if (size - header > MaxMetadataSize) throw new InvalidDataException("Movie metadata is too large.");
        length = (int)(size - header);
        var payload = ArrayPool<byte>.Shared.Rent(Math.Max(1, length));
        try
        {
            ReadExactly(source, payload.AsSpan(0, length), offset + header);
            return payload;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(payload);
            throw;
        }
    }

    private static (uint Id, uint Timescale) VideoTrack(ReadOnlySpan<byte> movie)
    {
        CheckChildren(movie);
        for (var offset = 0; NextChild(movie, ref offset, out var type, out var track);)
        {
            if (type != Trak) continue;
            var hasTrackHeader = FindChild(track, Tkhd, out var tkhd);
            var hasMedia = FindChild(track, Mdia, out var mdia);
            if (!hasTrackHeader || tkhd.IsEmpty || !hasMedia) continue;
            var hasHandler = FindChild(mdia, Hdlr, out var handler);
            var hasMediaHeader = FindChild(mdia, Mdhd, out var mdhd);
            if (!hasHandler || handler.Length < 12 || !handler.Slice(8, 4).SequenceEqual("vide"u8) || !hasMediaHeader || mdhd.IsEmpty)
                continue;
            var trackOffset = tkhd[0] == 1 ? 20 : 12;
            var timeOffset = mdhd[0] == 1 ? 20 : 12;
            if (tkhd.Length < trackOffset + 4 || mdhd.Length < timeOffset + 4)
                throw new InvalidDataException("Incomplete movie track.");
            return (BinaryPrimitives.ReadUInt32BigEndian(tkhd[trackOffset..]),
                BinaryPrimitives.ReadUInt32BigEndian(mdhd[timeOffset..]));
        }

        throw new InvalidDataException("The recording has no video track.");
    }

    private static (ulong? Time, bool Keyframe) VideoTiming(ReadOnlySpan<byte> movieFragment, uint videoId)
    {
        CheckChildren(movieFragment);
        for (var offset = 0; NextChild(movieFragment, ref offset, out var type, out var track);)
        {
            if (type != Traf) continue;
            var hasHeader = FindChild(track, Tfhd, out var tfhd);
            var hasTime = FindChild(track, Tfdt, out var tfdt);
            var hasRun = FindChild(track, Trun, out var trun);
            if (!hasHeader || tfhd.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(tfhd[4..]) != videoId || !hasTime)
                continue;
            if (tfdt.Length < 8 || (tfdt[0] == 1 && tfdt.Length < 12))
                throw new InvalidDataException("Incomplete movie timing.");
            var time = tfdt[0] == 1
                ? BinaryPrimitives.ReadUInt64BigEndian(tfdt[4..])
                : BinaryPrimitives.ReadUInt32BigEndian(tfdt[4..]);
            uint sampleFlags = 0;
            var flags = BinaryPrimitives.ReadUInt32BigEndian(tfhd) & 0x00ffffff;
            var at = 8 + ((flags & 1) != 0 ? 8 : 0) + ((flags & 2) != 0 ? 4 : 0)
                + ((flags & 8) != 0 ? 4 : 0) + ((flags & 16) != 0 ? 4 : 0);
            if ((flags & 32) != 0) sampleFlags = UInt32At(tfhd, at);
            if (hasRun)
            {
                flags = UInt32At(trun, 0) & 0x00ffffff;
                at = 8 + ((flags & 1) != 0 ? 4 : 0);
                if ((flags & 4) != 0) sampleFlags = UInt32At(trun, at);
                else if ((flags & 0x400) != 0)
                    sampleFlags = UInt32At(trun, at + ((flags & 0x100) != 0 ? 4 : 0) + ((flags & 0x200) != 0 ? 4 : 0));
            }

            return (time, (sampleFlags & 0x10000) == 0);
        }

        return (null, false);
    }

    /// <summary>The first child of <paramref name="type"/>, after checking every child is complete.</summary>
    private static bool FindChild(ReadOnlySpan<byte> data, uint type, out ReadOnlySpan<byte> found)
    {
        found = default;
        var any = false;
        for (var offset = 0; NextChild(data, ref offset, out var childType, out var payload);)
        {
            if (!any && childType == type)
            {
                found = payload;
                any = true;
            }
        }

        return any;
    }

    private static void CheckChildren(ReadOnlySpan<byte> data)
    {
        for (var offset = 0; NextChild(data, ref offset, out _, out _);)
        {
        }
    }

    /// <summary>Reads the child box at <paramref name="offset"/> and moves past it; false after the last one.</summary>
    private static bool NextChild(ReadOnlySpan<byte> data, scoped ref int offset, out uint type, out ReadOnlySpan<byte> payload)
    {
        type = 0;
        payload = default;
        if (offset >= data.Length) return false;
        var remaining = data.Length - offset;
        if (remaining < 8) throw IncompleteMetadata();
        long size = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
        var header = 8;
        if (size == 1)
        {
            if (remaining < 16) throw IncompleteMetadata();
            var extended = BinaryPrimitives.ReadUInt64BigEndian(data[(offset + 8)..]);
            if (extended > long.MaxValue) throw new InvalidDataException("Invalid movie box size.");
            size = (long)extended;
            header = 16;
        }

        if (size == 0 || size > remaining) throw IncompleteMetadata();
        if (size < header) throw new InvalidDataException("Invalid movie box size.");
        type = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 4)..]);
        payload = data.Slice(offset + header, (int)size - header);
        offset += (int)size;
        return true;
    }

    private static InvalidDataException IncompleteMetadata() => new("Incomplete movie metadata.");

    private static uint UInt32At(ReadOnlySpan<byte> data, int offset) => data.Length >= offset + 4
        ? BinaryPrimitives.ReadUInt32BigEndian(data[offset..])
        : throw new InvalidDataException("Incomplete movie sample flags.");

    private static uint FourCc(ReadOnlySpan<byte> name) => BinaryPrimitives.ReadUInt32BigEndian(name);

    private static void ReadExactly(SafeFileHandle source, Span<byte> buffer, long offset)
    {
        while (!buffer.IsEmpty)
        {
            var read = RandomAccess.Read(source, buffer, offset);
            if (read == 0) throw new EndOfStreamException("The recording ended while making a clip.");
            buffer = buffer[read..];
            offset += read;
        }
    }

    private static async Task CopyRangeAsync(SafeFileHandle source, Stream target, long offset, long count, byte[] buffer, CancellationToken ct)
    {
        while (count > 0)
        {
            var read = await RandomAccess.ReadAsync(source, buffer.AsMemory(0, (int)Math.Min(buffer.Length, count)), offset, ct).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("The recording changed while making a clip.");
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            offset += read;
            count -= read;
        }
    }
}
