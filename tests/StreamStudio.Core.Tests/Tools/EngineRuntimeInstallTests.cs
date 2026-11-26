using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Tools;

/// <summary>The built-in video engine's OBS runtime: what's unpacked from the official zip, and how it's tracked.</summary>
public sealed class EngineRuntimeInstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-engine-tools-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void PinnedEnginePackageIsTheOfficialObs3222PortableZip()
    {
        var package = ToolManifest.CreateEnginePackage();

        Assert.Equal(ToolManifest.EngineId, package.Id);
        Assert.Equal("32.2.2", package.Version);
        Assert.Equal("https://github.com/obsproject/obs-studio/releases/download/32.2.2/OBS-Studio-32.2.2-Windows-x64.zip", package.Url);
        Assert.Equal(187851583, package.Length);
        Assert.Equal("4d6e40e3ab155f56b30de517380566a206d74b63cdf5ad49aa596924768f97e1", package.ZipSha256);
        Assert.Equal("GPL-2.0-or-later", package.LicenseName);
        Assert.Contains(ToolManifest.CreateDefault().Packages, p => p.Id == ToolManifest.EngineId);
    }

    [Fact]
    public void EnginePackageUnpacksOnlyTheAllowedModulesAndNoObsUi()
    {
        var package = ToolManifest.CreateEnginePackage();
        var zipNames = package.Entries.Select(e => e.ZipEntry).ToList();

        string[] allowed =
        [
            "image-source", "obs-browser", "obs-ffmpeg", "obs-filters", "obs-nvenc", "obs-outputs", "obs-text",
            "obs-transitions", "obs-x264", "text-freetype2", "win-capture", "win-dshow", "win-wasapi",
        ];
        Assert.Equal(allowed, ToolManifest.EngineModules);
        var moduleDlls = zipNames.Where(n => n.StartsWith("obs-plugins/64bit/", StringComparison.Ordinal) && n.EndsWith(".dll", StringComparison.Ordinal))
            .Select(n => n["obs-plugins/64bit/".Length..^4])
            .Except(["chrome_elf", "libcef", "libEGL", "libGLESv2"])
            .Order(StringComparer.Ordinal);
        Assert.Equal(allowed.Order(StringComparer.Ordinal), moduleDlls);

        string[] never = ["obs64.exe", "obs-websocket", "frontend-tools", "decklink", "aja", "obs-scripting", "obspython", "obslua", "obs-virtualcam", "graphics-hook", "inject-helper", "get-graphics-offsets"];
        foreach (var name in zipNames)
        {
            Assert.DoesNotContain(never, n => name.Contains(n, StringComparison.OrdinalIgnoreCase));
        }

        Assert.All(package.Entries.Where(e => e.IsFolder), e => Assert.StartsWith("data/", e.ZipEntry, StringComparison.Ordinal));
        Assert.Contains(package.Entries, e => e.ZipEntry == "data/obs-studio/license/gplv2.txt" && e.OutputName == "LICENSE");
        Assert.All(ToolManifest.EngineRequiredFiles, f => Assert.Contains(package.Entries, e => (!e.IsFolder && e.OutputName == f) || (e.IsFolder && f.StartsWith(e.OutputName + Path.DirectorySeparatorChar, StringComparison.Ordinal))));
        Assert.Equal(package.Entries.Count, package.Entries.Select(e => e.OutputName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData("default.effect", true)]
    [InlineData("locale/en-US.ini", true)]
    [InlineData("locale/de-DE.ini", false)]
    [InlineData("locale.ini", true)]
    [InlineData("graphics-hook64.dll", false)]
    [InlineData("get-graphics-offsets32.exe", false)]
    [InlineData("obs-vulkan64.json", false)]
    [InlineData("obs-virtualcam-module64.dll", false)]
    [InlineData("virtualcam-install.bat", false)]
    [InlineData("something.pdb", false)]
    [InlineData("effects/color.effect", true)]
    [InlineData("fonts/OpenSans-Regular.ttf", true)]
    public void EngineDataFilterKeepsEnglishTextAndNoPrograms(string relativePath, bool keep)
    {
        Assert.Equal(keep, ToolManifest.KeepEngineDataFile(relativePath));
    }

    [Fact]
    public async Task InstallsEngineRuntimeFromFoldersAndFiltersData()
    {
        var paths = Paths();
        var zip = EngineZip();
        var settings = Settings(paths, VideoEngineKind.BuiltIn);
        var manager = Manager(paths, settings, new ToolManifest([EnginePackage(zip)]), new UrlHandler(("https://example/obs", zip)));
        var progress = new List<ToolInstallProgress>();

        await manager.InstallEngineAsync(new SyncProgress<ToolInstallProgress>(progress.Add));

        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.Null(manager.Status.EngineError);
        Assert.Equal("9.9.9", manager.Status.EngineVersion);
        var dir = Path.Combine(paths.ToolsDir, "obs", "9.9.9");
        Assert.Equal(dir, manager.EngineRuntimeDirectory);
        Assert.Contains(progress, p => p.Stage.Contains("Downloading OBS video engine", StringComparison.Ordinal));

        Assert.True(File.Exists(Path.Combine(dir, "bin", "64bit", "obs.dll")));
        Assert.True(File.Exists(Path.Combine(dir, "data", "libobs", "default.effect")));
        Assert.True(File.Exists(Path.Combine(dir, "data", "libobs", "locale", "en-US.ini")));
        Assert.False(File.Exists(Path.Combine(dir, "data", "libobs", "locale", "de-DE.ini")));
        Assert.True(File.Exists(Path.Combine(dir, "data", "obs-plugins", "win-capture", "locale", "en-US.ini")));
        Assert.False(File.Exists(Path.Combine(dir, "data", "obs-plugins", "win-capture", "graphics-hook64.dll")));
        Assert.False(File.Exists(Path.Combine(dir, "data", "obs-plugins", "win-capture", "obs-vulkan64.json")));
        Assert.False(Directory.Exists(Path.Combine(dir, "data", "obs-plugins", "obs-websocket")));
        Assert.Equal("gpl", await File.ReadAllTextAsync(Path.Combine(dir, "LICENSE")));
        Assert.Contains(manager.Licenses, l => l.Name == "OBS video engine" && l.LicenseFilePath == Path.Combine(dir, "LICENSE"));

        // The relay's own status is untouched by the engine.
        Assert.Equal(ToolsState.NotInstalled, manager.Status.State);
        Assert.Null(manager.Status.Error);
    }

    [Fact]
    public async Task InstallAsyncAddsTheEngineOnlyWhenItIsTheChosenEngine()
    {
        var paths = Paths();
        var mediaZip = CreateZip(("mediamtx.exe", "fake"), ("LICENSE", "mit"));
        var ffmpegZip = CreateZip(("root/bin/ffmpeg.exe", "fake"), ("root/bin/ffprobe.exe", "probe"));
        var engineZip = EngineZip();
        var manifest = new ToolManifest([
            Package("mediamtx", "MediaMTX", "1.0.0", mediaZip, [new ToolEntry("mediamtx.exe", "mediamtx.exe"), new ToolEntry("LICENSE", "LICENSE")]),
            Package("ffmpeg", "FFmpeg", "2.0.0", ffmpegZip, [new ToolEntry("root/bin/ffmpeg.exe", "ffmpeg.exe"), new ToolEntry("root/bin/ffprobe.exe", "ffprobe.exe")]),
            EnginePackage(engineZip),
        ]);
        var handler = new UrlHandler(("https://example/mediamtx", mediaZip), ("https://example/ffmpeg", ffmpegZip), ("https://example/obs", engineZip));
        var settings = Settings(paths, engine: null);
        var manager = Manager(paths, settings, manifest, handler);

        await manager.InstallAsync();
        Assert.True(manager.IsReady, manager.Status.Error);
        Assert.Equal(ToolsState.NotInstalled, manager.Status.EngineState);
        Assert.Null(manager.EngineRuntimeDirectory);
        Assert.DoesNotContain("https://example/obs", handler.Requests);

        settings.Update(s => s.VideoEngine = VideoEngineKind.BuiltIn);
        var states = new List<ToolsState>();
        manager.Changed += (_, _) => states.Add(manager.Status.EngineState);
        await manager.InstallAsync();

        Assert.True(manager.IsReady, manager.Status.Error);
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.NotNull(manager.EngineRuntimeDirectory);
        Assert.Contains(ToolsState.Installing, states);
        Assert.Single(handler.Requests, r => r == "https://example/obs");
        Assert.Single(handler.Requests, r => r == "https://example/mediamtx");

        // Already installed and intact: nothing is downloaded again.
        await manager.InstallAsync();
        Assert.Single(handler.Requests, r => r == "https://example/obs");
    }

    [Fact]
    public async Task DamagedEngineIsReportedWithoutRehashingAtStartup()
    {
        var paths = Paths();
        var zip = EngineZip();
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([EnginePackage(zip)]), new UrlHandler(("https://example/obs", zip)));
        await manager.InstallEngineAsync();
        var dir = manager.EngineRuntimeDirectory!;

        // Same size, different bytes: the startup check (sizes only) still trusts it.
        await File.WriteAllTextAsync(Path.Combine(dir, "bin", "64bit", "obs.dll"), "OBS");
        await manager.RefreshFromDiskAsync(checkHashes: true);
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);

        // A file that shrank or vanished (e.g. removed by antivirus) is caught.
        File.Delete(Path.Combine(dir, "data", "libobs", "locale", "en-US.ini"));
        await manager.RefreshFromDiskAsync(checkHashes: true);
        Assert.Equal(ToolsState.Failed, manager.Status.EngineState);
        Assert.Contains("damaged", manager.Status.EngineError);
        Assert.Null(manager.EngineRuntimeDirectory);
        Assert.Null(manager.Status.Error);

        // Repair re-downloads it.
        await manager.InstallEngineAsync();
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.True(File.Exists(Path.Combine(dir, "data", "libobs", "locale", "en-US.ini")));
    }

    [Fact]
    public async Task RepairCatchesSameSizeChangesAndReplacesTheWholeFolder()
    {
        var paths = Paths();
        var zip = EngineZip();
        var handler = new UrlHandler(("https://example/obs", zip));
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([EnginePackage(zip)]), handler);
        await manager.InstallEngineAsync();
        var dir = manager.EngineRuntimeDirectory!;
        await File.WriteAllTextAsync(Path.Combine(dir, "bin", "64bit", "obs.dll"), "OBS");
        await File.WriteAllTextAsync(Path.Combine(dir, "bin", "64bit", "StreamStudio.Engine.exe"), "copied in by the app");

        await manager.InstallEngineAsync();

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.Equal("obs", await File.ReadAllTextAsync(Path.Combine(dir, "bin", "64bit", "obs.dll")));
        Assert.False(File.Exists(Path.Combine(dir, "bin", "64bit", "StreamStudio.Engine.exe")));
        Assert.Equal(["9.9.9"], Directory.GetDirectories(Path.Combine(paths.ToolsDir, "obs")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task ExtraFilesAddedNextToTheRuntimeDoNotCountAsDamage()
    {
        var paths = Paths();
        var zip = EngineZip();
        var handler = new UrlHandler(("https://example/obs", zip));
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([EnginePackage(zip)]), handler);
        await manager.InstallEngineAsync();
        var dir = manager.EngineRuntimeDirectory!;
        await File.WriteAllTextAsync(Path.Combine(dir, "bin", "64bit", "StreamStudio.Engine.exe"), "copied in by the app");

        await manager.RefreshFromDiskAsync(checkHashes: true);
        await manager.InstallEngineAsync();

        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.Single(handler.Requests);
        Assert.True(File.Exists(Path.Combine(dir, "bin", "64bit", "StreamStudio.Engine.exe")));
    }

    [Fact]
    public async Task OlderEngineVersionsAndLeftoversAreRemovedAfterInstalling()
    {
        var paths = Paths();
        var old = Path.Combine(paths.ToolsDir, "obs", "31.0.0", "bin", "64bit");
        Directory.CreateDirectory(old);
        await File.WriteAllTextAsync(Path.Combine(old, "obs.dll"), "old");
        Directory.CreateDirectory(Path.Combine(paths.ToolsDir, "obs", "9.9.9.tmp-abc"));
        var zip = EngineZip();
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([EnginePackage(zip)]), new UrlHandler(("https://example/obs", zip)));

        await manager.InstallEngineAsync();

        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.Equal(["9.9.9"], Directory.GetDirectories(Path.Combine(paths.ToolsDir, "obs")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task EngineInUseIsNotHalfReplaced()
    {
        var paths = Paths();
        var zip = EngineZip();
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([EnginePackage(zip)]), new UrlHandler(("https://example/obs", zip)));
        await manager.InstallEngineAsync();
        var dir = manager.EngineRuntimeDirectory!;
        var dll = Path.Combine(dir, "bin", "64bit", "obs.dll");
        await File.WriteAllTextAsync(dll, "OBS");

        // Like a running engine holding its DLLs open.
        await using (new FileStream(Path.Combine(dir, "bin", "64bit", "libobs-d3d11.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await manager.InstallEngineAsync();
        }

        Assert.Equal(ToolsState.Failed, manager.Status.EngineState);
        Assert.Contains("still running", manager.Status.EngineError);
        Assert.Equal("OBS", await File.ReadAllTextAsync(dll));
        Assert.True(File.Exists(Path.Combine(dir, "installed.json")));
        Assert.Equal(["9.9.9"], Directory.GetDirectories(Path.Combine(paths.ToolsDir, "obs")).Select(Path.GetFileName));
        Assert.Empty(Directory.GetFiles(Path.Combine(paths.ToolsDir, "downloads")));

        // Once it's stopped, Repair goes through.
        await manager.InstallEngineAsync();
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.Equal("obs", await File.ReadAllTextAsync(dll));
    }

    [Fact]
    public async Task RunningRelayToolIsNotReplaced()
    {
        var paths = Paths();
        var mediaZip = CreateZip(("mediamtx.exe", "fake"), ("LICENSE", "mit"));
        var media = Package("mediamtx", "MediaMTX", "1.0.0", mediaZip, [new ToolEntry("mediamtx.exe", "mediamtx.exe"), new ToolEntry("LICENSE", "LICENSE")]);
        var manager = Manager(paths, Settings(paths, engine: null), new ToolManifest([media]), new UrlHandler(("https://example/mediamtx", mediaZip)));
        await manager.InstallAsync();
        var exe = Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "mediamtx.exe");
        await File.WriteAllTextAsync(exe, "FAKE");

        await using (new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await manager.InstallAsync();
        }

        Assert.Equal(ToolsState.Failed, manager.Status.State);
        Assert.Equal("Stop the stream first, then click Repair.", manager.Status.Error);
        Assert.True(File.Exists(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "LICENSE")));
    }

    [Fact]
    public async Task MissingRequiredFilesFailInPlainWords()
    {
        var paths = Paths();
        var zip = CreateZip(("bin/64bit/obs.dll", "obs"), ("data/libobs/default.effect", "fx"), ("data/obs-studio/license/gplv2.txt", "gpl"));
        var package = Package(ToolManifest.EngineId, "OBS video engine", "9.9.9", zip,
            [new ToolEntry("bin/64bit/obs.dll", Path.Combine("bin", "64bit", "obs.dll")), new ToolEntry("data/libobs/", Path.Combine("data", "libobs")), new ToolEntry("data/obs-studio/license/gplv2.txt", "LICENSE")]);
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([package]), new UrlHandler(("https://example/obs", zip)));

        await manager.InstallEngineAsync();

        Assert.Equal(ToolsState.Failed, manager.Status.EngineState);
        Assert.Contains("some of its files are missing", manager.Status.EngineError);
        Assert.Null(manager.EngineRuntimeDirectory);
        Assert.False(Directory.Exists(Path.Combine(paths.ToolsDir, "obs", "9.9.9")));
    }

    [Fact]
    public async Task EmptyFolderEntryFails()
    {
        var paths = Paths();
        var zip = EngineZip();
        var good = EnginePackage(zip);
        var package = good with { Entries = [.. good.Entries, new ToolEntry("data/obs-plugins/not-there/", Path.Combine("data", "obs-plugins", "not-there"))] };
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([package]), new UrlHandler(("https://example/obs", zip)));

        await manager.InstallEngineAsync();

        Assert.Equal(ToolsState.Failed, manager.Status.EngineState);
        Assert.Contains("did not contain", manager.Status.EngineError);
    }

    [Fact]
    public async Task FolderEntriesCannotEscapeTheInstallFolder()
    {
        var paths = Paths();
        var zip = CreateZip(
            ("bin/64bit/obs.dll", "obs"), ("bin/64bit/libobs-d3d11.dll", "d3d"), ("obs-plugins/64bit/obs-browser.dll", "b"), ("obs-plugins/64bit/libcef.dll", "c"),
            ("data/libobs/default.effect", "fx"), ("data/libobs/../../../../escaped.txt", "evil"));
        var package = Package(ToolManifest.EngineId, "OBS video engine", "9.9.9", zip,
        [
            new ToolEntry("bin/64bit/obs.dll", Path.Combine("bin", "64bit", "obs.dll")),
            new ToolEntry("bin/64bit/libobs-d3d11.dll", Path.Combine("bin", "64bit", "libobs-d3d11.dll")),
            new ToolEntry("obs-plugins/64bit/obs-browser.dll", Path.Combine("obs-plugins", "64bit", "obs-browser.dll")),
            new ToolEntry("obs-plugins/64bit/libcef.dll", Path.Combine("obs-plugins", "64bit", "libcef.dll")),
            new ToolEntry("data/libobs/", Path.Combine("data", "libobs")),
        ]);
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([package]), new UrlHandler(("https://example/obs", zip)));

        await manager.InstallEngineAsync();

        Assert.Equal(ToolsState.Failed, manager.Status.EngineState);
        Assert.Empty(Directory.GetFiles(_root, "escaped.txt", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(paths.ToolsDir)!, "escaped.txt")));
    }

    [Fact]
    public async Task ImportingTheEngineZipLeavesTheRelayStatusAlone()
    {
        var paths = Paths();
        var zip = EngineZip();
        var manager = Manager(paths, Settings(paths, engine: null), new ToolManifest([EnginePackage(zip)]), new UrlHandler());
        var file = Path.Combine(_root, "OBS-Studio-test.zip");
        await File.WriteAllBytesAsync(file, zip);

        await manager.ImportZipAsync(file);

        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.NotNull(manager.EngineRuntimeDirectory);
        Assert.Equal(ToolsState.NotInstalled, manager.Status.State);
        Assert.Null(manager.Status.Error);
    }

    [Fact]
    public async Task UnknownZipMentionsTheEngineZipWhenTheEngineIsPinned()
    {
        var paths = Paths();
        var manager = Manager(paths, Settings(paths, engine: null), new ToolManifest([EnginePackage(EngineZip())]), new UrlHandler());
        var file = Path.Combine(_root, "random.zip");
        await File.WriteAllBytesAsync(file, CreateZip(("x.txt", "x")));

        await manager.ImportZipAsync(file);

        Assert.Equal(ToolsState.Failed, manager.Status.State);
        Assert.Contains("OBS-Studio-32.2.2-Windows-x64.zip", manager.Status.Error);
    }

    [Fact]
    public async Task EngineDownloadFailureIsFriendlyAndKeepsTheRelayReady()
    {
        var paths = Paths();
        var mediaZip = CreateZip(("mediamtx.exe", "fake"));
        var ffmpegZip = CreateZip(("ffmpeg.exe", "fake"), ("ffprobe.exe", "probe"));
        var manifest = new ToolManifest([
            Package("mediamtx", "MediaMTX", "1.0.0", mediaZip, [new ToolEntry("mediamtx.exe", "mediamtx.exe")]),
            Package("ffmpeg", "FFmpeg", "2.0.0", ffmpegZip, [new ToolEntry("ffmpeg.exe", "ffmpeg.exe"), new ToolEntry("ffprobe.exe", "ffprobe.exe")]),
            EnginePackage(EngineZip()),
        ]);
        var handler = new UrlHandler(("https://example/mediamtx", mediaZip), ("https://example/ffmpeg", ffmpegZip));
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), manifest, handler);

        await manager.InstallAsync();

        Assert.True(manager.IsReady, manager.Status.Error);
        Assert.Equal(ToolsState.Ready, manager.Status.State);
        Assert.Equal(ToolsState.Failed, manager.Status.EngineState);
        Assert.Contains("check your internet connection", manager.Status.EngineError);
        Assert.False(Directory.Exists(Path.Combine(paths.ToolsDir, "obs", "9.9.9")));
    }

    [Fact]
    public async Task CancellingTheEngineDownloadLeavesNothingHalfInstalled()
    {
        var paths = Paths();
        var zip = EngineZip();
        using var cts = new CancellationTokenSource();
        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([EnginePackage(zip)]), new UrlHandler(("https://example/obs", zip)));
        var progress = new SyncProgress<ToolInstallProgress>(p =>
        {
            if (p.Stage.StartsWith("Downloading", StringComparison.Ordinal) && p.BytesDone > 0) cts.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.InstallEngineAsync(progress, cts.Token));

        Assert.Equal(ToolsState.NotInstalled, manager.Status.EngineState);
        Assert.Null(manager.EngineRuntimeDirectory);
        Assert.False(Directory.Exists(Path.Combine(paths.ToolsDir, "obs", "9.9.9")));
        Assert.Empty(Directory.GetFiles(Path.Combine(paths.ToolsDir, "downloads")));
    }

    [Fact]
    public async Task InstallsMadeBeforeSizesWereRecordedStillLoad()
    {
        var paths = Paths();
        var zip = EngineZip();
        var package = EnginePackage(zip);
        var dir = Path.Combine(paths.ToolsDir, "obs", "9.9.9");
        foreach (var entry in package.Entries.Where(e => !e.IsFolder))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, entry.OutputName))!);
            await File.WriteAllTextAsync(Path.Combine(dir, entry.OutputName), "x");
        }

        foreach (var entry in package.Entries.Where(e => e.IsFolder)) Directory.CreateDirectory(Path.Combine(dir, entry.OutputName));
        await File.WriteAllTextAsync(Path.Combine(dir, "installed.json"), $$"""{"version":"9.9.9","zipSha256":"{{package.ZipSha256}}","files":{},"installedAt":"2026-01-01T00:00:00+00:00"}""");

        var manager = Manager(paths, Settings(paths, VideoEngineKind.BuiltIn), new ToolManifest([package]), new UrlHandler());
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        await manager.RefreshFromDiskAsync(checkHashes: true);
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.Equal(dir, manager.EngineRuntimeDirectory);
    }

    private AppPaths Paths()
    {
        var paths = AppPaths.ForRoot(_root);
        paths.EnsureCreated();
        Directory.CreateDirectory(_root);
        return paths;
    }

    private static SettingsService Settings(AppPaths paths, VideoEngineKind? engine)
    {
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        settings.Update(s => s.VideoEngine = engine);
        return settings;
    }

    private static ToolsManager Manager(AppPaths paths, ISettingsService settings, ToolManifest manifest, HttpMessageHandler handler) =>
        new(paths, settings, new HttpClient(handler), TimeProvider.System, NullLogger<ToolsManager>.Instance, manifest, new FakeRunner());

    /// <summary>A miniature OBS zip laid out like the real one (forward slashes, folders, extra locales, game-capture hooks, UI plugins).</summary>
    private static byte[] EngineZip() => CreateZip(
        ("bin/64bit/obs64.exe", "the OBS app"),
        ("bin/64bit/obs.dll", "obs"),
        ("bin/64bit/libobs-d3d11.dll", "d3d"),
        ("obs-plugins/64bit/obs-browser.dll", "browser"),
        ("obs-plugins/64bit/libcef.dll", "cef"),
        ("obs-plugins/64bit/win-capture.dll", "capture"),
        ("obs-plugins/64bit/obs-websocket.dll", "websocket"),
        ("data/libobs/", ""),
        ("data/libobs/default.effect", "fx"),
        ("data/libobs/locale/en-US.ini", "en"),
        ("data/libobs/locale/de-DE.ini", "de"),
        ("data/obs-plugins/win-capture/graphics-hook64.dll", "hook"),
        ("data/obs-plugins/win-capture/obs-vulkan64.json", "vulkan"),
        ("data/obs-plugins/win-capture/compatibility.json", "{}"),
        ("data/obs-plugins/win-capture/locale/en-US.ini", "en"),
        ("data/obs-plugins/obs-websocket/locale/en-US.ini", "en"),
        ("data/obs-studio/license/gplv2.txt", "gpl"));

    private static ToolPackage EnginePackage(byte[] zip) => Package(ToolManifest.EngineId, "OBS video engine", "9.9.9", zip,
    [
        new ToolEntry("bin/64bit/obs.dll", Path.Combine("bin", "64bit", "obs.dll")),
        new ToolEntry("bin/64bit/libobs-d3d11.dll", Path.Combine("bin", "64bit", "libobs-d3d11.dll")),
        new ToolEntry("obs-plugins/64bit/obs-browser.dll", Path.Combine("obs-plugins", "64bit", "obs-browser.dll")),
        new ToolEntry("obs-plugins/64bit/libcef.dll", Path.Combine("obs-plugins", "64bit", "libcef.dll")),
        new ToolEntry("obs-plugins/64bit/win-capture.dll", Path.Combine("obs-plugins", "64bit", "win-capture.dll")),
        new ToolEntry("data/libobs/", Path.Combine("data", "libobs")),
        new ToolEntry("data/obs-plugins/win-capture/", Path.Combine("data", "obs-plugins", "win-capture")),
        new ToolEntry("data/obs-studio/license/gplv2.txt", "LICENSE"),
    ]) with { KeepFolderFile = ToolManifest.KeepEngineDataFile };

    private static ToolPackage Package(string id, string name, string version, byte[] zip, IReadOnlyList<ToolEntry> entries) =>
        new(id, name, version, "https://example/" + id, zip.Length, Sha(zip), entries, "GPL-2.0-or-later", "source", "home");

    private static byte[] CreateZip(params (string Name, string Text)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                var entry = zip.CreateEntry(name);
                if (name.EndsWith('/')) continue;
                using var writer = new StreamWriter(entry.Open());
                writer.Write(text);
            }
        }

        return ms.ToArray();
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>Serves each URL's bytes; anything else is a 404 (like a failed download).</summary>
    private sealed class UrlHandler(params (string Url, byte[] Bytes)[] payloads) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            lock (Requests) Requests.Add(url);
            foreach (var (u, bytes) in payloads)
            {
                if (u == url) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new SlowContent(bytes) });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>Streams in small pieces so progress (and cancelling mid-download) happens like a real download.</summary>
    private sealed class SlowContent(byte[] bytes) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            for (var i = 0; i < bytes.Length; i += 256)
            {
                await stream.WriteAsync(bytes.AsMemory(i, Math.Min(256, bytes.Length - i)));
            }
        }

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new ChunkedStream(bytes));

        protected override bool TryComputeLength(out long length)
        {
            length = bytes.Length;
            return true;
        }
    }

    private sealed class ChunkedStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 256));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 256)]);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => base.ReadAsync(buffer, offset, Math.Min(count, 256), cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length, 256)], cancellationToken);
    }

    private sealed class FakeRunner : IToolRunner
    {
        public Task<ToolRunResult> RunAsync(ToolRun run, CancellationToken cancellationToken)
        {
            if (run.Program.Contains(Path.DirectorySeparatorChar + "obs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The engine runtime must not be started while installing.");
            }

            if (Path.GetFileName(run.Program).Equals("mediamtx.exe", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(new ToolRunResult(0, "v1.0.0", ""));
            if (run.Arguments.Contains("-protocols")) return Task.FromResult(new ToolRunResult(0, "rtmp\nrtmps", ""));
            if (run.Arguments.Contains("-encoders")) return Task.FromResult(new ToolRunResult(0, "libx264", ""));
            return Task.FromResult(new ToolRunResult(0, "ffmpeg version 2.0.0", ""));
        }
    }
}
