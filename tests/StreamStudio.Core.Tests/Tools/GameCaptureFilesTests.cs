using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tests.Engine;
using StreamStudio.Core.Tools;
using StreamStudio.Engine.Contracts.GameCapture;

namespace StreamStudio.Core.Tests.Tools;

/// <summary>
/// Game capture's pinned files: reading just them out of the engine zip on the server, checking them against their
/// fingerprints, and putting them in place. Everything here uses made-up files; the real pins are only checked for shape.
/// </summary>
public sealed class GameCaptureFilesTests : IDisposable
{
    private const string Url = "https://example/obs";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-gamecapture-files-" + Guid.NewGuid().ToString("N"));
    private readonly CaptureLogger<ToolsManager> _log = new();

    public GameCaptureFilesTests() => Directory.CreateDirectory(_root);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    // --- The real pins ---------------------------------------------------------------------------------------------

    [Fact]
    public void ThePinsAreOneHookTwoHelpersAndAVulkanLayerForEachBitness()
    {
        var files = GameCaptureFilePins.Files;

        Assert.Equal(8, files.Count);
        Assert.Equal(8, files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(files, f => Assert.Matches("^[0-9A-F]{64}$", f.Sha256));
        Assert.All(files, f => Assert.InRange(f.Length, 100, 1_000_000));
        Assert.Equal(["obs-vulkan32.json", "obs-vulkan64.json"], files.Where(f => f.IsVulkanLayer).Select(f => f.Name).Order(StringComparer.Ordinal));
        foreach (var bits in GameCaptureFilePins.Bitnesses)
        {
            Assert.Equal(
                [$"graphics-hook{bits}.dll", $"obs-vulkan{bits}.json", $"get-graphics-offsets{bits}.exe", $"inject-helper{bits}.exe"],
                GameCaptureFilePins.ForBits(bits).Select(f => f.Name));
            Assert.All(GameCaptureFilePins.ForBits(bits), f => Assert.Equal(bits, f.Bits));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => GameCaptureFilePins.Hook(16));
        Assert.Equal(new Version(1, 8, 8, 0), GameCaptureFilePins.HookVersion);
        Assert.Equal("32.2.2", GameCaptureFilePins.ObsVersion);
        Assert.Equal(GameCaptureFilePins.ObsVersion, ToolManifest.CreateEnginePackage().Version);
    }

    [Fact]
    public void VulkanLayersAreKeptAsideAndEverythingElseGoesInWinCapturesDataFolder()
    {
        var runtime = Path.Combine(_root, "obs", "32.2.2");

        Assert.Equal(Path.Combine(runtime, "game-capture", "obs-vulkan64.json"), GameCaptureFilePins.InstalledPath(runtime, GameCaptureFilePins.VulkanLayer(64)));
        Assert.Equal(Path.Combine(runtime, "data", "obs-plugins", "win-capture", "graphics-hook64.dll"), GameCaptureFilePins.InstalledPath(runtime, GameCaptureFilePins.Hook(64)));
        Assert.Equal(Path.Combine(runtime, "data", "obs-plugins", "win-capture", "inject-helper32.exe"), GameCaptureFilePins.InstalledPath(runtime, GameCaptureFilePins.InjectHelper(32)));
    }

    [Fact]
    public void ASignedFileChecksOutAndAnUnsignedOneDoesnt()
    {
        var signed = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "coreclr.dll");
        var unsigned = Path.Combine(_root, "made-up.dll");
        File.WriteAllBytes(unsigned, RandomBytes(4096, seed: 5));

        Assert.Equal(0, Authenticode.Verify(signed));
        Assert.NotEqual(0, Authenticode.Verify(unsigned));
        Assert.NotEqual(0, Authenticode.Verify(Path.Combine(_root, "not-there.dll")));
    }

    // --- Reading parts of a file on a server -----------------------------------------------------------------------

