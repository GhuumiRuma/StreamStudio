using System.ComponentModel;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Tools;

public sealed class ToolsManagerRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-tools-reg-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public async Task StartupDoesNotRunProcessesAndBackgroundDetectsDamage()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var zip = CreateZip(("mediamtx.exe", "fake"), ("LICENSE", "mit"));
        var package = Package("mediamtx", "MediaMTX", "1.0.0", zip, [new ToolEntry("mediamtx.exe", "mediamtx.exe"), new ToolEntry("LICENSE", "LICENSE")]);
        var runner = new CountingRunner();
        var manager = Manager(paths, new ToolManifest([package]), new BytesHandler(zip), runner);
        await manager.InstallAsync();
        Assert.NotNull(manager.MediaMtxPath);
        var second = Manager(paths, new ToolManifest([package]), new BytesHandler(zip), runner);
        Assert.Equal(1, runner.Calls);
        File.WriteAllText(second.MediaMtxPath!, "damaged");
        await second.RefreshFromDisk(checkHashes: true);
        Assert.Equal(ToolsState.Failed, second.Status.State);
    }

    [Fact]
    public async Task ProgressZipSlipInstalledJsonAndNetworkToolName()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var zip = CreateZip(("mediamtx.exe", "fake"), ("LICENSE", "mit"), ("../evil.txt", "bad"));
        var package = Package("mediamtx", "MediaMTX", "1.0.0", zip, [new ToolEntry("mediamtx.exe", "mediamtx.exe"), new ToolEntry("LICENSE", "LICENSE")]);
        var manager = Manager(paths, new ToolManifest([package]), new BytesHandler(zip), new CountingRunner());
        var progress = new List<ToolInstallProgress>();
        await manager.InstallAsync(new SyncProgress<ToolInstallProgress>(progress.Add));
        Assert.Contains(progress, p => p.Stage == "Downloading MediaMTX");
        Assert.Contains(progress, p => p.Stage == "Checking the download");
        Assert.Contains(progress, p => p.Stage == "Unpacking MediaMTX");
        Assert.Contains(progress, p => p.Stage == "Testing MediaMTX");
        Assert.False(File.Exists(Path.Combine(paths.ToolsDir, "mediamtx", "evil.txt")));
        Assert.Contains("zipSha256", File.ReadAllText(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "installed.json")));

        var failed = Manager(AppPaths.ForRoot(Path.Combine(_root, "net")), new ToolManifest([package]), new ThrowingHandler(), new CountingRunner());
        await failed.InstallAsync();
        Assert.Equal("Couldn't download MediaMTX — check your internet connection and try again.", failed.Status.Error);
    }

    [Fact]
    public async Task FolderMoveTriesAgainWhileAScannerHoldsAFile()
    {
        var failures = 3;
        var calls = 0;
        var pauses = new List<TimeSpan>();
        await ToolInstaller.MoveWithRetryAsync(
            () => { calls++; if (failures-- > 0) throw new IOException("The process cannot access the file because it is being used by another process."); },
            delay: (pause, _) => { pauses.Add(pause); return Task.CompletedTask; },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(4, calls);
        Assert.Equal(3, pauses.Count);
    }

    [Fact]
    public async Task FolderMoveTriesAgainOnAccessDeniedToo()
    {
        var calls = 0;
        await ToolInstaller.MoveWithRetryAsync(
            () => { if (calls++ == 0) throw new UnauthorizedAccessException(); },
            delay: (_, _) => Task.CompletedTask,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task FolderMoveGivesUpAfterAboutTenSecondsAndKeepsTheError()
    {
        var calls = 0;
        var waited = TimeSpan.Zero;
        var ex = await Assert.ThrowsAsync<IOException>(() => ToolInstaller.MoveWithRetryAsync(
            () => { calls++; throw new IOException("locked"); },
            delay: (pause, _) => { waited += pause; return Task.CompletedTask; },
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("locked", ex.Message);
        Assert.Equal(50, calls);
        Assert.InRange(waited.TotalSeconds, 9.5, 10.5);
    }

    [Fact]
    public async Task FolderMoveDoesNotWaitForAMissingFolder()
    {
        var calls = 0;
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => ToolInstaller.MoveWithRetryAsync(
            () => { calls++; throw new DirectoryNotFoundException(); },
            delay: (_, _) => Task.CompletedTask,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CancellationResetsStatus()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var zip = CreateZip(("mediamtx.exe", "fake"), ("LICENSE", "mit"));
        var package = Package("mediamtx", "MediaMTX", "1.0.0", zip, [new ToolEntry("mediamtx.exe", "mediamtx.exe")]);
        using var cts = new CancellationTokenSource();
        var manager = Manager(paths, new ToolManifest([package]), new CancelingHandler(cts), new CountingRunner());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.InstallAsync(cancellationToken: cts.Token));
        Assert.NotEqual(ToolsState.Installing, manager.Status.State);
        Assert.Empty(Directory.Exists(Path.Combine(paths.ToolsDir, "downloads")) ? Directory.EnumerateFiles(Path.Combine(paths.ToolsDir, "downloads"), "*.partial") : []);
    }

    [Fact]
    public async Task CustomFfmpegProblemsAndReadiness()
    {
        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var custom = Path.Combine(_root, "ffmpeg.exe"); Directory.CreateDirectory(_root); await File.WriteAllTextAsync(custom, "fake");
        var mediaZip = CreateZip(("mediamtx.exe", "fake"), ("LICENSE", "mit"));
        var media = Package("mediamtx", "MediaMTX", "1.0.0", mediaZip, [new ToolEntry("mediamtx.exe", "mediamtx.exe")]);
        var runner = new CountingRunner();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        settings.Update(s => s.Tools.CustomFfmpegPath = custom);
        var manager = new ToolsManager(paths, settings, new HttpClient(new BytesHandler(mediaZip)), TimeProvider.System, NullLogger<ToolsManager>.Instance, new ToolManifest([media]), runner);
        await manager.InstallAsync();
        Assert.True(manager.IsReady);

        var timeout = new ToolsManager(paths, settings, new HttpClient(new BytesHandler(mediaZip)), TimeProvider.System, NullLogger<ToolsManager>.Instance, new ToolManifest([media]), new ProblemRunner("timeout"));
        Assert.Contains("didn't respond", (await timeout.SetCustomFfmpegAsync(custom)).Problems.Single());
        var win32 = new ToolsManager(paths, settings, new HttpClient(new BytesHandler(mediaZip)), TimeProvider.System, NullLogger<ToolsManager>.Instance, new ToolManifest([media]), new ProblemRunner("win32"));
        Assert.Contains("Couldn't run", (await win32.SetCustomFfmpegAsync(custom)).Problems.Single());
        var noRtmps = new ToolsManager(paths, settings, new HttpClient(new BytesHandler(mediaZip)), TimeProvider.System, NullLogger<ToolsManager>.Instance, new ToolManifest([media]), new ProblemRunner("no-rtmps"));
        Assert.Contains("RTMPS", (await noRtmps.SetCustomFfmpegAsync(custom)).Problems.Single());
        var noX264 = new ToolsManager(paths, settings, new HttpClient(new BytesHandler(mediaZip)), TimeProvider.System, NullLogger<ToolsManager>.Instance, new ToolManifest([media]), new ProblemRunner("no-x264"));
        Assert.Contains("libx264", (await noX264.SetCustomFfmpegAsync(custom)).Problems.Single());
    }

    [Fact]
    public void FindCandidatesIgnoresGarbagePath()
    {
        var old = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", "\"\";?:\\bad\\path");
            var manager = Manager(AppPaths.ForRoot(_root), new ToolManifest([]), new BytesHandler([]), new CountingRunner());
            _ = manager.FindFfmpegCandidates();
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", old);
        }
    }

    private ToolsManager Manager(AppPaths paths, ToolManifest manifest, HttpMessageHandler handler, IToolProcessRunner runner)
    {
        paths.EnsureCreated();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        return new ToolsManager(paths, settings, new HttpClient(handler), TimeProvider.System, NullLogger<ToolsManager>.Instance, manifest, runner);
    }

    private static ToolPackage Package(string id, string name, string version, byte[] zip, IReadOnlyList<ToolEntry> entries) => new(id, name, version, "https://example/" + id, zip.Length, Sha(zip), entries, "MIT", "source", "home");
    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static byte[] CreateZip(params (string Name, string Text)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open()); writer.Write(text);
            }
        }
        return ms.ToArray();
    }

    private sealed class BytesHandler(params byte[][] payloads) : HttpMessageHandler
    {
        private int _index;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payloads.Length == 0 ? [] : payloads[Math.Min(_index++, payloads.Length - 1)]) });
    }
    private sealed class ThrowingHandler : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("no network"); }
    private sealed class CancelingHandler(CancellationTokenSource cts) : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) { cts.Cancel(); return Task.FromCanceled<HttpResponseMessage>(cancellationToken); } }
    private sealed class CountingRunner : IToolProcessRunner
    {
        public int Calls { get; private set; }
        public Task<ToolProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Calls++;
            if (Path.GetFileName(fileName).Equals("mediamtx.exe", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(new ToolProcessResult(0, "v1.0.0"));
            if (arguments.Contains("-protocols")) return Task.FromResult(new ToolProcessResult(0, "rtmp\nrtmps"));
            if (arguments.Contains("-encoders")) return Task.FromResult(new ToolProcessResult(0, "libx264"));
            return Task.FromResult(new ToolProcessResult(0, "ffmpeg version 2.0.0"));
        }
    }
    private sealed class ProblemRunner(string mode) : IToolProcessRunner
    {
        public Task<ToolProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) => mode switch
        {
            "timeout" => Task.FromCanceled<ToolProcessResult>(new CancellationToken(true)),
            "win32" => throw new Win32Exception(193),
            "no-rtmps" when arguments.Contains("-protocols") => Task.FromResult(new ToolProcessResult(0, "rtmp")),
            "no-x264" when arguments.Contains("-encoders") => Task.FromResult(new ToolProcessResult(0, "h264_nvenc")),
            _ when arguments.Contains("-protocols") => Task.FromResult(new ToolProcessResult(0, "rtmp\nrtmps")),
            _ when arguments.Contains("-encoders") => Task.FromResult(new ToolProcessResult(0, "libx264")),
            _ => Task.FromResult(new ToolProcessResult(0, "ffmpeg version custom")),
        };
    }
}

