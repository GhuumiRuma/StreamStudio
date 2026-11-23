using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Logging;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;
using StreamStudio.Engine.Contracts.FaceLooks;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>
/// The "Makeup and touch-up" video effect inside the real built-in engine: its shader compiles under libobs, the face
/// models load, a real face is made up live and the look comes off again. Opt-in like the other engine tests
/// (STREAMSTUDIO_INTEGRATION=1 and STREAMSTUDIO_TEST_OBS_ZIP). The face test also needs STREAMSTUDIO_TEST_FACE_IMAGE, a
/// photo of one face, and keeps the pictures it sees in STREAMSTUDIO_TEST_FACES_OUT\live when that names a folder. The
/// recording test also needs STREAMSTUDIO_TEST_FFMPEG_ZIP, to look inside the file it makes.
/// </summary>
public sealed class MakeupFilterIntegrationTests(ITestOutputHelper output)
{
    private const string FilterKind = "streamstudio_makeup";
    private const string FilterName = "Makeup and touch-up";
    private const string FaceInput = "face";

    // A pixel counts as changed when one of its colours moves by more than this; rounding alone moves one by a level or two.
    private const int Visible = 2;

    // A pixel the look moves by this much or more is "strong": lips, eyes, cheeks.
    private const int StrongMove = 16;

    // Any shipped look moves thousands of pixels on a face, so this is far above noise and far below a real change.
    private const int Enough = 200;

    private static readonly string[] EngineProcessNames = ["StreamStudio.Engine", "obs-browser-page", "obs-ffmpeg-mux", "obs-nvenc-test"];

    [Fact(Timeout = 300000)]
    public async Task TheEffectCompilesAndLeavesAPictureWithoutAFaceAlone()
    {
        var obsZip = RequiredSetup();
        var ct = TestContext.Current.CancellationToken;
        await using var engine = await RunningEngine.StartAsync(obsZip, ct);
        var scene = await engine.StartSceneAsync(320, 180, ct);
        await engine.RequestAsync("CreateInput", new JsonObject
        {
            ["sceneName"] = scene,
            ["inputName"] = "skin tone",
            ["inputKind"] = "color_source_v3",
            ["inputSettings"] = new JsonObject { ["color"] = 0xFF6686C6L, ["width"] = 320, ["height"] = 180 },
            ["sceneItemEnabled"] = true,
        }, ct);

        var kinds = await engine.RequestAsync("GetSourceFilterKindList", null, ct);
        Assert.Contains(kinds.GetProperty("sourceFilterKinds").EnumerateArray(), kind => kind.GetString() == FilterKind);

        var plain = Decode(await engine.ScreenshotAsync(scene, 320, 180, ct));
        await engine.RequestAsync("CreateSourceFilter", NewFilter("skin tone", FaceLookPresets.Create("Glam")!), ct);
        await engine.WaitForLogAsync("The video effect compiled in", ct);
        await engine.WaitForLogAsync("The face models loaded in", ct);
        // With no face in view it looks about four times a second, so a few rounds go by with nothing to find.
        await Task.Delay(TimeSpan.FromSeconds(2), ct);

        var filtered = Decode(await engine.ScreenshotAsync(scene, 320, 180, ct));
        var log = engine.ReadLog();
        output.WriteLine(string.Join('\n', MakeupLines(log)));
        Assert.Equal(string.Empty, Problems(log));
        Assert.Equal(0, CountChanged(plain, filtered));
        Assert.False(engine.HasExited);
    }

