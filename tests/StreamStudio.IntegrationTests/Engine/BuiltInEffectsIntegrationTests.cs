using System.Diagnostics;
using System.IO.Compression;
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

namespace StreamStudio.IntegrationTests.Engine;

public sealed class BuiltInEffectsIntegrationTests
{
    private static readonly string[] EngineProcessNames = ["StreamStudio.Engine", "obs-browser-page", "obs-ffmpeg-mux", "obs-nvenc-test"];

    [Fact(Timeout = 300000)]
    public async Task ChromaKeyAppliesLiveAndPersists()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run the built-in effects integration test.");
        var obsZip = RequiredFile("STREAMSTUDIO_TEST_OBS_ZIP", "OBS-Studio-32.2.2-Windows-x64.zip");
        var root = Path.Combine(Path.GetTempPath(), "ss040-effects-e2e-" + Guid.NewGuid().ToString("N"));
        var paths = AppPaths.ForRoot(root);
        paths.EnsureCreated();
        var provider = Services(paths);
        using var http = new HttpClient();
        EngineSupervisor? supervisor = null;
        ObsController? controller = null;
        Process? engineProcess = null;
        try
        {
            var settings = new SettingsService(paths, provider.GetRequiredService<ILogger<SettingsService>>());
            settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
            var tools = new ToolsManager(paths, settings, http, TimeProvider.System, provider.GetRequiredService<ILogger<ToolsManager>>());
            await tools.ImportZipAsync(obsZip, null, TestContext.Current.CancellationToken);
            supervisor = new EngineSupervisor(settings, tools, new FakeRelay(), paths, provider.GetRequiredService<ILogger<EngineSupervisor>>(), new EngineSupervisorOptions { CreateAudioDefaults = false });
            await supervisor.StartAsync(TestContext.Current.CancellationToken);
            controller = new ObsController(settings, new FakeSecrets(), new FakeRelay(), new FakeOverlay(), provider.GetRequiredService<ILogger<ObsController>>(), engine: supervisor);
            var connected = await controller.ConnectAsync(TestContext.Current.CancellationToken);
            Assert.True(connected.BuiltInEngine, connected.Error);
            engineProcess = Process.GetProcessById(supervisor.Current!.ProcessId);
            var scene = (await controller.RequestAsync("GetCurrentProgramScene", null, TestContext.Current.CancellationToken)).GetProperty("currentProgramSceneName").GetString()!;
            await controller.RequestAsync("SetVideoSettings", new JsonObject { ["baseWidth"] = 320, ["baseHeight"] = 180, ["outputWidth"] = 320, ["outputHeight"] = 180, ["fpsNumerator"] = 30, ["fpsDenominator"] = 1 }, TestContext.Current.CancellationToken);
            await CreateColorAsync(controller, scene, "red bottom", 0xFF0000FF, TestContext.Current.CancellationToken);
            await CreateColorAsync(controller, scene, "green top", 0xFF00FF00, TestContext.Current.CancellationToken);
            await controller.RequestAsync("CreateSourceFilter", new JsonObject
            {
                ["sourceName"] = "green top",
                ["filterName"] = "Green screen",
                ["filterKind"] = "chroma_key_filter_v2",
                ["filterSettings"] = ObsEffects.GreenScreenSettings("green", null, 400, 80, 100),
            }, TestContext.Current.CancellationToken);

            var keyed = await CenterPixelAsync(controller, scene, TestContext.Current.CancellationToken);
            Assert.True(keyed.R > 180 && keyed.G < 80 && keyed.B < 80, $"Expected red with key on, got {keyed}.");
            await controller.RequestAsync("SetSourceFilterEnabled", new JsonObject { ["sourceName"] = "green top", ["filterName"] = "Green screen", ["filterEnabled"] = false }, TestContext.Current.CancellationToken);
            var disabled = await CenterPixelAsync(controller, scene, TestContext.Current.CancellationToken);
            Assert.True(disabled.G > 180 && disabled.R < 80 && disabled.B < 80, $"Expected green with key off, got {disabled}.");

            await controller.DisposeAsync();
            controller = null;
            await supervisor.DisposeAsync();
            supervisor = null;

            supervisor = new EngineSupervisor(settings, tools, new FakeRelay(), paths, provider.GetRequiredService<ILogger<EngineSupervisor>>(), new EngineSupervisorOptions { CreateAudioDefaults = false });
            await supervisor.StartAsync(TestContext.Current.CancellationToken);
            controller = new ObsController(settings, new FakeSecrets(), new FakeRelay(), new FakeOverlay(), provider.GetRequiredService<ILogger<ObsController>>(), engine: supervisor);
            var reconnected = await controller.ConnectAsync(TestContext.Current.CancellationToken);
            Assert.True(reconnected.BuiltInEngine, reconnected.Error);
            var filters = await controller.RequestAsync("GetSourceFilterList", new JsonObject { ["sourceName"] = "green top" }, TestContext.Current.CancellationToken);
            Assert.Contains(filters.GetProperty("filters").EnumerateArray(), f => f.GetProperty("filterName").GetString() == "Green screen" && f.GetProperty("filterKind").GetString() == "chroma_key_filter_v2");
        }
        finally
        {
            if (controller is not null) await controller.DisposeAsync();
            if (supervisor is not null) await supervisor.DisposeAsync();
            foreach (var leftover in ProcessesUnder(root)) { Stop(leftover); leftover.Dispose(); }
            engineProcess?.Dispose();
            // The log file stays open until the logging provider closes, so close it before deleting the folder.
            await provider.DisposeAsync();
            DeleteFolder(root);
        }
    }

    private static ServiceProvider Services(AppPaths paths)
    {
        var services = new ServiceCollection();
        services.AddStreamStudioMasking();
        services.AddLogging(builder => builder.AddStreamStudioLogging(paths));
        return services.BuildServiceProvider();
    }

    private static async Task CreateColorAsync(ObsController controller, string scene, string name, long color, CancellationToken ct) =>
        await controller.RequestAsync("CreateInput", new JsonObject { ["sceneName"] = scene, ["inputName"] = name, ["inputKind"] = "color_source_v3", ["inputSettings"] = new JsonObject { ["color"] = color, ["width"] = 320, ["height"] = 180 }, ["sceneItemEnabled"] = true }, ct);

    private static async Task<(byte R, byte G, byte B)> CenterPixelAsync(ObsController controller, string scene, CancellationToken ct)
    {
        var response = await controller.RequestAsync("GetSourceScreenshot", new JsonObject { ["sourceName"] = scene, ["imageFormat"] = "png", ["imageWidth"] = 64, ["imageHeight"] = 36 }, ct);
        var data = response.GetProperty("imageData").GetString()!;
        var png = Convert.FromBase64String(data[(data.IndexOf(',') + 1)..]);
        return PngCenter(png);
    }

    private static (byte R, byte G, byte B) PngCenter(byte[] png)
    {
        using var input = new MemoryStream(png);
        Span<byte> sig = stackalloc byte[8];
        Assert.Equal(8, input.Read(sig));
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
            var name = System.Text.Encoding.ASCII.GetString(type);
            if (name == "IHDR") { width = ReadInt(data, 0); height = ReadInt(data, 4); Assert.Equal(8, data[8]); Assert.Equal(6, data[9]); }
            else if (name == "IDAT") compressed.Write(data);
            else if (name == "IEND") break;
        }
        compressed.Position = 0;
        using var z = new ZLibStream(compressed, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var bytes = raw.ToArray();
        var stride = width * 4;
        var rows = new byte[height][];
        var pos = 0;
        for (var y = 0; y < height; y++)
        {
            var filter = bytes[pos++];
            var row = bytes.AsSpan(pos, stride).ToArray();
            pos += stride;
            var prev = y == 0 ? null : rows[y - 1];
            Unfilter(row, prev, filter, 4);
            rows[y] = row;
        }
        var offset = (width / 2) * 4;
        var center = rows[height / 2];
        return (center[offset], center[offset + 1], center[offset + 2]);
    }

    private static int ReadInt(Stream s)
    {
        Span<byte> b = stackalloc byte[4];
        Assert.Equal(4, s.Read(b));
        return ReadInt(b, 0);
    }

    private static int ReadInt(ReadOnlySpan<byte> b, int offset) => (b[offset] << 24) | (b[offset + 1] << 16) | (b[offset + 2] << 8) | b[offset + 3];

    private static void Unfilter(byte[] row, byte[]? prev, int filter, int bpp)
    {
        for (var i = 0; i < row.Length; i++)
        {
            var left = i >= bpp ? row[i - bpp] : 0;
            var up = prev?[i] ?? 0;
            var upLeft = i >= bpp ? prev?[i - bpp] ?? 0 : 0;
            row[i] = (byte)(row[i] + (filter switch
            {
                0 => 0,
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

    private static string RequiredFile(string variable, string what)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(value) && File.Exists(value), $"Set {variable} to {what}.");
        return value!;
    }

    private static void Stop(Process process) { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { } }
    private static List<Process> ProcessesUnder(string folder)
    {
        var prefix = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var found = new List<Process>();
        foreach (var name in EngineProcessNames)
        foreach (var process in Process.GetProcessesByName(name))
        {
            string? file = null;
            try { file = process.MainModule?.FileName; } catch { }
            if (file is not null && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) found.Add(process); else process.Dispose();
        }
        return found;
    }
    private static void DeleteFolder(string folder) { for (var i = 0; i < 10 && Directory.Exists(folder); i++) { try { Directory.Delete(folder, true); } catch { Thread.Sleep(500); } } }

    private sealed class FakeSecrets : ISecretStore { public string? LoadWarning => null; public event EventHandler<string>? Changed { add { } remove { } } public string? Get(string name) => null; public bool Has(string name) => false; public void Set(string name, string? value) { } }
    private sealed class FakeOverlay : IOverlayInfo { public string OverlayUrl => "http://127.0.0.1:9/overlay?token=effects-test"; public int Port => 9; public bool PortChanged => false; public int ObsClientCount => 0; public int BrowserClientCount => 0; public event EventHandler? Changed { add { } remove { } } public void ResetOverlayLink() { } }
    private sealed class FakeRelay : IRelayEngine
    {
        public RelayStatus Status => RelayStatus.Initial; public DateTimeOffset? LiveSince => null; public event EventHandler? StatusChanged { add { } remove { } } public event EventHandler? Changed { add { } remove { } }
        public string ObsServerUrl => "rtmp://127.0.0.1:1935"; public string ObsStreamKey => "stream-123?sign=fake";
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask; public Task ApplyNowAsync(string destinationId, CancellationToken cancellationToken = default) => Task.CompletedTask; public Task RegeneratePublishKeyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public BandwidthEstimate EstimateBandwidth(AppSettings settings) => new(0, 0, 0, string.Empty); public Task<EncoderInfo> DetectVerticalEncoderAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EncoderInfo("libx264", "CPU (x264)", false, null));
    }
}
