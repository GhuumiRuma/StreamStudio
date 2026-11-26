using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Tools;

public sealed class ToolsManagerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-tools-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public async Task InstallsTinyPinnedZipsAndDetectsDamage()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var mediaZip = CreateZip(("mediamtx.exe", "fake"), ("LICENSE", "mit"));
        var ffmpegZip = CreateZip(("root/bin/ffmpeg.exe", "fake"), ("root/bin/ffprobe.exe", "probe"), ("root/LICENSE", "gpl"), ("root/README.txt", "readme"));
        var media = Package("mediamtx", "MediaMTX", "1.0.0", mediaZip, [new ToolEntry("mediamtx.exe", "mediamtx.exe"), new ToolEntry("LICENSE", "LICENSE")]);
        var ffmpeg = Package("ffmpeg", "FFmpeg", "2.0.0", ffmpegZip, [new ToolEntry("root/bin/ffmpeg.exe", "ffmpeg.exe"), new ToolEntry("root/bin/ffprobe.exe", "ffprobe.exe"), new ToolEntry("root/LICENSE", "LICENSE"), new ToolEntry("root/README.txt", "README.txt")]);
        var manager = Manager(paths, new ToolManifest([media, ffmpeg]), new BytesHandler(mediaZip, ffmpegZip), new FakeRunner());
        var progress = new List<ToolInstallProgress>();
        await manager.InstallAsync(new SyncProgress<ToolInstallProgress>(progress.Add));
        Assert.True(manager.IsReady);
        Assert.EndsWith("mediamtx.exe", manager.MediaMtxPath);
        Assert.Contains(progress, p => p.Stage.Contains("Downloading MediaMTX", StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(paths.ToolsDir, "ffmpeg", "2.0.0", "installed.json")));

        File.WriteAllText(Path.Combine(paths.ToolsDir, "ffmpeg", "2.0.0", "ffmpeg.exe"), "damaged");
        await manager.RefreshFromDisk(checkHashes: true);
        Assert.Equal(ToolsState.Failed, manager.Status.State);
        Assert.Contains("damaged", manager.Status.Error);
    }

    [Fact]
    public async Task HashMismatchAndUnknownImportAreFriendlyFailures()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var zip = CreateZip(("mediamtx.exe", "fake"), ("LICENSE", "mit"));
        var package = new ToolPackage("mediamtx", "MediaMTX", "1", "https://example/media", zip.Length, new string('0', 64), [new ToolEntry("mediamtx.exe", "mediamtx.exe")], "MIT", "source", "home");
        var manager = Manager(paths, new ToolManifest([package]), new BytesHandler(zip), new FakeRunner());
        await manager.InstallAsync();
        Assert.Equal(ToolsState.Failed, manager.Status.State);
        Assert.Contains("fingerprint", manager.Status.Error);

        var unknown = Path.Combine(_root, "unknown.zip");
        Directory.CreateDirectory(_root);
        await File.WriteAllBytesAsync(unknown, zip);
        await manager.ImportZipAsync(unknown);
        Assert.Contains("supported releases", manager.Status.Error);
    }

    [Fact]
    public async Task CustomFfmpegChecksProtocolsAndSavesSetting()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var exe = Path.Combine(_root, "ffmpeg.exe");
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(exe, "fake");
        var manager = Manager(paths, new ToolManifest([]), new BytesHandler([]), new FakeRunner());
        var ok = await manager.SetCustomFfmpegAsync(exe);
        Assert.True(ok.Ok);
        Assert.Equal(exe, manager.FfmpegPath);
        Assert.True(manager.Status.UsingCustomFfmpeg);

        var bad = Path.Combine(_root, "bad.exe");
        await File.WriteAllTextAsync(bad, "fake");
        var fail = await manager.SetCustomFfmpegAsync(bad);
        Assert.False(fail.Ok);
        Assert.Contains(fail.Problems, p => p.Contains("RTMPS", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SaysItChangedAfterEveryCheckEvenWhenNothingDid()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var manager = Manager(paths, new ToolManifest([]), new BytesHandler([]), new FakeRunner());
        var seen = new List<ToolsStatus>();
        manager.Changed += (sender, _) =>
        {
            Assert.Same(manager, sender);
            seen.Add(manager.Status);
        };

        await manager.RefreshFromDisk(checkHashes: false);
        await manager.RefreshFromDisk(checkHashes: false);

        Assert.Equal(2, seen.Count);
        Assert.Equal(seen[0], seen[1]);
    }

    [Fact]
    public async Task AListenerThatThrowsReachesTheCodeThatCheckedTheTools()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var manager = Manager(paths, new ToolManifest([]), new BytesHandler([]), new FakeRunner());
        manager.Changed += (_, _) => throw new InvalidOperationException("The page broke.");

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => manager.RefreshFromDisk(checkHashes: false));

        Assert.Equal("The page broke.", thrown.Message);
    }

    private ToolsManager Manager(AppPaths paths, ToolManifest manifest, HttpMessageHandler handler, IToolProcessRunner runner)
    {
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        return new ToolsManager(paths, settings, new HttpClient(handler), TimeProvider.System, NullLogger<ToolsManager>.Instance, manifest, runner);
    }

    private static ToolPackage Package(string id, string name, string version, byte[] zip, IReadOnlyList<ToolEntry> entries) =>
        new(id, name, version, "https://example/" + id, zip.Length, Sha(zip), entries, "MIT", "source", "home");

    private static byte[] CreateZip(params (string Name, string Text)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(text);
            }
        }
        return ms.ToArray();
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class BytesHandler(params byte[][] payloads) : HttpMessageHandler
    {
        private int _index;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var payload = payloads[Math.Min(_index++, payloads.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
        }
    }

    private sealed class FakeRunner : IToolProcessRunner
    {
        public Task<ToolProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (Path.GetFileName(fileName).StartsWith("bad", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(new ToolProcessResult(0, "ffmpeg version bad\nProtocols:\n rtmp\nEncoders:\n libx264"));
            if (Path.GetFileName(fileName).Equals("mediamtx.exe", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(new ToolProcessResult(0, "v1.0.0"));
            if (arguments.Contains("-protocols")) return Task.FromResult(new ToolProcessResult(0, "rtmp\nrtmps"));
            if (arguments.Contains("-encoders")) return Task.FromResult(new ToolProcessResult(0, "libx264"));
            return Task.FromResult(new ToolProcessResult(0, "ffmpeg version 2.0.0"));
        }
    }
}