    [Fact(Timeout = 600000)]
    public async Task EveryLookMakesUpARealFaceLiveAndComesOffAgain()
    {
        var obsZip = RequiredSetup();
        var photo = RequiredFile("STREAMSTUDIO_TEST_FACE_IMAGE", "a photo of one face (a .jpg or .png)");
        var ct = TestContext.Current.CancellationToken;
        const int width = 720;
        const int height = 900;
        await using var engine = await RunningEngine.StartAsync(obsZip, ct);
        var scene = await engine.StartSceneAsync(width, height, ct);
        var input = await engine.RequestAsync("CreateInput", new JsonObject
        {
            ["sceneName"] = scene,
            ["inputName"] = FaceInput,
            ["inputKind"] = "image_source",
            ["inputSettings"] = new JsonObject { ["file"] = photo },
            ["sceneItemEnabled"] = true,
        }, ct);
        await engine.FitAsync(scene, input.GetProperty("sceneItemId").GetInt32(), width, height, ct);
        await Task.Delay(500, ct);

        var plainPng = await engine.ScreenshotAsync(scene, width, height, ct);
        var plain = Decode(plainPng);
        Keep(photo, "plain", plainPng);
        Assert.Equal(0, CountChanged(plain, Decode(await engine.ScreenshotAsync(scene, width, height, ct))));

        var nothing = new FaceLook();
        var presets = FaceLookPresets.All;
        for (var i = 0; i < presets.Count; i++)
        {
            // Each look starts from a bare face, which also shows the last one came off cleanly.
            if (i == 0)
            {
                await engine.RequestAsync("CreateSourceFilter", NewFilter(FaceInput, nothing), ct);
            }
            else
            {
                await engine.RequestAsync("SetSourceFilterSettings", ChangeFilter(FaceInput, nothing), ct);
            }

            Assert.Equal(0, CountChanged(plain, Decode(await engine.ScreenshotAsync(scene, width, height, ct))));

            var preset = presets[i];
            await engine.RequestAsync("SetSourceFilterSettings", ChangeFilter(FaceInput, preset.Look), ct);
            var took = await WaitForChangeAsync(engine, scene, plain, ct);
            await Task.Delay(700, ct);
            var png = await engine.ScreenshotAsync(scene, width, height, ct);
            var changed = CountChanged(plain, Decode(png));
            Keep(photo, preset.Name, png);
            output.WriteLine($"{preset.Name}: {changed} pixels changed, first seen after {took.TotalMilliseconds:0} ms.");
            Assert.True(changed >= Enough, $"{preset.Name} only moved {changed} pixels.");
        }

        var glam = FaceLookPresets.Create("Glam")!;
        await engine.RequestAsync("SetSourceFilterSettings", ChangeFilter(FaceInput, glam), ct);
        await WaitForChangeAsync(engine, scene, plain, ct);
        var cpuWithLook = await CpuShareAsync(engine, TimeSpan.FromSeconds(5), ct);

        await engine.RequestAsync("SetSourceFilterEnabled", EnableFilter(FaceInput, false), ct);
        Assert.Equal(0, CountChanged(plain, Decode(await engine.ScreenshotAsync(scene, width, height, ct))));
        var cpuWithout = await CpuShareAsync(engine, TimeSpan.FromSeconds(5), ct);
        output.WriteLine($"The engine used {cpuWithLook:0}% of one core with the look on and {cpuWithout:0}% with the filter off.");

        await engine.RequestAsync("SetSourceFilterEnabled", EnableFilter(FaceInput, true), ct);
        await WaitForChangeAsync(engine, scene, plain, ct);
        Assert.False(engine.HasExited);

        // The look is kept with the scene, and the face is made up again when the engine comes back.
        await engine.RestartAsync(ct);
        var list = await engine.RequestAsync("GetSourceFilterList", new JsonObject { ["sourceName"] = FaceInput }, ct);
        var saved = Assert.Single(list.GetProperty("filters").EnumerateArray());
        Assert.Equal(FilterName, saved.GetProperty("filterName").GetString());
        Assert.Equal(FilterKind, saved.GetProperty("filterKind").GetString());
        Assert.True(FaceLook.TryParse(saved.GetProperty("filterSettings").GetProperty("look").GetString(), out var kept));
        Assert.True(kept.SameSettingsAs(glam));

        await engine.RequestAsync("SetSourceFilterEnabled", EnableFilter(FaceInput, false), ct);
        var bare = Decode(await engine.ScreenshotAsync(scene, width, height, ct));
        await engine.RequestAsync("SetSourceFilterEnabled", EnableFilter(FaceInput, true), ct);
        await WaitForChangeAsync(engine, scene, bare, ct);

        var log = engine.ReadLog();
        output.WriteLine(string.Join('\n', MakeupLines(log)));
        Assert.Equal(string.Empty, Problems(log));
        Assert.False(engine.HasExited);
    }

