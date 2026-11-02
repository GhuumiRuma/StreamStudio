using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Chat;

namespace StreamStudio.Core.Tests.Chat;

/// <summary>
/// Emote pictures for the chat window: fetched from Twitch's emote server only, small, in time, kept in memory with a
/// limit, and the emote's words whenever a picture can't show. Every answer comes from a fake handler: no network.
/// </summary>
public sealed class EmoteImagesTests
{
    private const string Kappa = "https://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0";
    private const string Pog = "https://static-cdn.jtvnw.net/emoticons/v2/305954156/static/dark/2.0";
    private const string Lul = "https://static-cdn.jtvnw.net/emoticons/v2/425618/static/dark/2.0";

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-10-18T22:00:00Z", CultureInfo.InvariantCulture));
    private int _decodes;

    [Theory]
    [InlineData(Kappa)]
    [InlineData("https://static-cdn.jtvnw.net/emoticons/v2/emotesv2_0123456789abcdef/static/light/3.0")]
    [InlineData("https://STATIC-CDN.jtvnw.net/emoticons/v2/25/static/dark/1.0")]
    [InlineData("https://static-cdn.jtvnw.net:443/emoticons/v2/25/static/dark/2.0")]
    public void Twitchs_emote_server_over_https_is_allowed(string url)
    {
        Assert.True(EmoteImagePolicy.IsAllowed(url));
        Assert.True(EmoteImagePolicy.IsAllowed(new Uri(url)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a web address")]
    [InlineData("/emoticons/v2/25/static/dark/2.0")]
    [InlineData("http://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0")]
    [InlineData("ftp://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0")]
    [InlineData("file:///C:/Windows/emoticons/v2/25.png")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://evil.example/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://static-cdn.jtvnw.net.evil.example/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://evil-static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://jtvnw.net/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://static-cdn.jtvnw.n\u0435t/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://stat\u0131c-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://static-cdn.jtvnw.net:8443/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://user:pass@static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://static-cdn.jtvnw.net@evil.example/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://evil.example\\@static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0")]
    [InlineData("https://static-cdn.jtvnw.net/jtv_user_pictures/someone.png")]
    [InlineData("https://static-cdn.jtvnw.net/emoticons/v1/25/2.0")]
    [InlineData("https://static-cdn.jtvnw.net/emoticons/v2/../../jtv_user_pictures/someone.png")]
    [InlineData("https://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0?next=https://evil.example")]
    [InlineData("https://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0#top")]
    public void Anything_else_is_refused(string? url)
    {
        Assert.False(EmoteImagePolicy.IsAllowed(url));
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) Assert.False(EmoteImagePolicy.IsAllowed(uri));
    }

    [Fact]
    public void A_relative_or_missing_address_is_refused()
    {
        Assert.False(EmoteImagePolicy.IsAllowed((Uri?)null));
        Assert.False(EmoteImagePolicy.IsAllowed(new Uri("/emoticons/v2/25/static/dark/2.0", UriKind.Relative)));
    }

    [Theory]
    [InlineData("https://static-cdn.jtvnw.net/emoticons/v2/25/default/dark/2.0", Kappa)]
    [InlineData(
        "https://static-cdn.jtvnw.net/emoticons/v2/emotesv2_0123456789abcdef/default/light/3.0",
        "https://static-cdn.jtvnw.net/emoticons/v2/emotesv2_0123456789abcdef/static/light/3.0")]
    public void Animated_emotes_ask_for_their_still_picture(string url, string still)
    {
        Assert.Equal(still, EmoteImagePolicy.Still(url));
    }

    [Theory]
    [InlineData(Kappa)]
    [InlineData("https://evil.example/emoticons/v2/25/default/dark/2.0")]
    [InlineData("http://static-cdn.jtvnw.net/emoticons/v2/25/default/dark/2.0")]
    public void Other_addresses_are_left_as_they_are(string url)
    {
        Assert.Same(url, EmoteImagePolicy.Still(url));
    }

    [Fact]
    public void A_twitch_emote_shows_its_still_picture()
    {
        Assert.Equal(Kappa, EmoteImagePolicy.Still(new ChatFragment("Kappa", "25").EmoteUrl!));
        Assert.Throws<ArgumentNullException>(() => EmoteImagePolicy.Still(null!));
    }

    [Fact]
    public void A_pictures_size_is_read_from_its_png_header()
    {
        Assert.True(EmoteImagePolicy.TryReadPngSize(Png(112, 56), out var width, out var height));
        Assert.Equal(112, width);
        Assert.Equal(56, height);
        Assert.True(EmoteImagePolicy.IsSmallPng(Png(28, 28)));
        Assert.True(EmoteImagePolicy.IsSmallPng(Png(256, 256)));
        Assert.False(EmoteImagePolicy.IsSmallPng(Png(257, 28)));
        Assert.False(EmoteImagePolicy.IsSmallPng(Png(28, 257)));
        Assert.False(EmoteImagePolicy.IsSmallPng(Png(5000, 5000)));
    }

    [Fact]
    public void Anything_that_isnt_a_whole_png_header_is_refused()
    {
        var damaged = Png();
        damaged[1] = 0;
        var otherChunk = Png();
        "IDAT"u8.CopyTo(otherChunk.AsSpan(12));
        var huge = Png();
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(16), uint.MaxValue);

        Assert.False(EmoteImagePolicy.TryReadPngSize([], out _, out _));
        Assert.False(EmoteImagePolicy.TryReadPngSize(Png()[..23], out _, out _));
        Assert.False(EmoteImagePolicy.TryReadPngSize(damaged, out _, out _));
        Assert.False(EmoteImagePolicy.TryReadPngSize(otherChunk, out _, out _));
        Assert.False(EmoteImagePolicy.TryReadPngSize(huge, out _, out _));
        Assert.False(EmoteImagePolicy.TryReadPngSize(Png(0, 28), out _, out _));
        Assert.False(EmoteImagePolicy.TryReadPngSize(Png(28, 0), out _, out _));
        Assert.False(EmoteImagePolicy.TryReadPngSize(Gif(), out _, out _));
    }

    [Fact]
    public async Task A_picture_is_fetched_once_and_kept()
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(Ok(Png())));
        using var images = NewImages(handler);
        var loaded = 0;
        images.Loaded += (_, _) => Interlocked.Increment(ref loaded);

        Assert.False(images.TryGet(Kappa, out _));
        var picture = await images.LoadAsync(Kappa);

        Assert.Equal(64, Assert.IsType<Picture>(picture).Length);
        Assert.True(images.TryGet(Kappa, out var kept));
        Assert.Same(picture, kept);
        Assert.Same(picture, await images.LoadAsync(Kappa));
        Assert.Equal(1, loaded);
        Assert.Equal(1, _decodes);
        Assert.Equal(1, images.Count);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(new Uri(Kappa), request.Uri);
        Assert.Contains("image/png", request.Accept, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("https://evil.example/emoticons/v2/25/static/dark/2.0")]
    [InlineData("http://static-cdn.jtvnw.net/emoticons/v2/25/static/dark/2.0")]
    [InlineData("file:///C:/Windows/win.ini")]
    public async Task A_picture_from_anywhere_else_is_never_fetched(string? url)
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(Ok(Png())));
        using var images = NewImages(handler);

