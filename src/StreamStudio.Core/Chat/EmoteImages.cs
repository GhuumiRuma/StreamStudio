using System.Buffers.Binary;
using System.Net;
using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Chat;

/// <summary>
/// Where the chat window may fetch emote pictures from: Twitch's emote server, over HTTPS, and nowhere else. A message
/// can't point it anywhere else, and the server can't send it elsewhere (redirects aren't followed).
/// </summary>
public static class EmoteImagePolicy
{
    public const string Host = "static-cdn.jtvnw.net";

    public const string PathPrefix = "/emoticons/v2/";

    /// <summary>The biggest picture fetched. Twitch's emote pictures are a few kilobytes.</summary>
    public const int MaxBytes = 512 * 1024;

    /// <summary>The widest or tallest picture kept, in pixels. Twitch's are 112 at most.</summary>
    public const int MaxPixels = 256;

    /// <summary>Pictures kept in memory, the most recently shown first.</summary>
    public const int Capacity = 300;

    /// <summary>
    /// Pictures waiting for their turn or on their way, all told. Past this, a new emote shows its words until there's
    /// room, and nothing piles up.
    /// </summary>
    public const int MaxPending = 32;

    /// <summary>How long a picture has to arrive, counted from when it's asked for (waiting for its turn included).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>A picture that couldn't load is tried again after this; until then the emote's text shows.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    public static bool IsAllowed(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsAllowed(uri);

    public static bool IsAllowed(Uri? uri) =>
        uri is { IsAbsoluteUri: true }
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
        && IsHost(uri.IdnHost)
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && uri.AbsolutePath.StartsWith(PathPrefix, StringComparison.Ordinal)
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0;

    // The name that's actually looked up, letter for letter: a lookalike (a Cyrillic "е", a dotless "ı") is another host.
    private static bool IsHost(string host) => host.All(char.IsAscii) && string.Equals(host, Host, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The still picture of a Twitch emote (its "static" format, always a PNG), so an animated emote shows one frame
    /// and stays small. Any other address is returned as it is.
    /// </summary>
    public static string Still(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        const string animated = "/default/";
        var start = $"https://{Host}{PathPrefix}";
        if (!url.StartsWith(start, StringComparison.Ordinal)) return url;
        var at = url.IndexOf(animated, start.Length, StringComparison.Ordinal);
        return at < 0 ? url : string.Concat(url.AsSpan(0, at), "/static/", url.AsSpan(at + animated.Length));
    }

    /// <summary>
    /// The size a PNG says it is, read from its header before anything is unpacked, so a small file that claims to be
    /// a huge picture is turned away first. False for anything that isn't a PNG.
    /// </summary>
    public static bool TryReadPngSize(ReadOnlySpan<byte> bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (bytes.Length < 24 || !bytes.StartsWith(signature) || !bytes.Slice(12, 4).SequenceEqual("IHDR"u8)) return false;
        var w = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16, 4));
        var h = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20, 4));
        if (w is 0 or > int.MaxValue || h is 0 or > int.MaxValue) return false;
        width = (int)w;
        height = (int)h;
        return true;
    }

    /// <summary>True for a PNG no wider or taller than <see cref="MaxPixels"/>.</summary>
    public static bool IsSmallPng(ReadOnlySpan<byte> bytes) =>
        TryReadPngSize(bytes, out var width, out var height) && width <= MaxPixels && height <= MaxPixels;
}