    [Fact(Timeout = 600000)]
    public async Task ARecordingOfAFaceHasTheMakeupInIt()
    {
        var obsZip = RequiredSetup();
        var photo = RequiredFile("STREAMSTUDIO_TEST_FACE_IMAGE", "a photo of one face (a .jpg or .png)");
        var ffmpegZip = RequiredFile("STREAMSTUDIO_TEST_FFMPEG_ZIP", "the pinned FFmpeg zip");
        var ct = TestContext.Current.CancellationToken;
        const int width = 720;
        const int height = 900;
        await using var engine = await RunningEngine.StartAsync(obsZip, ct, ffmpegZip);
        var scene = await engine.StartSceneAsync(width, height, ct);
        await engine.RequestAsync("SetProfileParameter", new JsonObject { ["parameterCategory"] = "SimpleOutput", ["parameterName"] = "StreamEncoder", ["parameterValue"] = "x264" }, ct);
        var input = await engine.RequestAsync("CreateInput", new JsonObject
        {
            ["sceneName"] = scene,
            ["inputName"] = FaceInput,
            ["inputKind"] = "image_source",
            ["inputSettings"] = new JsonObject { ["file"] = photo },
            ["sceneItemEnabled"] = true,
        }, ct);
        await engine.FitAsync(scene, input.GetProperty("sceneItemId").GetInt32(), width, height, ct);
        await Task.Delay(500, ct);
        var plain = Decode(await engine.ScreenshotAsync(scene, width, height, ct));

        var bareFile = await engine.RecordAsync("bare", TimeSpan.FromSeconds(3), ct);
        var bare = await engine.FrameAsync(bareFile, 0.5, width, height, ct);
        var bareLater = await engine.FrameAsync(bareFile, 2, width, height, ct);

        await engine.RequestAsync("CreateSourceFilter", NewFilter(FaceInput, FaceLookPresets.Create("Glam")!), ct);
        await WaitForChangeAsync(engine, scene, plain, ct);
        await Task.Delay(700, ct);
        var madeUp = Decode(await engine.ScreenshotAsync(scene, width, height, ct));
        var strong = PixelsMovedBy(plain, madeUp, StrongMove);
        Assert.True(strong.Length >= Enough * 5, $"Glam only moved {strong.Length} pixels strongly on the live picture.");

        var madeUpFile = await engine.RecordAsync("glam", TimeSpan.FromSeconds(3), ct);
        var first = await engine.FrameAsync(madeUpFile, 0.5, width, height, ct);
        var last = await engine.FrameAsync(madeUpFile, 2, width, height, ct);

        // Six frames in a row, a thirtieth of a second apart and inside the first two seconds, so a plain recording would show the same picture in all of them. A hair past each frame's time keeps the seek off its neighbour.
        var neighbours = new List<Picture>();
        for (var k = 0; k < 6; k++)
        {
            neighbours.Add(await engine.FrameAsync(madeUpFile, 1 + (k / 30.0) + 0.004, width, height, ct));
        }

        // Compression blurs a recording a little, so it needn't match the live picture. It must still show most of the change where the look is strong, and a plain recording must show almost none.
        var live = MeanChange(plain, madeUp, strong);
        var drift = MeanChange(bare, bareLater, strong);
        var firstChange = MeanChange(bare, first, strong);
        var lastChange = MeanChange(bareLater, last, strong);
        var strengths = neighbours.Select(frame => MeanChange(bare, frame, strong)).ToArray();
        var flicker = strengths.Max() - strengths.Min();
        output.WriteLine($"Where Glam is strong ({strong.Length} pixels) it moves the live picture by {live:0.0} levels on average. A plain recording drifts by {drift:0.0} there; the made-up one differs from the plain one by {firstChange:0.0} half a second in and {lastChange:0.0} two seconds in. Its strength varies by {flicker:0.0} across six neighbouring frames ({string.Join(' ', strengths.Select(s => s.ToString("0.0")))}).");
        Assert.True(drift < live / 3, $"A plain recording drifted by {drift:0.0} levels where Glam moves the picture by {live:0.0}, so a recording can't be judged.");
        Assert.True(firstChange >= live / 2, $"The recording has little makeup half a second in ({firstChange:0.0} levels against {live:0.0} on the live picture).");
        Assert.True(lastChange >= live / 2, $"The recording has little makeup two seconds in ({lastChange:0.0} levels against {live:0.0} on the live picture).");
        Assert.True(flicker < live / 8, $"The makeup flickers in the recording: from one frame to the next it ran from {strengths.Min():0.0} to {strengths.Max():0.0} levels, where the live picture shows {live:0.0}.");

        var log = engine.ReadLog();
        output.WriteLine(string.Join('\n', MakeupLines(log)));
        Assert.Equal(string.Empty, Problems(log));
        Assert.False(engine.HasExited);
    }

