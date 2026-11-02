using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Studio;
using StreamStudio.Engine.Contracts.Ipc;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// Chat stays off TikTok's picture, with the real built-in engine: the part of Stream Studio's overlay page that its
/// chat box sits on is left out of TikTok's picture (in a scene, and in a scene inside another scene), while the rest
/// of the page, and the normal picture, still show it. The overlay page is played by a plain red page on 127.0.0.1,
/// over a blue background, so what TikTok's picture shows can be checked pixel by pixel. Nothing is streamed.
/// </summary>
public sealed class TikTokChatMaskIntegrationTests
{
    /// <summary>Lets the test take pictures of TikTok's picture (the engine only listens for that when it's set).</summary>
    private const string HooksVariable = "STREAMSTUDIO_TEST_TIKTOK_HOOKS";

    private static readonly Rgb Red = new(255, 0, 0);
    private static readonly Rgb Blue = new(0, 0, 255);

    // TikTok's picture of a scene without its own TikTok layout shows the middle of the 1920x1080 picture: page x
    // 656.25-1263.75, at 540x960 a page pixel (x, y) lands on ((x - 656.25) * 0.8889, y * 0.8889).

    /// <summary>The chat box at 760,240 (400x600): left out at page x 752-1168, y 232-848 (with its margin).</summary>
    private static readonly LayoutBox Middle = new() { X = 760, Y = 240, Width = 400, Height = 600 };

    private static readonly Spot[] MiddleLeftOut =
    [
        new(270, 480, Blue, "where the chat box is"),
        new(40, 480, Red, "left of the chat box"),
        new(500, 480, Red, "right of the chat box"),
        new(270, 100, Red, "above the chat box"),
        new(270, 900, Red, "below the chat box"),
    ];