    [Fact]
    public async Task ReadsAnyPartOfTheFileAndKeepsWhatItAlreadyHas()
    {
        var bytes = RandomBytes(1_300_000, seed: 3);
        var server = new RangeServer(bytes);
        await using var stream = new HttpRangeStream(new HttpClient(server), new Uri(Url), bytes.Length);
        Assert.True(stream.CanRead);
        Assert.True(stream.CanSeek);
        Assert.False(stream.CanWrite);
        Assert.Equal(bytes.Length, stream.Length);

        foreach (var (at, count) in new[] { (0L, 100), (262_000L, 400), (1_299_950L, 50) })
        {
            stream.Position = at;
            var buffer = new byte[count];
            await stream.ReadExactlyAsync(buffer, Ct);
            Assert.Equal(bytes.AsSpan((int)at, count).ToArray(), buffer);
        }

        Assert.Equal(0, await stream.ReadAsync(new byte[10], Ct));

        // Already downloaded, so no more requests (read synchronously too).
        stream.Seek(5, SeekOrigin.Begin);
        var again = new byte[300_000];
        stream.ReadExactly(again);
        Assert.Equal(bytes.AsSpan(5, again.Length).ToArray(), again);

        Assert.Equal(3, stream.Requests);
        Assert.Equal(["0-262143", "262144-524287", "1048576-1299999"], server.Ranges);
        Assert.Equal(262_144 * 2 + (1_300_000 - 1_048_576), stream.BytesFetched);
    }