    private static string RequiredSetup()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the makeup filter integration tests.");
        return RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
    }

    private static string RequiredFile(string variable, string what)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(value) && File.Exists(value), $"Set {variable} to {what}.");
        return value!;
    }

    private static JsonObject Settings(FaceLook look) => new() { ["look"] = look.ToJson() };

    private static JsonObject NewFilter(string source, FaceLook look) => new()
    {
        ["sourceName"] = source,
        ["filterName"] = FilterName,
        ["filterKind"] = FilterKind,
        ["filterSettings"] = Settings(look),
    };

    private static JsonObject ChangeFilter(string source, FaceLook look) => new()
    {
        ["sourceName"] = source,
        ["filterName"] = FilterName,
        ["filterSettings"] = Settings(look),
    };

    private static JsonObject EnableFilter(string source, bool enabled) => new()
    {
        ["sourceName"] = source,
        ["filterName"] = FilterName,
        ["filterEnabled"] = enabled,
    };

    /// <summary>How long it took for the picture to differ from <paramref name="plain"/>; fails if it never does.</summary>
    private static async Task<TimeSpan> WaitForChangeAsync(RunningEngine engine, string scene, Picture plain, CancellationToken ct)
    {
        var started = Stopwatch.StartNew();
        var changed = 0;
        while (started.Elapsed < TimeSpan.FromSeconds(20))
        {
            changed = CountChanged(plain, Decode(await engine.ScreenshotAsync(scene, plain.Width, plain.Height, ct)));
            if (changed >= Enough)
            {
                return started.Elapsed;
            }

            await Task.Delay(200, ct);
        }

        Assert.Fail($"The picture never changed: {changed} pixels moved in 20 seconds. The engine log said:\n{string.Join('\n', MakeupLines(engine.ReadLog()))}");
        return started.Elapsed;
    }

    private static async Task<double> CpuShareAsync(RunningEngine engine, TimeSpan window, CancellationToken ct)
    {
        var before = engine.CpuTime;
        var started = Stopwatch.StartNew();
        await Task.Delay(window, ct);
        return (engine.CpuTime - before).TotalSeconds / started.Elapsed.TotalSeconds * 100;
    }

    private static string[] MakeupLines(string log) =>
        [.. log.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Contains(" makeup: ", StringComparison.Ordinal))];

    private static string Problems(string log) => string.Join('\n', MakeupLines(log).Where(line =>
        line.Contains(" ERR ", StringComparison.Ordinal) || line.Contains(" WRN ", StringComparison.Ordinal) || line.Contains(" CRT ", StringComparison.Ordinal)));

    private static void Keep(string photo, string name, byte[] png)
    {
        var folder = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_FACES_OUT");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        var directory = Path.Combine(folder, "live", Path.GetFileNameWithoutExtension(photo));
        Directory.CreateDirectory(directory);
        var file = string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-'));
        File.WriteAllBytes(Path.Combine(directory, file + ".png"), png);
    }

    private sealed record Picture(int Width, int Height, byte[] Pixels);

    private static int Biggest(Picture before, Picture after, int i) => Math.Max(
        Math.Abs(before.Pixels[i] - after.Pixels[i]),
        Math.Max(Math.Abs(before.Pixels[i + 1] - after.Pixels[i + 1]), Math.Abs(before.Pixels[i + 2] - after.Pixels[i + 2])));

    private static int CountChanged(Picture before, Picture after)
    {
        Assert.Equal((before.Width, before.Height), (after.Width, after.Height));
        var changed = 0;
        for (var i = 0; i < before.Pixels.Length; i += 4)
        {
            if (Biggest(before, after, i) > Visible)
            {
                changed++;
            }
        }

        return changed;
    }

    /// <summary>Where, as offsets into the pixels, one of the colours moved by <paramref name="atLeast"/> levels or more.</summary>
    private static int[] PixelsMovedBy(Picture before, Picture after, int atLeast)
    {
        Assert.Equal((before.Width, before.Height), (after.Width, after.Height));
        return [.. Enumerable.Range(0, before.Pixels.Length / 4).Select(pixel => pixel * 4).Where(i => Biggest(before, after, i) >= atLeast)];
    }

    private static double MeanChange(Picture before, Picture after, int[] pixels)
    {
        Assert.Equal((before.Width, before.Height), (after.Width, after.Height));
        return pixels.Average(i => (double)Biggest(before, after, i));
    }

    // The engine's screenshots are 8-bit RGBA PNGs.
    private static Picture Decode(byte[] png)
    {
        using var input = new MemoryStream(png);
        Span<byte> signature = stackalloc byte[8];
        Assert.Equal(8, input.Read(signature));
        int width = 0, height = 0;
        using var compressed = new MemoryStream();
        while (input.Position < input.Length)
        {
            var length = ReadInt(input);
            var type = new byte[4];
            Assert.Equal(4, input.Read(type));
            var data = new byte[length];
            Assert.Equal(length, input.Read(data));
            input.Position += 4;
            switch (Encoding.ASCII.GetString(type))
            {
                case "IHDR":
                    width = ReadInt(data, 0);
                    height = ReadInt(data, 4);
                    Assert.Equal(8, data[8]);
                    Assert.Equal(6, data[9]);
                    break;
                case "IDAT":
                    compressed.Write(data);
                    break;
            }
        }

        compressed.Position = 0;
        using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        inflater.CopyTo(raw);
        var bytes = raw.ToArray();
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            var row = pixels.AsSpan(y * stride, stride);
            bytes.AsSpan((y * (stride + 1)) + 1, stride).CopyTo(row);
            Unfilter(row, y == 0 ? default : pixels.AsSpan((y - 1) * stride, stride), bytes[y * (stride + 1)], 4);
        }

        return new Picture(width, height, pixels);
    }

    private static int ReadInt(Stream stream)
    {
        Span<byte> bytes = stackalloc byte[4];
        Assert.Equal(4, stream.Read(bytes));
        return ReadInt(bytes, 0);
    }

    private static int ReadInt(ReadOnlySpan<byte> bytes, int offset) => (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];

    private static void Unfilter(Span<byte> row, ReadOnlySpan<byte> previous, int filter, int bytesPerPixel)
    {
        for (var i = 0; i < row.Length; i++)
        {
            var left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
            var up = previous.IsEmpty ? 0 : previous[i];
            var upLeft = previous.IsEmpty || i < bytesPerPixel ? 0 : previous[i - bytesPerPixel];
            row[i] = (byte)(row[i] + filter switch
            {
                1 => left,
                2 => up,
                3 => (left + up) / 2,
                4 => Paeth(left, up, upLeft),
                _ => 0,
            });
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

    /// <summary>A real built-in engine in a throwaway folder, which can be stopped and started again over the same saved scenes.</summary>
    private sealed class RunningEngine : IAsyncDisposable
    {
        private readonly string _root;
        private readonly AppPaths _paths;
        private readonly ServiceProvider _provider;
        private readonly HttpClient _http = new();
        private readonly SettingsService _settings;
        private readonly ToolsManager _tools;
        private EngineSupervisor? _supervisor;
        private ObsController? _controller;
        private Process? _process;

        private RunningEngine(string root)
        {
            _root = root;
            _paths = AppPaths.ForRoot(root);
            _paths.EnsureCreated();
            var services = new ServiceCollection();
            services.AddStreamStudioMasking();
            services.AddLogging(builder => builder.AddStreamStudioLogging(_paths));
            _provider = services.BuildServiceProvider();
            _settings = new SettingsService(_paths, _provider.GetRequiredService<ILogger<SettingsService>>());
            _settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
            _tools = new ToolsManager(_paths, _settings, _http, TimeProvider.System, _provider.GetRequiredService<ILogger<ToolsManager>>());
        }

        public bool HasExited => _process!.HasExited;

        public TimeSpan CpuTime => _process!.TotalProcessorTime;

        public static async Task<RunningEngine> StartAsync(string obsZip, CancellationToken ct, string? ffmpegZip = null)
        {
            var engine = new RunningEngine(Path.Combine(Path.GetTempPath(), "ss-makeup-e2e-" + Guid.NewGuid().ToString("N")));
            try
            {
                if (ffmpegZip is not null)
                {
                    await engine._tools.ImportZipAsync(ffmpegZip, null, ct);
                }

                await engine._tools.ImportZipAsync(obsZip, null, ct);
                await engine.ConnectAsync(ct);
                return engine;
            }
            catch
            {
                await engine.DisposeAsync();
                throw;
            }
        }

        /// <summary>Stops the engine, which saves the scenes, and starts a new one that loads them.</summary>
        public async Task RestartAsync(CancellationToken ct)
        {
            await StopAsync();
            await ConnectAsync(ct);
        }

        public async Task<JsonElement> RequestAsync(string type, JsonObject? data, CancellationToken ct) => await _controller!.RequestAsync(type, data, ct);

        /// <summary>Sets the picture size and returns the name of the scene that goes out.</summary>
        public async Task<string> StartSceneAsync(int width, int height, CancellationToken ct)
        {
            var scene = (await RequestAsync("GetCurrentProgramScene", null, ct)).GetProperty("currentProgramSceneName").GetString()!;
            await RequestAsync("SetVideoSettings", new JsonObject { ["baseWidth"] = width, ["baseHeight"] = height, ["outputWidth"] = width, ["outputHeight"] = height, ["fpsNumerator"] = 30, ["fpsDenominator"] = 1 }, ct);
            return scene;
        }

        /// <summary>Scales a picture to fill as much of the scene as it can without being cut off, at the top left.</summary>
        public async Task FitAsync(string scene, int item, int width, int height, CancellationToken ct)
        {
            var started = Stopwatch.StartNew();
            double sourceWidth;
            double sourceHeight;
            while (true)
            {
                var response = await RequestAsync("GetSceneItemTransform", new JsonObject { ["sceneName"] = scene, ["sceneItemId"] = item }, ct);
                var transform = response.GetProperty("sceneItemTransform");
                sourceWidth = transform.GetProperty("sourceWidth").GetDouble();
                sourceHeight = transform.GetProperty("sourceHeight").GetDouble();
                if (sourceWidth > 0 && sourceHeight > 0)
                {
                    break;
                }

                Assert.True(started.Elapsed < TimeSpan.FromSeconds(10), "The picture never loaded.");
                await Task.Delay(100, ct);
            }

            var scale = Math.Min(width / sourceWidth, height / sourceHeight);
            await RequestAsync("SetSceneItemTransform", new JsonObject
            {
                ["sceneName"] = scene,
                ["sceneItemId"] = item,
                ["sceneItemTransform"] = new JsonObject { ["positionX"] = 0, ["positionY"] = 0, ["scaleX"] = scale, ["scaleY"] = scale },
            }, ct);
        }

        public async Task<byte[]> ScreenshotAsync(string source, int width, int height, CancellationToken ct)
        {
            var response = await RequestAsync("GetSourceScreenshot", new JsonObject { ["sourceName"] = source, ["imageFormat"] = "png", ["imageWidth"] = width, ["imageHeight"] = height }, ct);
            var data = response.GetProperty("imageData").GetString()!;
            return Convert.FromBase64String(data[(data.IndexOf(',', StringComparison.Ordinal) + 1)..]);
        }

        /// <summary>Records the picture for a while, as Record does, and returns the finished MP4.</summary>
        public async Task<string> RecordAsync(string name, TimeSpan length, CancellationToken ct)
        {
            var file = Path.Combine(_root, name + ".mp4");
            await RequestAsync("EngineStartRecording", new JsonObject { ["path"] = file }, ct);
            await Task.Delay(length, ct);
            await RequestAsync("EngineStopRecording", null, ct);
            var waited = Stopwatch.StartNew();
            while ((await RequestAsync("GetRecordStatus", null, ct)).GetProperty("outputActive").GetBoolean())
            {
                Assert.True(waited.Elapsed < TimeSpan.FromSeconds(30), "The recording never finished.");
                await Task.Delay(200, ct);
            }

            Assert.True(File.Exists(file), "The recording left no file.");
            return file;
        }

        /// <summary>One frame of a recording, <paramref name="seconds"/> in, as it plays back.</summary>
        public async Task<Picture> FrameAsync(string file, double seconds, int width, int height, CancellationToken ct)
        {
            var start = new ProcessStartInfo(_tools.FfmpegPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "-v", "error", "-ss", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture), "-i", file, "-frames:v", "1", "-pix_fmt", "rgba", "-f", "rawvideo", "-" })
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg didn't start.");
            var error = process.StandardError.ReadToEndAsync(ct);
            using var frame = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(frame, ct);
            await process.WaitForExitAsync(ct);
            Assert.True(process.ExitCode == 0, await error);
            Assert.Equal(width * height * 4, frame.Length);
            return new Picture(width, height, frame.ToArray());
        }

        /// <summary>Everything the engine has written to its log since the folder was made.</summary>
        public string ReadLog()
        {
            var text = new StringBuilder();
            if (!Directory.Exists(_paths.LogsDir))
            {
                return string.Empty;
            }

            foreach (var file in Directory.EnumerateFiles(_paths.LogsDir, "engine-*.log").Order(StringComparer.Ordinal))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                text.Append(reader.ReadToEnd());
            }

            return text.ToString();
        }

        public async Task WaitForLogAsync(string text, CancellationToken ct)
        {
            var started = Stopwatch.StartNew();
            while (!ReadLog().Contains(text, StringComparison.Ordinal))
            {
                if (started.Elapsed > TimeSpan.FromSeconds(30))
                {
                    Assert.Fail($"The engine log never said \"{text}\". Its makeup lines:\n{string.Join('\n', MakeupLines(ReadLog()))}");
                }

                await Task.Delay(100, ct);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            foreach (var leftover in ProcessesUnder(_root))
            {
                Stop(leftover);
                leftover.Dispose();
            }

            _http.Dispose();
            // The log file stays open until the logging provider closes, so close it before deleting the folder.
            await _provider.DisposeAsync();
            DeleteFolder(_root);
        }

        private async Task ConnectAsync(CancellationToken ct)
        {
            _supervisor = new EngineSupervisor(_settings, _tools, new FakeRelay(), _paths, _provider.GetRequiredService<ILogger<EngineSupervisor>>(), new EngineSupervisorOptions { CreateAudioDefaults = false });
            await _supervisor.StartAsync(ct);
            _controller = new ObsController(_settings, new FakeSecrets(), new FakeRelay(), new FakeOverlay(), _provider.GetRequiredService<ILogger<ObsController>>(), engine: _supervisor);
            var connected = await _controller.ConnectAsync(ct);
            Assert.True(connected.BuiltInEngine, connected.Error);
            _process = Process.GetProcessById(_supervisor.Current!.ProcessId);
        }

        private async Task StopAsync()
        {
            if (_controller is not null)
            {
                await _controller.DisposeAsync();
                _controller = null;
            }

            if (_supervisor is not null)
            {
                await _supervisor.DisposeAsync();
                _supervisor = null;
            }

            _process?.Dispose();
            _process = null;
        }

        private static void Stop(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }

        private static List<Process> ProcessesUnder(string folder)
        {
            var prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var found = new List<Process>();
            foreach (var name in EngineProcessNames)
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    string? file = null;
                    try
                    {
                        file = process.MainModule?.FileName;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                    {
                    }

                    if (file is not null && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(process);
                    }
                    else
                    {
                        process.Dispose();
                    }
                }
            }

            return found;
        }

        private static void DeleteFolder(string folder)
        {
            for (var i = 0; i < 10 && Directory.Exists(folder); i++)
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(500);
                }
            }
        }
    }

    private sealed class FakeSecrets : ISecretStore
    {
        public string? LoadWarning => null;

        public event EventHandler<string>? Changed { add { } remove { } }

        public string? Get(string name) => null;

        public bool Has(string name) => false;

        public void Set(string name, string? value)
        {
        }
    }

    private sealed class FakeOverlay : IOverlayInfo
    {
        public string OverlayUrl => "http://127.0.0.1:9/overlay?token=makeup-test";

        public int Port => 9;

        public bool PortChanged => false;

        public int ObsClientCount => 0;

        public int BrowserClientCount => 0;

        public event EventHandler? Changed { add { } remove { } }

        public void ResetOverlayLink()
        {
        }
    }

    private sealed class FakeRelay : IRelayEngine
    {
        public RelayStatus Status => RelayStatus.Initial;

        public DateTimeOffset? LiveSince => null;

        public string ObsServerUrl => "rtmp://127.0.0.1:1935";

        public string ObsStreamKey => "stream-123?sign=fake";

        public event EventHandler? StatusChanged { add { } remove { } }

        public event EventHandler? Changed { add { } remove { } }

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, string.Empty);

        public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));
    }
}
