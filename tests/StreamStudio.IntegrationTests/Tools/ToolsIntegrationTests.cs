using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;
using StreamStudio.Engine.Contracts.GameCapture;

namespace StreamStudio.IntegrationTests.Tools;

public sealed class ToolsIntegrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-tools-int-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public async Task OfficialResearchZipsImportAndVersionCheck()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run tool integration tests.");
        var mediamtxZip = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_MEDIAMTX_ZIP");
        var ffmpegZip = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_FFMPEG_ZIP");
        Assert.SkipUnless(File.Exists(mediamtxZip), "Set STREAMSTUDIO_TEST_MEDIAMTX_ZIP to the research MediaMTX zip.");
        Assert.SkipUnless(File.Exists(ffmpegZip), "Set STREAMSTUDIO_TEST_FFMPEG_ZIP to the research FFmpeg zip.");

        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        var manager = new ToolsManager(paths, settings, new HttpClient(), TimeProvider.System, NullLogger<ToolsManager>.Instance);
        await manager.ImportZipAsync(mediamtxZip);
        await manager.ImportZipAsync(ffmpegZip);
        Assert.True(manager.IsReady, manager.Status.Error);
        Assert.Equal(ToolsState.Ready, manager.Status.State);
        Assert.NotNull(manager.MediaMtxPath);
        Assert.NotNull(manager.FfmpegPath);
        Assert.NotNull(manager.FfprobePath);
    }

    [Fact]
    public async Task ResearchFfmpegCanBeUsedAsCustomFfmpeg()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run tool integration tests.");
        var ffmpegExe = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_CUSTOM_FFMPEG")
            ?? Path.Combine(Path.GetDirectoryName(Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_FFMPEG_ZIP") ?? string.Empty) ?? string.Empty, "ffmpeg.exe");
        Assert.SkipUnless(File.Exists(ffmpegExe), "Set STREAMSTUDIO_TEST_CUSTOM_FFMPEG to the research ffmpeg.exe.");

        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        var manager = new ToolsManager(paths, settings, new HttpClient(), TimeProvider.System, NullLogger<ToolsManager>.Instance);
        var check = await manager.SetCustomFfmpegAsync(ffmpegExe);
        Assert.True(check.Ok, string.Join("; ", check.Problems));
        Assert.Equal(ffmpegExe, manager.FfmpegPath);
    }

    /// <summary>
    /// Unpacks the real OBS 32.2.2 portable zip: only libobs, its renderer, the 13 allowed modules, the browser source's
    /// Chromium and English text (157 files), with no OBS app, UI plugins, game-capture hooks or virtual camera.
    /// </summary>
    [Fact]
    public async Task OfficialObsZipUnpacksOnlyTheEngineRuntime()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run tool integration tests.");
        var obsZip = Environment.GetEnvironmentVariable("STREAMSTUDIO_TEST_OBS_ZIP");
        Assert.SkipUnless(File.Exists(obsZip), "Set STREAMSTUDIO_TEST_OBS_ZIP to OBS-Studio-32.2.2-Windows-x64.zip.");

        var paths = AppPaths.ForRoot(_root); paths.EnsureCreated();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        var manager = new ToolsManager(paths, settings, new HttpClient(), TimeProvider.System, NullLogger<ToolsManager>.Instance);
        await manager.ImportZipAsync(obsZip);

        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
        Assert.Null(manager.Status.EngineError);
        Assert.Equal("32.2.2", manager.Status.EngineVersion);
        var dir = manager.EngineRuntimeDirectory;
        Assert.NotNull(dir);
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)).ToList();

        // Game capture's pinned hooks and helpers go in after the engine, outside installed.json.
        var gameCapture = GameCaptureFilePins.Files.Select(f => Path.GetRelativePath(dir, GameCaptureFilePins.InstalledPath(dir, f))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(GameCaptureFilePins.Files, f => Assert.True(GameCaptureFilePins.Matches(GameCaptureFilePins.InstalledPath(dir, f), f), f.Name));
        Assert.DoesNotContain(files, f => f.StartsWith("data", StringComparison.Ordinal) && f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && f.Contains("vulkan", StringComparison.OrdinalIgnoreCase));
        files = files.Where(f => !gameCapture.Contains(f)).ToList();

        Assert.Equal(157, files.Count(f => f != "installed.json"));
        Assert.True(File.Exists(Path.Combine(dir, "bin", "64bit", "obs.dll")));
        Assert.True(File.Exists(Path.Combine(dir, "bin", "64bit", "obs-ffmpeg-mux.exe")));
        Assert.True(File.Exists(Path.Combine(dir, "obs-plugins", "64bit", "locales", "en-US.pak")));
        Assert.True(File.Exists(Path.Combine(dir, "data", "obs-plugins", "obs-browser", "locale", "en-US.ini")));
        Assert.True(File.Exists(Path.Combine(dir, "LICENSE")));
        Assert.DoesNotContain(files, f => f.EndsWith("obs64.exe", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(files, f => f.Contains("websocket", StringComparison.OrdinalIgnoreCase) || f.Contains("frontend-tools", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(files, f => f.Contains("graphics-hook", StringComparison.OrdinalIgnoreCase) || f.Contains("virtualcam", StringComparison.OrdinalIgnoreCase) || f.Contains("vulkan", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(files, f => f.StartsWith("data", StringComparison.Ordinal) && (f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(files, f => f.Contains($"locale{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.EndsWith("en-US.ini", StringComparison.Ordinal));

        // Startup re-check doesn't re-hash the ~330 MB, and still reports it ready.
        await manager.RefreshFromDiskAsync(checkHashes: true);
        Assert.Equal(ToolsState.Ready, manager.Status.EngineState);
    }
}