/// <summary>
/// Emote pictures for the chat window, fetched only from <see cref="EmoteImagePolicy"/>'s host and kept in memory. Each
/// picture must be small and arrive in time, or the emote's text shows instead; only the most recently shown are kept.
/// Four load at once and at most <see cref="EmoteImagePolicy.MaxPending"/> wait or load in all; each has
/// <see cref="EmoteImagePolicy.Timeout"/> from when it's asked for, so nothing waits for ever.
/// </summary>
/// <typeparam name="TImage">The app's picture type, made by the decode function (on whatever thread it chooses).</typeparam>
public sealed class EmoteImages<TImage> : IDisposable where TImage : class
{
    private const int MaxFetches = 4;
    private readonly Func<byte[], Task<TImage?>> _decode;
    private readonly ILogger _logger;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly int _capacity;
    private readonly int _maxBytes;
    private readonly int _maxPending;
    private readonly TimeSpan _timeout;
    private readonly SemaphoreSlim _fetches = new(MaxFetches, MaxFetches);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _recent = new();
    private readonly Dictionary<string, Task<TImage?>> _loading = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <param name="decode">Turns a picture's bytes into the app's picture (first frame only), or null when it can't.</param>
    /// <param name="handler">For tests; the app uses its own, which never follows redirects.</param>
    /// <param name="maxPending">Pictures waiting for their turn or on their way, all told.</param>
    public EmoteImages(
        Func<byte[], Task<TImage?>> decode,
        ILogger logger,
        HttpMessageHandler? handler = null,
        TimeProvider? time = null,
        int capacity = EmoteImagePolicy.Capacity,
        int maxBytes = EmoteImagePolicy.MaxBytes,
        TimeSpan? timeout = null,
        int maxPending = EmoteImagePolicy.MaxPending)
    {
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPending, 1);
        if (timeout is { } limit) ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero, nameof(timeout));
        _decode = decode;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _capacity = capacity;
        _maxBytes = maxBytes;
        _maxPending = maxPending;
        _timeout = timeout ?? EmoteImagePolicy.Timeout;
        _http = new HttpClient(handler ?? CreateHandler(), disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }

    /// <summary>A picture finished loading, or couldn't load. Raised on any thread.</summary>
    public event EventHandler? Loaded;

    /// <summary>Pictures (and pictures that couldn't load) kept right now.</summary>
    public int Count { get { lock (_gate) return _entries.Count; } }

    /// <summary>Pictures waiting for their turn or on their way right now: never more than the limit.</summary>
    public int Pending { get { lock (_gate) return _loading.Count; } }

    /// <summary>
    /// The picture, when it's known: true with the picture, or true with null when it can't be shown (it isn't from
    /// Twitch's emote server, or it couldn't load), so the emote's text shows. False when it hasn't loaded yet.
    /// </summary>
    public bool TryGet(string? url, out TImage? image)
    {
        image = null;
        if (!EmoteImagePolicy.IsAllowed(url)) return true;
        lock (_gate)
        {
            if (!_entries.TryGetValue(url!, out var node)) return false;
            if (IsStale(node.Value))
            {
                Forget(node);
                return false;
            }

            Touch(node);
            image = node.Value.Image;
            return true;
        }
    }

    /// <summary>True while the picture is on its way.</summary>
    public bool IsLoading(string? url)
    {
        if (url is null) return false;
        lock (_gate) return _loading.ContainsKey(url);
    }

    /// <summary>
    /// Fetches the picture unless it's known or on its way. Never throws: it ends with null when it can't load. When
    /// too many are on their way already, it ends with null at once and remembers nothing (<see cref="TryGet"/> stays
    /// false and <see cref="IsLoading"/> false), so the emote's text shows and it can be asked for again later.
    /// </summary>
    public Task<TImage?> LoadAsync(string? url)
    {
        if (!EmoteImagePolicy.IsAllowed(url)) return Task.FromResult<TImage?>(null);
        var key = url!;
        lock (_gate)
        {
            if (_disposed) return Task.FromResult<TImage?>(null);
            if (_entries.TryGetValue(key, out var node))
            {
                if (!IsStale(node.Value))
                {
                    Touch(node);
                    return Task.FromResult(node.Value.Image);
                }

                Forget(node);
            }

            if (_loading.TryGetValue(key, out var pending)) return pending;
            if (_loading.Count >= _maxPending) return Task.FromResult<TImage?>(null);

            // The time limit starts now, so waiting for a turn counts too. Started inside the lock, so it can't finish
            // (and remove itself) before it's in the list.
            var deadline = new CancellationTokenSource(_timeout, _time);
            var task = Task.Run(() => FetchAsync(key, deadline));
            _loading[key] = task;
            return task;
        }
    }

    /// <summary>The app's handler: Twitch's server can't redirect it anywhere, and no cookies are kept.</summary>
    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = EmoteImagePolicy.Timeout,
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        MaxResponseHeadersLength = 64,
    };

    private async Task<TImage?> FetchAsync(string url, CancellationTokenSource deadline)
    {
        TImage? image = null;
        try
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, deadline.Token);
            await _fetches.WaitAsync(cancel.Token).ConfigureAwait(false);
            try
            {
                var bytes = await DownloadAsync(url, cancel.Token).ConfigureAwait(false);
                if (bytes is not null)
                {
                    image = await _decode(bytes).ConfigureAwait(false);
                }
            }
            finally
            {
                _fetches.Release();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            _logger.LogDebug("An emote picture didn't arrive in time, so its text shows instead.");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "An emote picture couldn't load, so its text shows instead.");
        }
        finally
        {
            deadline.Dispose();
        }

        bool stored;
        lock (_gate)
        {
            _loading.Remove(url);
            stored = !_disposed;
            if (stored) Store(url, image);
        }

        if (stored) Loaded?.Invoke(this, EventArgs.Empty);
        return image;
    }

    /// <summary>The picture's bytes, or null when the answer isn't a small picture from the emote server itself.</summary>
    private async Task<byte[]?> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("image/png");
        request.Headers.Accept.ParseAdd("image/*;q=0.8");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK
            || !EmoteImagePolicy.IsAllowed(response.RequestMessage?.RequestUri)
            || response.Content.Headers.ContentType?.MediaType is not { } media
            || !media.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            || response.Content.Headers.ContentLength > _maxBytes)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > _maxBytes) return null;
            bytes.Write(chunk, 0, read);
        }

        return bytes.Length > 0 && EmoteImagePolicy.IsSmallPng(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)) ? bytes.ToArray() : null;
    }

    private bool IsStale(Entry entry) => entry.Image is null && _time.GetUtcNow() - entry.Stored >= EmoteImagePolicy.RetryAfter;

    private void Store(string url, TImage? image)
    {
        if (_entries.TryGetValue(url, out var old)) Forget(old);
        _entries[url] = _recent.AddFirst(new Entry(url, image, _time.GetUtcNow()));
        while (_entries.Count > _capacity && _recent.Last is { } oldest) Forget(oldest);
    }

    private void Touch(LinkedListNode<Entry> node)
    {
        if (ReferenceEquals(_recent.First, node)) return;
        _recent.Remove(node);
        _recent.AddFirst(node);
    }

    private void Forget(LinkedListNode<Entry> node)
    {
        _recent.Remove(node);
        _entries.Remove(node.Value.Url);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _entries.Clear();
            _recent.Clear();
        }

        _stop.Cancel();
        _http.Dispose();
    }

    private sealed record Entry(string Url, TImage? Image, DateTimeOffset Stored);
}
