using System.Buffers;
using System.Net;
using System.Net.Http.Headers;

namespace StreamStudio.Core.Tools;

/// <summary>The server answered a ranged request with the whole file (or something else), so ranged reading can't work.</summary>
internal sealed class RangeNotSupportedException(string message) : IOException(message);

/// <summary>
/// A read-only, seekable view of a file on a web server that downloads only the parts that are read, using HTTP
/// Range requests. It lets Stream Studio take game capture's few small files out of the 188 MB OBS zip it already
/// trusts (by its pinned fingerprint) without downloading the whole zip again.
/// </summary>
internal sealed class HttpRangeStream : Stream
{
    public const int BlockSize = 256 * 1024;
    private const int MaxFetchBytes = 4 * 1024 * 1024;
    private const long MaxCachedBytes = 8 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly Uri _url;
    private readonly long _length;
    private readonly TimeSpan _requestTimeout;
    private readonly int _maxRequests;
    private readonly LinkedList<Chunk> _chunks = new();
    private long _position;
    private long _cachedBytes;

    /// <param name="length">The file's known size; every answer must agree with it.</param>
    /// <param name="maxRequests">A ceiling, so a misbehaving server can't make this download the file piece by piece.</param>
    public HttpRangeStream(HttpClient http, Uri url, long length, TimeSpan? requestTimeout = null, int maxRequests = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        _http = http;
        _url = url;
        _length = length;
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(30);
        _maxRequests = maxRequests;
    }

    public int Requests { get; private set; }

    public long BytesFetched { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
        {
            throw new IOException("Can't seek before the start of the file.");
        }

        _position = target;
        return target;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    // Zip reading here is asynchronous; this is only for callers that read synchronously (always on the thread pool).
    public override int Read(Span<byte> buffer)
    {
        var rented = ArrayPool<byte>.Shared.Rent(buffer.Length);
        try
        {
            var read = ReadAsync(rented.AsMemory(0, buffer.Length)).AsTask().GetAwaiter().GetResult();
            rented.AsSpan(0, read).CopyTo(buffer);
            return read;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0 || _position >= _length)
        {
            return 0;
        }

        var chunk = Find(_position) ?? await FetchAsync(_position, buffer.Length, cancellationToken).ConfigureAwait(false);
        var offset = (int)(_position - chunk.Start);
        var count = Math.Min(buffer.Length, chunk.Data.Length - offset);
        chunk.Data.AsSpan(offset, count).CopyTo(buffer.Span);
        _position += count;
        return count;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private Chunk? Find(long position)
    {
        for (var node = _chunks.First; node is not null; node = node.Next)
        {
            if (position >= node.Value.Start && position < node.Value.Start + node.Value.Data.Length)
            {
                if (node != _chunks.First)
                {
                    _chunks.Remove(node);
                    _chunks.AddFirst(node);
                }

                return node.Value;
            }
        }

        return null;
    }

    private async Task<Chunk> FetchAsync(long position, int wanted, CancellationToken cancellationToken)
    {
        if (Requests >= _maxRequests)
        {
            throw new IOException("Too many download requests for one file.");
        }

        var start = position / BlockSize * BlockSize;
        var end = Math.Min(_length, Math.Min(start + MaxFetchBytes, Math.Max(start + BlockSize, (position + wanted + BlockSize - 1) / BlockSize * BlockSize)));
        Requests++;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, _url);
        request.Headers.Range = new RangeHeaderValue(start, end - 1);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.PartialContent)
        {
            throw new RangeNotSupportedException($"The server answered a ranged request with {(int)response.StatusCode}.");
        }

        var range = response.Content.Headers.ContentRange;
        if (range is not { HasRange: true, HasLength: true } || range.From != start || range.To != end - 1 || range.Length != _length)
        {
            throw new RangeNotSupportedException("The server sent a different part of the file than was asked for.");
        }

        var data = new byte[end - start];
        await using (var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
        {
            await body.ReadExactlyAsync(data, timeout.Token).ConfigureAwait(false);
        }

        BytesFetched += data.Length;
        var chunk = new Chunk(start, data);
        _chunks.AddFirst(chunk);
        _cachedBytes += data.Length;
        while (_cachedBytes > MaxCachedBytes && _chunks.Count > 1)
        {
            _cachedBytes -= _chunks.Last!.Value.Data.Length;
            _chunks.RemoveLast();
        }

        return chunk;
    }

    private sealed record Chunk(long Start, byte[] Data);
}