    [Fact]
    public async Task SeeksLikeAFile()
    {
        var bytes = RandomBytes(1000, seed: 4);
        await using var stream = new HttpRangeStream(new HttpClient(new RangeServer(bytes)), new Uri(Url), bytes.Length);

        Assert.Equal(990, stream.Seek(-10, SeekOrigin.End));
        Assert.Equal(995, stream.Seek(5, SeekOrigin.Current));
        Assert.Equal(bytes[995], (byte)stream.ReadByte());
        Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => stream.Write([1], 0, 1));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HttpRangeStream(new HttpClient(new RangeServer(bytes)), new Uri(Url), 0));
    }

    [Fact]
    public async Task AServerThatSendsTheWholeFileInsteadIsNoticed()
    {
        var bytes = RandomBytes(1000, seed: 4);
        await using var stream = new HttpRangeStream(new HttpClient(new RangeServer(bytes) { HonourRanges = false }), new Uri(Url), bytes.Length);

        await Assert.ThrowsAsync<RangeNotSupportedException>(() => stream.ReadAsync(new byte[10], Ct).AsTask());
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, 1)]
    public async Task APartThatIsntTheOneAskedForIsRefused(int fromShift, int toShift, int lengthShift)
    {
        var bytes = RandomBytes(300_000, seed: 4);
        var server = new RangeServer(bytes) { ChangeRange = (from, to, length) => (from + fromShift, to + toShift, length + lengthShift) };
        await using var stream = new HttpRangeStream(new HttpClient(server), new Uri(Url), bytes.Length);

        await Assert.ThrowsAsync<RangeNotSupportedException>(() => stream.ReadAsync(new byte[10], Ct).AsTask());
    }

    [Fact]
    public async Task AFileIsNeverFetchedPieceByPieceForever()
    {
        var bytes = RandomBytes(1_300_000, seed: 3);
        await using var stream = new HttpRangeStream(new HttpClient(new RangeServer(bytes)), new Uri(Url), bytes.Length, maxRequests: 2);

        stream.Position = 0;
        await stream.ReadExactlyAsync(new byte[10], Ct);
        stream.Position = 600_000;
        await stream.ReadExactlyAsync(new byte[10], Ct);
        stream.Position = 1_200_000;

        var ex = await Assert.ThrowsAsync<IOException>(() => stream.ReadExactlyAsync(new byte[10], Ct).AsTask());
        Assert.Equal("Too many download requests for one file.", ex.Message);
    }

    [Fact]
    public async Task AStatusOtherThanPartialIsNoticed()
    {
        var bytes = RandomBytes(1000, seed: 4);
        await using var stream = new HttpRangeStream(new HttpClient(new RangeServer(bytes) { Status = HttpStatusCode.NotFound }), new Uri(Url), bytes.Length);

        var ex = await Assert.ThrowsAsync<RangeNotSupportedException>(() => stream.ReadAsync(new byte[10], Ct).AsTask());
        Assert.Contains("404", ex.Message, StringComparison.Ordinal);
    }

    // --- Checking and installing the files -------------------------------------------------------------------------

    [Fact]
    public void ChecksTheFilesAgainstTheirPins()
    {
        var (files, bytes) = MadeUpFiles();
        var runtime = Path.Combine(_root, "runtime");
        Assert.Equal(GameCaptureFilesState.Missing, GameCaptureFiles.Check(runtime, files));

        foreach (var file in files) Write(GameCaptureFilePins.InstalledPath(runtime, file), bytes[file.Name]);
        Assert.Equal(GameCaptureFilesState.Ready, GameCaptureFiles.Check(runtime, files));

        var hook = GameCaptureFilePins.InstalledPath(runtime, files[1]);
        File.WriteAllBytes(hook, Flip(bytes[files[1].Name]));
        Assert.Equal(GameCaptureFilesState.Damaged, GameCaptureFiles.Check(runtime, files));

        File.WriteAllBytes(hook, bytes[files[1].Name][..^1]);
        Assert.Equal(GameCaptureFilesState.Damaged, GameCaptureFiles.Check(runtime, files));

        File.WriteAllBytes(hook, bytes[files[1].Name]);
        File.Delete(GameCaptureFilePins.InstalledPath(runtime, files[6]));
        Assert.Equal(GameCaptureFilesState.Damaged, GameCaptureFiles.Check(runtime, files));

        // Made-up files never pass for the real ones.
        Assert.Equal(GameCaptureFilesState.Damaged, GameCaptureFiles.Check(runtime));
    }

    [Fact]
    public async Task InstallsThePinnedFilesAndLeavesMatchingOnesAlone()
    {
        var (files, bytes) = MadeUpFiles();
        var runtime = Path.Combine(_root, "runtime");
        using var archive = OpenZip(EngineZip(bytes, fillerBytes: 1000));

        Assert.Equal(8, await GameCaptureFiles.InstallFromArchiveAsync(archive, runtime, files, Ct));

        foreach (var file in files)
        {
            var folder = file.IsVulkanLayer ? Path.Combine(runtime, "game-capture") : Path.Combine(runtime, "data", "obs-plugins", "win-capture");
            Assert.Equal(bytes[file.Name], await File.ReadAllBytesAsync(Path.Combine(folder, file.Name), Ct));
        }

        Assert.False(File.Exists(Path.Combine(runtime, "data", "obs-plugins", "win-capture", "obs-vulkan64.json")));
        Assert.Equal(GameCaptureFilesState.Ready, GameCaptureFiles.Check(runtime, files));
        Assert.Equal(0, await GameCaptureFiles.InstallFromArchiveAsync(archive, runtime, files, Ct));
        Assert.Empty(Directory.GetFiles(runtime, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task AFileThatDoesntMatchItsFingerprintIsNeverPutInPlace()
    {
        var (files, bytes) = MadeUpFiles();
        var runtime = Path.Combine(_root, "runtime");
        var hook = files.Single(f => f.Name == "graphics-hook64.dll");
        var destination = GameCaptureFilePins.InstalledPath(runtime, hook);
        Write(destination, "the hook that was there"u8.ToArray());
        using var archive = OpenZip(EngineZip(new Dictionary<string, byte[]>(bytes) { [hook.Name] = Flip(bytes[hook.Name]) }, fillerBytes: 1000));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => GameCaptureFiles.InstallFromArchiveAsync(archive, runtime, files, Ct));

        Assert.Equal("graphics-hook64.dll in the engine package didn't match its fingerprint.", ex.Message);
        Assert.Equal("the hook that was there"u8.ToArray(), await File.ReadAllBytesAsync(destination, Ct));
        Assert.Empty(Directory.GetFiles(runtime, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task AFileOfTheWrongSizeIsRefusedBeforeAnythingIsWritten()
    {
        var (files, bytes) = MadeUpFiles();
        var runtime = Path.Combine(_root, "runtime");
        var first = files[0];
        using var archive = OpenZip(EngineZip(new Dictionary<string, byte[]>(bytes) { [first.Name] = [.. bytes[first.Name], 0] }, fillerBytes: 1000));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => GameCaptureFiles.InstallFromArchiveAsync(archive, runtime, files, Ct));

        Assert.Equal($"{first.Name} in the engine package isn't the expected size.", ex.Message);
        Assert.False(Directory.Exists(runtime));
    }

    [Fact]
    public async Task AZipWithoutTheFilesIsRefused()
    {
        var (files, bytes) = MadeUpFiles();
        var without = new Dictionary<string, byte[]>(bytes);
        without.Remove("obs-vulkan64.json");
        using var archive = OpenZip(EngineZip(without, fillerBytes: 1000));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => GameCaptureFiles.InstallFromArchiveAsync(archive, Path.Combine(_root, "runtime"), files, Ct));

        Assert.Equal("The engine package has no obs-vulkan64.json.", ex.Message);
    }

    // --- The tools manager -----------------------------------------------------------------------------------------

    [Fact]
    public async Task InstallingTheEngineAlsoInstallsGameCapturesFilesOutsideItsList()
    {
        var (files, bytes) = MadeUpFiles();
        var zip = EngineZip(bytes);
        var server = new RangeServer(zip);
        var paths = Paths();
        var manager = Manager(paths, server, EnginePackage(zip), files);

        await manager.InstallEngineAsync(cancellationToken: Ct);

        Assert.True(manager.Status.EngineState == ToolsState.Ready, manager.Status.EngineError + Environment.NewLine + _log.AllText);
        var runtime = manager.EngineRuntimeDirectory!;
        Assert.Equal(GameCaptureFilesState.Ready, GameCaptureFiles.Check(runtime, files));
        Assert.True(File.Exists(Path.Combine(runtime, "game-capture", "obs-vulkan64.json")));
        Assert.True(File.Exists(Path.Combine(runtime, "data", "obs-plugins", "win-capture", "graphics-hook64.dll")));
        Assert.False(File.Exists(Path.Combine(runtime, "data", "obs-plugins", "win-capture", "obs-vulkan64.json")));
        Assert.DoesNotContain("graphics-hook", await File.ReadAllTextAsync(Path.Combine(runtime, "installed.json"), Ct), StringComparison.Ordinal);
        await manager.RefreshFromDisk(checkHashes: true, Ct);
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);

        var requests = server.Ranges.Count;
        Assert.True(await manager.EnsureGameCaptureFilesAsync(cancellationToken: Ct));
        Assert.Equal(requests, server.Ranges.Count);
    }

    [Fact]
    public async Task AnEngineFromBeforeGameCaptureGetsJustTheFilesItNeeds()
    {
        var (files, bytes) = MadeUpFiles();
        var zip = EngineZip(bytes);
        var server = new RangeServer(zip);
        var (manager, _) = await EngineWithoutGameCaptureAsync(server, zip, files);
        server.Clear();

        Assert.True(await manager.EnsureGameCaptureFilesAsync(cancellationToken: Ct));

        Assert.Equal(GameCaptureFilesState.Ready, GameCaptureFiles.Check(manager.EngineRuntimeDirectory!, files));
        Assert.NotEmpty(server.Ranges);
        Assert.DoesNotContain(null, server.Ranges);
        Assert.True(server.BytesSent < zip.Length / 3, $"Downloaded {server.BytesSent} of {zip.Length} bytes.");
        await manager.RefreshFromDisk(checkHashes: true, Ct);
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
    }

    [Fact]
    public async Task ADamagedFileIsReplaced()
    {
        var (files, bytes) = MadeUpFiles();
        var zip = EngineZip(bytes);
        var server = new RangeServer(zip);
        var manager = Manager(Paths(), server, EnginePackage(zip), files);
        await manager.InstallEngineAsync(cancellationToken: Ct);
        var hook = GameCaptureFilePins.InstalledPath(manager.EngineRuntimeDirectory!, files[1]);
        await File.WriteAllBytesAsync(hook, Flip(bytes[files[1].Name]), Ct);
        server.Clear();

        Assert.True(await manager.EnsureGameCaptureFilesAsync(cancellationToken: Ct));

        Assert.Equal(bytes[files[1].Name], await File.ReadAllBytesAsync(hook, Ct));
        Assert.DoesNotContain(null, server.Ranges);
    }

    [Fact]
    public async Task WhenTheServerWontSendPartsTheWholePackageIsOnlyDownloadedIfAllowed()
    {
        var (files, bytes) = MadeUpFiles();
        var zip = EngineZip(bytes);
        var server = new RangeServer(zip);
        var (manager, paths) = await EngineWithoutGameCaptureAsync(server, zip, files);
        server.HonourRanges = false;
        server.Clear();

        Assert.False(await manager.EnsureGameCaptureFilesAsync(allowFullDownload: false, Ct));
        Assert.Equal(GameCaptureFilesState.Missing, GameCaptureFiles.Check(manager.EngineRuntimeDirectory!, files));
        Assert.NotNull(Assert.Single(server.Ranges));

        Assert.True(await manager.EnsureGameCaptureFilesAsync(allowFullDownload: true, Ct));
        Assert.Equal(GameCaptureFilesState.Ready, GameCaptureFiles.Check(manager.EngineRuntimeDirectory!, files));
        Assert.Equal(3, server.Ranges.Count);
        Assert.Null(server.Ranges[^1]);
        Assert.Empty(Directory.GetFiles(Path.Combine(paths.ToolsDir, "downloads"), "*.partial"));
    }

    [Fact]
    public async Task AWholePackageThatDoesntMatchItsFingerprintIsntUsed()
    {
        var (files, bytes) = MadeUpFiles();
        var zip = EngineZip(bytes);
        var server = new RangeServer(zip);
        var (manager, paths) = await EngineWithoutGameCaptureAsync(server, zip, files);
        server.HonourRanges = false;
        server.Bytes = EngineZip(bytes, fillerBytes: 2 * 1024 * 1024);

        Assert.False(await manager.EnsureGameCaptureFilesAsync(allowFullDownload: true, Ct));

        Assert.Equal(GameCaptureFilesState.Missing, GameCaptureFiles.Check(manager.EngineRuntimeDirectory!, files));
        Assert.Empty(Directory.GetFiles(Path.Combine(paths.ToolsDir, "downloads"), "*.partial"));
    }

    [Fact]
    public async Task WithoutTheEngineThereIsNothingToFetch()
    {
        var (files, bytes) = MadeUpFiles();
        var zip = EngineZip(bytes, fillerBytes: 1000);
        var server = new RangeServer(zip);
        var manager = Manager(Paths(), server, EnginePackage(zip), files);

        Assert.False(await manager.EnsureGameCaptureFilesAsync(allowFullDownload: true, Ct));
        Assert.Empty(server.Ranges);
    }

    [Fact]
    public async Task AnEngineFromBefore040StillChecksOutWithoutTheFiles()
    {
        var (files, bytes) = MadeUpFiles();
        var zip = EngineZip(bytes);
        var (manager, _) = await EngineWithoutGameCaptureAsync(new RangeServer(zip), zip, files);

        await manager.RefreshFromDisk(checkHashes: true, Ct);

        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.Equal(GameCaptureFilesState.Missing, GameCaptureFiles.Check(manager.EngineRuntimeDirectory!, files));
    }

    // --- Helpers ---------------------------------------------------------------------------------------------------

    /// <summary>An engine installed the way Stream Studio 0.3 left it: no game capture files.</summary>
    private async Task<(ToolsManager Manager, AppPaths Paths)> EngineWithoutGameCaptureAsync(RangeServer server, byte[] zip, IReadOnlyList<GameCaptureFile> files)
    {
        var paths = Paths();
        var manager = Manager(paths, server, EnginePackage(zip), files);
        await manager.InstallEngineAsync(cancellationToken: Ct);
        Assert.True(manager.Status.EngineState == ToolsState.Ready, manager.Status.EngineError + Environment.NewLine + _log.AllText);
        foreach (var file in files) File.Delete(GameCaptureFilePins.InstalledPath(manager.EngineRuntimeDirectory!, file));
        Directory.Delete(GameCaptureFilePins.StagingFolder(manager.EngineRuntimeDirectory!));
        return (manager, paths);
    }

    private AppPaths Paths()
    {
        var paths = AppPaths.ForRoot(Path.Combine(_root, "data-" + Guid.NewGuid().ToString("N")[..6]));
        paths.EnsureCreated();
        return paths;
    }

    private ToolsManager Manager(AppPaths paths, HttpMessageHandler handler, ToolPackage engine, IReadOnlyList<GameCaptureFile> files)
    {
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
        return new ToolsManager(paths, settings, new HttpClient(handler), TimeProvider.System, _log, new ToolManifest([engine]), new NoPrograms())
        {
            GameCaptureFileSet = files,
        };
    }

    /// <summary>Made-up stand-ins for the eight pinned files: the same names and places, random bytes.</summary>
    private static (IReadOnlyList<GameCaptureFile> Files, Dictionary<string, byte[]> Bytes) MadeUpFiles()
    {
        var random = new Random(11);
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var files = new List<GameCaptureFile>();
        foreach (var real in GameCaptureFilePins.Files)
        {
            var data = new byte[real.IsVulkanLayer ? 300 + random.Next(200) : 20_000 + random.Next(30_000)];
            random.NextBytes(data);
            bytes[real.Name] = data;
            files.Add(real with { Length = data.Length, Sha256 = Convert.ToHexString(SHA256.HashData(data)) });
        }

        return (files, bytes);
    }

    /// <summary>A miniature OBS zip: a big program first (so game capture's files are near the end, as in the real one), then the files.</summary>
    private static byte[] EngineZip(IReadOnlyDictionary<string, byte[]> gameCapture, int fillerBytes = 3 * 1024 * 1024)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "bin/64bit/obs.dll", RandomBytes(fillerBytes, seed: 7), CompressionLevel.NoCompression);
            Add(zip, "bin/64bit/libobs-d3d11.dll", "d3d"u8.ToArray());
            Add(zip, "obs-plugins/64bit/obs-browser.dll", "browser"u8.ToArray());
            Add(zip, "obs-plugins/64bit/libcef.dll", "cef"u8.ToArray());
            zip.CreateEntry("data/libobs/");
            Add(zip, "data/libobs/default.effect", "fx"u8.ToArray());
            zip.CreateEntry(GameCaptureFilePins.ZipFolder);
            Add(zip, GameCaptureFilePins.ZipFolder + "locale/en-US.ini", "en"u8.ToArray());
            Add(zip, GameCaptureFilePins.ZipFolder + "compatibility.json", "{}"u8.ToArray());
            foreach (var (name, data) in gameCapture)
            {
                Add(zip, GameCaptureFilePins.ZipFolder + name, data);
            }

            Add(zip, "data/obs-studio/license/gplv2.txt", "gpl"u8.ToArray());
        }

        return ms.ToArray();
    }

    private static void Add(ZipArchive zip, string name, byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var stream = zip.CreateEntry(name, level).Open();
        stream.Write(data);
    }

    private static ToolPackage EnginePackage(byte[] zip) => new ToolPackage(
        ToolManifest.EngineId, "OBS video engine", "9.9.9", Url, zip.Length, Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant(),
        [
            new ToolEntry("bin/64bit/obs.dll", Path.Combine("bin", "64bit", "obs.dll")),
            new ToolEntry("bin/64bit/libobs-d3d11.dll", Path.Combine("bin", "64bit", "libobs-d3d11.dll")),
            new ToolEntry("obs-plugins/64bit/obs-browser.dll", Path.Combine("obs-plugins", "64bit", "obs-browser.dll")),
            new ToolEntry("obs-plugins/64bit/libcef.dll", Path.Combine("obs-plugins", "64bit", "libcef.dll")),
            new ToolEntry("data/libobs/", Path.Combine("data", "libobs")),
            new ToolEntry(GameCaptureFilePins.ZipFolder, Path.Combine("data", "obs-plugins", "win-capture")),
            new ToolEntry("data/obs-studio/license/gplv2.txt", "LICENSE"),
        ],
        "GPL-2.0-or-later", "source", "home") with { KeepFolderFile = ToolManifest.KeepEngineDataFile };

    private static ZipArchive OpenZip(byte[] zip) => new(new MemoryStream(zip), ZipArchiveMode.Read);

    private static byte[] RandomBytes(int count, int seed)
    {
        var bytes = new byte[count];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static byte[] Flip(byte[] bytes)
    {
        var changed = (byte[])bytes.Clone();
        changed[^1] ^= 0xFF;
        return changed;
    }

    private static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>One file on a web server that sends parts of it when asked, like GitHub's release downloads.</summary>
    private sealed class RangeServer(byte[] bytes) : HttpMessageHandler
    {
        private readonly List<string?> _ranges = [];

        public byte[] Bytes { get; set; } = bytes;

        public bool HonourRanges { get; set; } = true;

        public HttpStatusCode Status { get; set; } = HttpStatusCode.PartialContent;

        /// <summary>Changes the Content-Range sent back (from, to, total length), like a broken proxy.</summary>
        public Func<long, long, long, (long From, long To, long Length)>? ChangeRange { get; set; }

        /// <summary>Each request's range ("from-to"), or null when it asked for the whole file.</summary>
        public IReadOnlyList<string?> Ranges { get { lock (_ranges) return [.. _ranges]; } }

        public long BytesSent { get; private set; }

        public void Clear()
        {
            lock (_ranges) _ranges.Clear();
            BytesSent = 0;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var range = request.Headers.Range?.Ranges.SingleOrDefault();
            lock (_ranges) _ranges.Add(range is null ? null : $"{range.From}-{range.To}");
            if (request.RequestUri!.ToString() != Url)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            if (range is null || !HonourRanges)
            {
                BytesSent += Bytes.Length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) });
            }

            var from = range.From!.Value;
            var to = Math.Min(range.To ?? Bytes.Length - 1, Bytes.Length - 1);
            var part = Bytes.AsSpan((int)from, (int)(to - from + 1)).ToArray();
            BytesSent += part.Length;
            var content = new ByteArrayContent(part);
            var (sentFrom, sentTo, sentLength) = ChangeRange?.Invoke(from, to, Bytes.Length) ?? (from, to, Bytes.Length);
            content.Headers.ContentRange = new ContentRangeHeaderValue(sentFrom, sentTo, sentLength);
            return Task.FromResult(new HttpResponseMessage(Status) { Content = content });
        }
    }

    private sealed class NoPrograms : IToolProcessRunner
    {
        public Task<ToolProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Nothing should be run while installing the engine.");
    }
}