    [Fact(Timeout = 300000)]
    public async Task ChatBoxAreaStaysOffTikTokWhileTheRestOfTheOverlayShows()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the chat on TikTok end-to-end test.");
        var obsZip = GameCaptureE2ETests.RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        SkipIfLive();
        var ct = TestContext.Current.CancellationToken;
        var port = TestPorts.Next(new HashSet<int>());
        var oldHooks = Environment.GetEnvironmentVariable(HooksVariable);
        Environment.SetEnvironmentVariable(HooksVariable, "1");
        await using var page = RedPage.Start(port);
        try
        {
            await GameCaptureE2ETests.WithEngineAsync(obsZip, async run =>
            {
                var controller = run.Controller;
                var scene = run.Scene;
                await controller.RequestAsync("SetVideoSettings", new JsonObject { ["baseWidth"] = 1920, ["baseHeight"] = 1080, ["outputWidth"] = 1920, ["outputHeight"] = 1080, ["fpsNumerator"] = 30, ["fpsDenominator"] = 1 }, ct);
                await controller.RequestAsync("CreateInput", new JsonObject
                {
                    ["sceneName"] = scene,
                    ["inputName"] = "Blue background",
                    ["inputKind"] = "color_source_v3",
                    ["inputSettings"] = new JsonObject { ["color"] = 0xFFFF0000L, ["width"] = 1920, ["height"] = 1080 },
                    ["sceneItemEnabled"] = true,
                }, ct);
                await controller.RequestAsync("CreateInput", new JsonObject
                {
                    ["sceneName"] = scene,
                    ["inputName"] = "Overlay",
                    ["inputKind"] = "browser_source",
                    ["inputSettings"] = new JsonObject
                    {
                        ["url"] = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/overlay?token=chat-mask-test"),
                        ["is_local_file"] = false,
                        ["width"] = 1920,
                        ["height"] = 1080,
                        ["css"] = "",
                    },
                    ["sceneItemEnabled"] = true,
                }, ct);

                // The page has loaded once the normal picture is red.
                await UntilAsync(() => MainAsync(controller, scene, ct), [new(96, 54, Red, "the overlay page in the normal picture")], "The overlay page didn't load", TimeSpan.FromSeconds(60), ct);

                // Until the engine is told where the chat box is, TikTok's picture shows all of the overlay page.
                await UntilAsync(() => TikTokAsync(controller, scene, ct), [new(270, 480, Red, "the overlay page")], "TikTok's picture before the chat box was known", ct);

                // Keeps the scene's TikTok picture between pictures, as while live or arranging, so changes update it in place.
                await controller.RequestAsync(EngineProtocol.SetTikTokPreview, new JsonObject { ["enabled"] = true, ["sceneName"] = scene }, ct);

                var chat = new ChatOverlaySettings { Enabled = true, Box = Middle.Clone() };
                await SetChatAsync(controller, port, chat, ct);
                await UntilAsync(() => TikTokAsync(controller, scene, ct), MiddleLeftOut, "The chat box wasn't left out of TikTok's picture", ct);
                await UntilAsync(() => MainAsync(controller, scene, ct), [new(96, 54, Red, "the chat box's place in the normal picture")], "The normal picture lost the chat box", ct);

                // Moved: left out where it is now, and shown again where it was.
                chat.Box = new LayoutBox { X = 680, Y = 100, Width = 200, Height = 300 };
                await SetChatAsync(controller, port, chat, ct);
                await UntilAsync(() => TikTokAsync(controller, scene, ct),
                [
                    new(110, 220, Blue, "where the moved chat box is"),
                    new(270, 480, Red, "where the chat box was"),
                    new(400, 220, Red, "right of the moved chat box"),
                    new(110, 600, Red, "below the moved chat box"),
                ], "The moved chat box wasn't left out where it is now", ct);

                // Turned a quarter: the upright rectangle around it is left out (page x 652-1268, y 332-748).
                chat.Box = Middle.Clone();
                chat.Box.Rotation = 90;
                await SetChatAsync(controller, port, chat, ct);
                await UntilAsync(() => TikTokAsync(controller, scene, ct),
                [
                    new(40, 480, Blue, "the left of the turned chat box"),
                    new(270, 480, Blue, "the middle of the turned chat box"),
                    new(500, 480, Blue, "the right of the turned chat box"),
                    new(270, 200, Red, "above the turned chat box"),
                    new(270, 800, Red, "below the turned chat box"),
                ], "The turned chat box wasn't left out", ct);

                // She chose to show it on TikTok too.
                chat.Box = Middle.Clone();
                chat.ShowOnTikTok = true;
                await SetChatAsync(controller, port, chat, ct);
                await UntilAsync(() => TikTokAsync(controller, scene, ct), [new(270, 480, Red, "the chat box she chose to show on TikTok")], "The chat box she chose to show stayed off TikTok", ct);

                // Only Stream Studio's own overlay page is cut: a page on another port is left alone.
                chat.ShowOnTikTok = false;
                await SetChatAsync(controller, port + 1, chat, ct);
                await UntilAsync(() => TikTokAsync(controller, scene, ct), [new(270, 480, Red, "another web page")], "A web page that isn't the overlay page was cut", ct);

                // Where a box with unreadable numbers shows can't be known, so all of the overlay page stays off TikTok.
                chat.Box = new LayoutBox { X = double.NaN, Y = 240, Width = 400, Height = 600 };
                await SetChatAsync(controller, port, chat, ct);
                await UntilAsync(() => TikTokAsync(controller, scene, ct),
                [
                    new(40, 480, Blue, "the left of the page"),
                    new(270, 480, Blue, "the middle of the page"),
                    new(500, 480, Blue, "the right of the page"),
                    new(270, 100, Blue, "the top of the page"),
                    new(270, 900, Blue, "the bottom of the page"),
                ], "The overlay page with an unreadable chat box wasn't kept off TikTok", ct);

                chat.Box = Middle.Clone();
                await SetChatAsync(controller, port, chat, ct);
                await UntilAsync(() => TikTokAsync(controller, scene, ct), MiddleLeftOut, "The chat box wasn't left out again", ct);

                // A scene inside another scene: the outer scene's TikTok picture leaves the chat box out too.
                await controller.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = "Outer" }, ct);
                await controller.RequestAsync("CreateSceneItem", new JsonObject { ["sceneName"] = "Outer", ["sourceName"] = scene, ["sceneItemEnabled"] = true }, ct);
                await UntilAsync(() => TikTokAsync(controller, "Outer", ct), MiddleLeftOut, "The chat box wasn't left out of a scene inside another scene", ct);

                await controller.RequestAsync(EngineProtocol.SetTikTokPreview, new JsonObject { ["enabled"] = false }, ct);
                await UntilAsync(() => MainAsync(controller, scene, ct), [new(96, 54, Red, "the chat box's place in the normal picture")], "The normal picture lost the chat box", ct);
                Assert.True(page.Requests > 0, "The overlay page was never asked for.");
            }, ct, rootPrefix: "ss060-tiktok-chat-e2e-");
        }
        finally
        {
            Environment.SetEnvironmentVariable(HooksVariable, oldHooks);
        }
    }

    /// <summary>Never use the graphics card while someone on this PC is live: an NVENC session or a connection on port 1935 means wait.</summary>
    private static void SkipIfLive()
    {
        var streaming = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(c => c.State == TcpState.Established && (c.RemoteEndPoint.Port == 1935 || c.LocalEndPoint.Port == 1935));
        Assert.SkipWhen(streaming, "Something on this PC is streaming (port 1935), so the chat on TikTok test waits.");
        Assert.SkipWhen(GameCaptureE2ETests.NvencSessions() > 0, "The graphics card is encoding a stream, so the chat on TikTok test waits.");
    }

    private static Task SetChatAsync(ObsController controller, int overlayPort, ChatOverlaySettings chat, CancellationToken ct) =>
        controller.RequestAsync(EngineProtocol.SetTikTokChat, TikTokChatGuard.Request(overlayPort, chat), ct);

    /// <summary>The scene's TikTok picture at 540x960.</summary>
    private static async Task<Picture> TikTokAsync(ObsController controller, string scene, CancellationToken ct)
    {
        var response = await controller.RequestAsync(EngineProtocol.TestTikTokScreenshot, new JsonObject { ["sceneName"] = scene, ["imageWidth"] = 540 }, ct);
        var picture = Picture.FromDataUrl(response.GetProperty("imageData").GetString()!);
        Assert.Equal((540, 960), (picture.Width, picture.Height));
        return picture;
    }

    /// <summary>The scene's normal picture at 192x108.</summary>
    private static async Task<Picture> MainAsync(ObsController controller, string scene, CancellationToken ct)
    {
        var response = await controller.RequestAsync("GetSourceScreenshot", new JsonObject { ["sourceName"] = scene, ["imageFormat"] = "png", ["imageWidth"] = 192, ["imageHeight"] = 108 }, ct);
        return Picture.FromDataUrl(response.GetProperty("imageData").GetString()!);
    }

    private static Task<Picture> UntilAsync(Func<Task<Picture>> take, Spot[] expected, string what, CancellationToken ct) =>
        UntilAsync(take, expected, what, TimeSpan.FromSeconds(20), ct);

    /// <summary>Takes pictures until every spot shows its colour, and fails with what the last one showed.</summary>
    private static async Task<Picture> UntilAsync(Func<Task<Picture>> take, Spot[] expected, string what, TimeSpan timeout, CancellationToken ct)
    {
        Picture? last = null;
        string? lastAnswer = null;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            try
            {
                var picture = await take();
                last = picture;
                if (expected.All(picture.Shows))
                {
                    return picture;
                }
            }
            catch (ObsRequestException ex)
            {
                lastAnswer = ex.Message;
            }

            await Task.Delay(250, ct);
        }

        var seen = last is not { } final
            ? "no picture"
            : string.Join("; ", expected.Select(spot => string.Create(CultureInfo.InvariantCulture, $"{spot.Where} ({spot.X},{spot.Y}) was {final.At(spot.X, spot.Y)}, wanted {spot.Colour}")));
        Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"{what} within {timeout.TotalSeconds:0} s: {seen}. Last answer: {lastAnswer ?? "none"}."));
        return last!;
    }

    private readonly record struct Rgb(byte R, byte G, byte B)
    {
        public bool Near(Rgb other) => Math.Abs(R - other.R) <= 60 && Math.Abs(G - other.G) <= 60 && Math.Abs(B - other.B) <= 60;

        public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
    }

    private readonly record struct Spot(int X, int Y, Rgb Colour, string Where);

    /// <summary>A decoded 8-bit RGBA PNG (what the engine's pictures are).</summary>
    private sealed class Picture(int width, int height, byte[][] rows)
    {
        public int Width { get; } = width;

        public int Height { get; } = height;

        public Rgb At(int x, int y)
        {
            var row = rows[y];
            return new Rgb(row[x * 4], row[(x * 4) + 1], row[(x * 4) + 2]);
        }

        public bool Shows(Spot spot) => At(spot.X, spot.Y).Near(spot.Colour);

        public static Picture FromDataUrl(string dataUrl)
        {
            using var input = new MemoryStream(Convert.FromBase64String(dataUrl[(dataUrl.IndexOf(',') + 1)..]));
            var signature = new byte[8];
            input.ReadExactly(signature);
            int width = 0, height = 0;
            using var compressed = new MemoryStream();
            while (input.Position < input.Length)
            {
                var length = ReadInt(input);
                var type = new byte[4];
                input.ReadExactly(type);
                var data = new byte[length];
                input.ReadExactly(data);
                input.Position += 4;
                var name = Encoding.ASCII.GetString(type);
                if (name == "IHDR")
                {
                    width = ReadInt(data, 0);
                    height = ReadInt(data, 4);
                    Assert.Equal(8, data[8]);
                    Assert.Equal(6, data[9]);
                    Assert.Equal(0, data[12]);
                }
                else if (name == "IDAT")
                {
                    compressed.Write(data);
                }
                else if (name == "IEND")
                {
                    break;
                }
            }

            compressed.Position = 0;
            using var z = new ZLibStream(compressed, CompressionMode.Decompress);
            using var raw = new MemoryStream();
            z.CopyTo(raw);
            var bytes = raw.ToArray();
            var stride = width * 4;
            var rows = new byte[height][];
            var position = 0;
            for (var y = 0; y < height; y++)
            {
                var filter = bytes[position++];
                var row = bytes.AsSpan(position, stride).ToArray();
                position += stride;
                Unfilter(row, y == 0 ? null : rows[y - 1], filter);
                rows[y] = row;
            }

            return new Picture(width, height, rows);
        }

        private static int ReadInt(Stream stream)
        {
            var bytes = new byte[4];
            stream.ReadExactly(bytes);
            return ReadInt(bytes, 0);
        }

        private static int ReadInt(byte[] bytes, int offset) => (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];

        private static void Unfilter(byte[] row, byte[]? previous, int filter)
        {
            const int bytesPerPixel = 4;
            for (var i = 0; i < row.Length; i++)
            {
                var left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
                var up = previous?[i] ?? 0;
                var upLeft = i >= bytesPerPixel ? previous?[i - bytesPerPixel] ?? 0 : 0;
                row[i] = (byte)(row[i] + (filter switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    4 => Paeth(left, up, upLeft),
                    _ => 0,
                }));
            }
        }

        private static int Paeth(int a, int b, int c)
        {
            var p = a + b - c;
            var pa = Math.Abs(p - a);
            var pb = Math.Abs(p - b);
            var pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }

    /// <summary>A plain red web page on 127.0.0.1 that plays Stream Studio's overlay page.</summary>
    private sealed class RedPage : IAsyncDisposable
    {
        private const string Html = "<!doctype html><html><head><meta charset=\"utf-8\"></head><body style=\"margin:0;background:#ff0000\"></body></html>";
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private int _requests;

        private RedPage(TcpListener listener)
        {
            _listener = listener;
            _loop = Task.Run(LoopAsync);
        }

        public int Requests => Volatile.Read(ref _requests);

        public static RedPage Start(int port)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            return new RedPage(listener);
        }

        private async Task LoopAsync()
        {
            var body = Encoding.UTF8.GetBytes(Html);
            var head = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"));
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }

                _ = AnswerAsync(client, head, body);
            }
        }

        private async Task AnswerAsync(TcpClient client, byte[] head, byte[] body)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[8192];
                    var read = 0;
                    while (read < buffer.Length)
                    {
                        var count = await stream.ReadAsync(buffer.AsMemory(read), _stop.Token);
                        if (count == 0)
                        {
                            return;
                        }

                        read += count;
                        if (buffer.AsSpan(0, read).IndexOf("\r\n\r\n"u8) >= 0)
                        {
                            break;
                        }
                    }

                    Interlocked.Increment(ref _requests);
                    await stream.WriteAsync(head, _stop.Token);
                    await stream.WriteAsync(body, _stop.Token);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                    // The page was closed, or the test is over.
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _loop;
            _stop.Dispose();
        }
    }
}