        Assert.Null(await images.LoadAsync(url));
        Assert.True(images.TryGet(url, out var image));
        Assert.Null(image);
        Assert.False(images.IsLoading(url));
        Assert.Empty(handler.Requests);
        Assert.Equal(0, images.Count);
    }

    [Fact]
    public async Task A_redirect_isnt_followed()
    {
        var handler = new FakeHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://evil.example/picture.png");
            return Task.FromResult(response);
        });
        using var images = NewImages(handler);

        Assert.Null(await images.LoadAsync(Kappa));
        Assert.Single(handler.Requests);
        Assert.True(images.TryGet(Kappa, out var image));
        Assert.Null(image);
        Assert.Equal(0, _decodes);
    }

    [Fact]
    public async Task An_answer_that_came_from_another_server_is_refused()
    {
        var handler = new FakeHandler((_, _) =>
        {
            var response = Ok(Png());
            response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://evil.example/emoticons/v2/25/static/dark/2.0");
            return Task.FromResult(response);
        });
        using var images = NewImages(handler);

        Assert.Null(await images.LoadAsync(Kappa));
        Assert.Equal(0, _decodes);
    }

    [Fact]
    public void The_apps_own_connection_never_follows_redirects_or_keeps_cookies()
    {
        using var handler = EmoteImages<Picture>.CreateHandler();

        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.Equal(EmoteImagePolicy.Timeout, handler.ConnectTimeout);
        Assert.Equal(64, handler.MaxResponseHeadersLength);
    }

    [Theory]
    [InlineData("not found")]
    [InlineData("a web page")]
    [InlineData("no type")]
    [InlineData("a huge picture")]
    [InlineData("a gif")]
    [InlineData("nothing")]
    [InlineData("too big, said up front")]
    [InlineData("too big, not said up front")]
    public async Task Anything_but_a_small_png_shows_the_emotes_words(string answer)
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(answer switch
        {
            "not found" => new HttpResponseMessage(HttpStatusCode.NotFound),
            "a web page" => Ok(Png(), "text/html"),
            "no type" => Ok(Png(), mediaType: null),
            "a huge picture" => Ok(Png(5000, 5000)),
            "a gif" => Ok(Gif(), "image/gif"),
            "nothing" => Ok([]),
            "too big, said up front" => Ok(Png(length: 2048)),
            "too big, not said up front" => Ok(Png(length: 2048), sayLength: false),
            _ => throw new ArgumentOutOfRangeException(nameof(answer)),
        }));
        using var images = NewImages(handler, maxBytes: 1024);

        Assert.Null(await images.LoadAsync(Kappa));
        Assert.True(images.TryGet(Kappa, out var image));
        Assert.Null(image);
        Assert.Equal(0, _decodes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_picture_right_at_the_size_limit_is_kept(bool sayLength)
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(Ok(Png(length: 1024), sayLength: sayLength)));
        using var images = NewImages(handler, maxBytes: 1024);

        Assert.Equal(1024, Assert.IsType<Picture>(await images.LoadAsync(Kappa)).Length);
    }

    [Fact]
    public async Task A_picture_that_doesnt_arrive_in_time_shows_the_words()
    {
        var handler = new FakeHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("The wait should have been cancelled.");
        });
        using var images = NewImages(handler);

        var load = images.LoadAsync(Kappa);
        await WaitUntil(() => handler.InFlight == 1);
        Assert.True(images.IsLoading(Kappa));
        _time.Advance(EmoteImagePolicy.Timeout);

        Assert.Null(await load);
        Assert.False(images.IsLoading(Kappa));
        Assert.True(images.TryGet(Kappa, out var image));
        Assert.Null(image);
    }

    [Fact]
    public async Task A_picture_that_couldnt_load_is_tried_again_five_minutes_later()
    {
        var status = HttpStatusCode.ServiceUnavailable;
        var handler = new FakeHandler((_, _) => Task.FromResult(status == HttpStatusCode.OK ? Ok(Png()) : new HttpResponseMessage(status)));
        using var images = NewImages(handler);

        Assert.Null(await images.LoadAsync(Kappa));
        status = HttpStatusCode.OK;
        _time.Advance(EmoteImagePolicy.RetryAfter - TimeSpan.FromSeconds(1));

        Assert.True(images.TryGet(Kappa, out var image));
        Assert.Null(image);
        Assert.Null(await images.LoadAsync(Kappa));
        Assert.Single(handler.Requests);

        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.False(images.TryGet(Kappa, out _));
        Assert.NotNull(await images.LoadAsync(Kappa));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Asking_again_while_it_loads_shares_the_same_fetch()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHandler(async (_, _) =>
        {
            await release.Task;
            return Ok(Png());
        });
        using var images = NewImages(handler);

        var first = images.LoadAsync(Kappa);
        var second = images.LoadAsync(Kappa);

        Assert.Same(first, second);
        Assert.True(images.IsLoading(Kappa));
        release.SetResult();
        Assert.NotNull(await first);
        Assert.Single(handler.Requests);
        Assert.False(images.IsLoading(Kappa));
    }

    [Fact]
    public async Task At_most_four_pictures_load_at_once()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHandler(async (_, _) =>
        {
            await release.Task;
            return Ok(Png());
        });
        using var images = NewImages(handler);

        var loads = Enumerable.Range(1, 7).Select(id => images.LoadAsync($"https://static-cdn.jtvnw.net/emoticons/v2/{id}/static/dark/2.0")).ToArray();
        await WaitUntil(() => handler.InFlight == 4);
        await Task.Delay(100);

        Assert.Equal(4, handler.InFlight);
        release.SetResult();
        Assert.All(await Task.WhenAll(loads), picture => Assert.NotNull(picture));
        Assert.Equal(4, handler.MaxInFlight);
        Assert.Equal(7, handler.Requests.Count);
        Assert.Equal(7, images.Count);
    }

    [Fact]
    public async Task Past_the_waiting_limit_a_new_emote_shows_its_words_and_is_asked_for_again_later()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHandler(async (_, _) =>
        {
            await release.Task;
            return Ok(Png());
        });
        using var images = NewImages(handler, maxPending: 6);

        var loads = Enumerable.Range(1, 6).Select(id => images.LoadAsync(Emote(id))).ToArray();
        await WaitUntil(() => handler.InFlight == 4);
        var seventh = images.LoadAsync(Emote(7));
        var eighth = images.LoadAsync(Emote(8));

        Assert.True(seventh.IsCompleted);
        Assert.Null(await seventh);
        Assert.True(eighth.IsCompleted);
        Assert.Null(await eighth);
        Assert.False(images.IsLoading(Emote(7)));
        Assert.False(images.TryGet(Emote(7), out _));
        Assert.Equal(6, images.Pending);
        Assert.Equal(0, images.Count);
        Assert.Equal(4, handler.Requests.Count);

        release.SetResult();
        Assert.All(await Task.WhenAll(loads), picture => Assert.NotNull(picture));
        Assert.Equal(0, images.Pending);

        Assert.NotNull(await images.LoadAsync(Emote(7)));
        Assert.Equal(7, handler.Requests.Count);
        Assert.Equal(7, images.Count);
    }

    [Fact]
    public async Task Waiting_for_a_turn_counts_toward_the_time_limit()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHandler(async (_, _) =>
        {
            // Takes no notice of the time limit, so all four turns stay taken.
            await release.Task;
            return Ok(Png());
        });
        using var images = NewImages(handler);
        var first = Enumerable.Range(1, 4).Select(id => images.LoadAsync(Emote(id))).ToArray();
        await WaitUntil(() => handler.InFlight == 4);

        var waiting = images.LoadAsync(Emote(5));
        Assert.True(images.IsLoading(Emote(5)));
        _time.Advance(EmoteImagePolicy.Timeout);

        Assert.Null(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(images.IsLoading(Emote(5)));
        Assert.True(images.TryGet(Emote(5), out var image));
        Assert.Null(image);
        Assert.Equal(4, handler.Requests.Count);

        release.SetResult();
        await Task.WhenAll(first);
        Assert.Equal(0, images.Pending);
    }

    [Fact]
    public async Task The_time_limit_counts_from_when_a_picture_is_asked_for()
    {
        var handler = new FakeHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("The wait should have been cancelled.");
        });
        using var images = NewImages(handler);
        var first = Enumerable.Range(1, 4).Select(id => images.LoadAsync(Emote(id))).ToArray();
        await WaitUntil(() => handler.InFlight == 4);

        _time.Advance(TimeSpan.FromSeconds(1));
        var fifth = images.LoadAsync(Emote(5));
        _time.Advance(EmoteImagePolicy.Timeout - TimeSpan.FromSeconds(1));

        // The first four ran out of time, so the fifth got its turn with one second of its five left.
        Assert.All(await Task.WhenAll(first), picture => Assert.Null(picture));
        await WaitUntil(() => handler.Requests.Count == 5 && handler.InFlight == 1);
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Null(await fifth.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(images.TryGet(Emote(5), out var image));
        Assert.Null(image);
        Assert.Equal(0, images.Pending);
    }

    [Fact]
    public async Task Only_the_most_recently_shown_pictures_are_kept()
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(Ok(Png())));
        using var images = NewImages(handler, capacity: 2);

        await images.LoadAsync(Kappa);
        await images.LoadAsync(Pog);
        Assert.True(images.TryGet(Kappa, out _));
        await images.LoadAsync(Lul);

        Assert.Equal(2, images.Count);
        Assert.True(images.TryGet(Kappa, out var kappa));
        Assert.NotNull(kappa);
        Assert.True(images.TryGet(Lul, out var lul));
        Assert.NotNull(lul);
        Assert.False(images.TryGet(Pog, out _));
    }

    [Fact]
    public async Task A_picture_that_cant_be_unpacked_shows_the_words()
    {
        using (var throws = new EmoteImages<Picture>(_ => throw new InvalidDataException("Not a picture."), NullLogger.Instance, new FakeHandler((_, _) => Task.FromResult(Ok(Png()))), _time))
        {
            Assert.Null(await throws.LoadAsync(Kappa));
            Assert.True(throws.TryGet(Kappa, out var image));
            Assert.Null(image);
        }

        using var empty = new EmoteImages<Picture>(_ => Task.FromResult<Picture?>(null), NullLogger.Instance, new FakeHandler((_, _) => Task.FromResult(Ok(Png()))), _time);
        Assert.Null(await empty.LoadAsync(Kappa));
        Assert.True(empty.TryGet(Kappa, out var nothing));
        Assert.Null(nothing);
    }

    [Fact]
    public async Task Closing_the_window_stops_loading_pictures()
    {
        var handler = new FakeHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("The wait should have been cancelled.");
        });
        var images = NewImages(handler);
        var loaded = 0;
        images.Loaded += (_, _) => Interlocked.Increment(ref loaded);

        var load = images.LoadAsync(Kappa);
        await WaitUntil(() => handler.InFlight == 1);
        images.Dispose();

        Assert.Null(await load);
        Assert.Equal(0, loaded);
        Assert.Equal(0, images.Count);
        Assert.Null(await images.LoadAsync(Pog));
        Assert.False(images.TryGet(Kappa, out _));
        Assert.Single(handler.Requests);
        images.Dispose();
    }

    [Fact]
    public void It_needs_a_way_to_unpack_pictures_and_sensible_limits()
    {
        Assert.Throws<ArgumentNullException>(() => new EmoteImages<Picture>(null!, NullLogger.Instance));
        Assert.Throws<ArgumentNullException>(() => new EmoteImages<Picture>(Decode, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EmoteImages<Picture>(Decode, NullLogger.Instance, capacity: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EmoteImages<Picture>(Decode, NullLogger.Instance, maxBytes: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EmoteImages<Picture>(Decode, NullLogger.Instance, maxPending: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EmoteImages<Picture>(Decode, NullLogger.Instance, timeout: TimeSpan.Zero));
    }

    [Fact]
    public void The_limits_suit_twitchs_small_emote_pictures()
    {
        Assert.Equal(512 * 1024, EmoteImagePolicy.MaxBytes);
        Assert.Equal(256, EmoteImagePolicy.MaxPixels);
        Assert.Equal(300, EmoteImagePolicy.Capacity);
        Assert.Equal(32, EmoteImagePolicy.MaxPending);
        Assert.Equal(TimeSpan.FromSeconds(5), EmoteImagePolicy.Timeout);
        Assert.Equal(TimeSpan.FromMinutes(5), EmoteImagePolicy.RetryAfter);
    }

    private EmoteImages<Picture> NewImages(
        HttpMessageHandler handler,
        int capacity = EmoteImagePolicy.Capacity,
        int maxBytes = EmoteImagePolicy.MaxBytes,
        int maxPending = EmoteImagePolicy.MaxPending) =>
        new(Decode, NullLogger.Instance, handler, _time, capacity, maxBytes, maxPending: maxPending);

    private static string Emote(int id) => $"https://static-cdn.jtvnw.net/emoticons/v2/{id}/static/dark/2.0";

    private Task<Picture?> Decode(byte[] bytes)
    {
        Interlocked.Increment(ref _decodes);
        return Task.FromResult<Picture?>(new Picture(bytes.Length));
    }

    /// <summary>The start of a PNG: its signature and the IHDR chunk with the picture's size, padded to <paramref name="length"/> bytes.</summary>
    private static byte[] Png(int width = 56, int height = 56, int length = 64)
    {
        var bytes = new byte[length];
        byte[] start = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'];
        start.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), (uint)height);
        return bytes;
    }

    private static byte[] Gif() => "GIF89a: the start of a moving picture, not a PNG"u8.ToArray();

    private static HttpResponseMessage Ok(byte[] body, string? mediaType = "image/png", bool sayLength = true)
    {
        var content = new ByteArrayContent(body);
        if (mediaType is not null) content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        if (!sayLength) content.Headers.ContentLength = null;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Gave up waiting.");
            await Task.Delay(5);
        }
    }

    private sealed record Picture(int Length);

    /// <summary>Answers instead of Twitch's server, and records what was asked.</summary>
    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        private int _inFlight;
        private int _maxInFlight;

        public ConcurrentQueue<(Uri? Uri, string Accept)> Requests { get; } = new();

        public int InFlight => Volatile.Read(ref _inFlight);

        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue((request.RequestUri, request.Headers.Accept.ToString()));
            var now = Interlocked.Increment(ref _inFlight);
            int seen;
            while (now > (seen = Volatile.Read(ref _maxInFlight)) && Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen)
            {
            }

            try
            {
                var response = await answer(request, cancellationToken).ConfigureAwait(false);
                response.RequestMessage ??= request;
                return response;
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }
    }
}
