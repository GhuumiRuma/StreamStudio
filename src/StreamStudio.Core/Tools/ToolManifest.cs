namespace StreamStudio.Core.Tools;

internal sealed class ToolManifest
{
    /// <summary>The built-in video engine's runtime: the official OBS Studio portable zip.</summary>
    public const string EngineId = "obs";

    /// <summary>What the engine can't start without (also checked by the engine itself).</summary>
    public static readonly IReadOnlyList<string> EngineRequiredFiles =
    [
        Path.Combine("bin", "64bit", "obs.dll"),
        Path.Combine("bin", "64bit", "libobs-d3d11.dll"),
        Path.Combine("data", "libobs", "default.effect"),
        Path.Combine("obs-plugins", "64bit", "obs-browser.dll"),
        Path.Combine("obs-plugins", "64bit", "libcef.dll"),
    ];

    /// <summary>The OBS modules the engine loads, one by one (never OBS's UI plugins, obs-websocket or scripting).</summary>
    public static readonly IReadOnlyList<string> EngineModules =
    [
        "image-source", "obs-browser", "obs-ffmpeg", "obs-filters", "obs-nvenc", "obs-outputs", "obs-text",
        "obs-transitions", "obs-x264", "text-freetype2", "win-capture", "win-dshow", "win-wasapi",
    ];

    public ToolManifest(IReadOnlyList<ToolPackage> packages) => Packages = packages;
    public IReadOnlyList<ToolPackage> Packages { get; }
    public static ToolManifest CreateDefault() => new([
        new ToolPackage("mediamtx", "MediaMTX", "1.21.1", "https://github.com/bluenviron/mediamtx/releases/download/v1.21.1/mediamtx_v1.21.1_windows_amd64.zip", 27753692, "faa97974861eb75a68b5aa326c78e7e7a6f670b5ef191bace78e715130381f23", [new("mediamtx.exe", "mediamtx.exe"), new("LICENSE", "LICENSE")], "MIT", "https://github.com/bluenviron/mediamtx/tree/v1.21.1", "https://github.com/bluenviron/mediamtx"),
        new ToolPackage("ffmpeg", "FFmpeg", "9.0.2", "https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/ffmpeg-9.0.2-essentials_build.zip", 114768076, "60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba", [new("ffmpeg-9.0.2-essentials_build/bin/ffmpeg.exe", "ffmpeg.exe"), new("ffmpeg-9.0.2-essentials_build/bin/ffprobe.exe", "ffprobe.exe"), new("ffmpeg-9.0.2-essentials_build/LICENSE", "LICENSE"), new("ffmpeg-9.0.2-essentials_build/README.txt", "README.txt")], "GPL-3.0-or-later", "https://ffmpeg.org/download.html#releases", "https://www.gyan.dev/ffmpeg/builds/"),
        CreateEnginePackage(),
    ]);

    /// <summary>
    /// OBS Studio 32.2.2's portable zip, of which only libobs, its renderer, the allowed modules and the browser
    /// source's Chromium are unpacked (about 330 MB of the 1.2 GB). OBS's own program, its UI plugins, obs-websocket,
    /// scripting and the virtual camera driver are left out. Game capture's signed hook files are added separately
    /// once their pinned fingerprints match (<see cref="GameCaptureFiles"/>), and the engine only lets them reach the
    /// folder it shares with the owner's own OBS the way OBS itself would (the engine's GameCaptureHooks).
    /// </summary>
    internal static ToolPackage CreateEnginePackage()
    {
        string[] engineBinaries =
        [
            "avcodec-62.dll", "avdevice-62.dll", "avfilter-11.dll", "avformat-62.dll", "avutil-60.dll", "libcurl.dll",
            "libobs-d3d11.dll", "libobs-winrt.dll", "librist.dll", "libx264-164.dll", "obs-amf-test.exe",
            "obs-ffmpeg-mux.exe", "obs-frontend-api.dll", "obs-nvenc-test.exe", "obs.dll", "Qt6Core.dll", "Qt6Gui.dll",
            "Qt6Widgets.dll", "srt.dll", "swresample-6.dll", "swscale-9.dll", "w32-pthreads.dll", "zlib.dll",
        ];
        string[] browserFiles =
        [
            "chrome_100_percent.pak", "chrome_200_percent.pak", "chrome_elf.dll", "icudtl.dat", "libcef.dll", "libEGL.dll",
            "libGLESv2.dll", "locales/en-US.pak", "obs-browser-page.exe", "resources.pak", "v8_context_snapshot.bin",
        ];

        var entries = new List<ToolEntry>();
        entries.AddRange(engineBinaries.Select(f => new ToolEntry("bin/64bit/" + f, Path.Combine("bin", "64bit", f))));
        entries.AddRange(EngineModules.Select(m => new ToolEntry($"obs-plugins/64bit/{m}.dll", Path.Combine("obs-plugins", "64bit", m + ".dll"))));
        entries.AddRange(browserFiles.Select(f => new ToolEntry("obs-plugins/64bit/" + f, Path.Combine("obs-plugins", "64bit", f.Replace('/', Path.DirectorySeparatorChar)))));
        entries.Add(new ToolEntry("data/libobs/", Path.Combine("data", "libobs")));
        entries.AddRange(EngineModules.Select(m => new ToolEntry($"data/obs-plugins/{m}/", Path.Combine("data", "obs-plugins", m))));
        entries.Add(new ToolEntry("data/obs-studio/license/gplv2.txt", "LICENSE"));

        return new ToolPackage(EngineId, "OBS video engine", "32.2.2",
            "https://github.com/obsproject/obs-studio/releases/download/32.2.2/OBS-Studio-32.2.2-Windows-x64.zip",
            187851583, "4d6e40e3ab155f56b30de517380566a206d74b63cdf5ad49aa596924768f97e1", entries,
            "GPL-2.0-or-later", "https://github.com/obsproject/obs-studio/tree/32.2.2", "https://obsproject.com",
            KeepEngineDataFile);
    }

    /// <summary>
    /// Data folders: only the English text (the engine runs in English) and no programs. Game capture's programs,
    /// hooks and Vulkan layer descriptions are left to <see cref="GameCaptureFiles"/>, which checks each one against
    /// its pin; the virtual camera driver is never unpacked.
    /// </summary>
    internal static bool KeepEngineDataFile(string relativePath)
    {
        var parts = relativePath.Split('/');
        if (parts.Length >= 2 && parts[^2] == "locale")
        {
            return parts[^1] == "en-US.ini";
        }

        var extension = Path.GetExtension(relativePath);
        if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pdb", StringComparison.OrdinalIgnoreCase) || extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !parts[^1].StartsWith("obs-vulkan", StringComparison.OrdinalIgnoreCase);
    }
}
