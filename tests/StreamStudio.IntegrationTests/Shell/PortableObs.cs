using System.IO.Compression;

namespace StreamStudio.IntegrationTests.Shell;

/// <summary>
/// Small portable OBS copies for the quit tests, unpacked from the official zip into the test's own folder. They keep
/// their settings next to themselves, so her own OBS settings are never read or written. Only the plugins a plain
/// scene needs are copied: no capture, cameras, microphones, browser, websocket or graphics-card encoders.
/// </summary>
internal static class PortableObs
{
    public const string Arguments = "--portable --multi --disable-updater --disable-shutdown-check";
    public const string ExecutableRelative = @"bin\64bit\obs64.exe";

    /// <summary>What the Streamlabs stand-ins run: an FFmpeg copy that does nothing, slowly, until it's ended.</summary>
    public const string DecoyArguments = "-hide_banner -loglevel error -nostdin -re -f lavfi -i nullsrc=s=16x16:r=1 -f null -";

    private const string ExecutableEntry = "bin/64bit/obs64.exe";
    private static readonly string[] Plugins = ["obs-outputs", "obs-ffmpeg", "obs-x264", "rtmp-services", "obs-transitions", "image-source", "obs-text", "obs-filters"];

    private const string GlobalIni =
        "[General]\r\nFirstRun=true\r\nLastVersion=537001986\r\nEnableAutoUpdates=false\r\n[Basic]\r\nProfile=Untitled\r\nProfileDir=Untitled\r\nSceneCollection=Untitled\r\nSceneCollectionFile=Untitled\r\n";

    private const string ProfileIni =
        "[General]\r\nName=Untitled\r\n\r\n[Video]\r\nBaseCX=640\r\nBaseCY=360\r\nOutputCX=640\r\nOutputCY=360\r\nFPSType=1\r\nFPSInt=10\r\n";

    /// <summary>Unpacks a portable OBS into <paramref name="folder"/> and returns its obs64.exe.</summary>
    public static string Create(string zipPath, string folder)
    {
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            var marker = zip.Entries.Select(e => e.FullName.Replace('\\', '/')).FirstOrDefault(n => n.EndsWith(ExecutableEntry, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("The OBS zip has no bin/64bit/obs64.exe.");
            var prefix = marker[..^ExecutableEntry.Length];
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var relative = name[prefix.Length..];
                if (relative.Length == 0 || relative.EndsWith('/') || !Wanted(relative)) continue;
                var target = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"The OBS zip has an unsafe path: {entry.FullName}");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
        }

        File.WriteAllText(Path.Combine(root, "portable_mode.txt"), string.Empty);
        var config = Path.Combine(root, "config", "obs-studio");
        Directory.CreateDirectory(Path.Combine(config, "basic", "profiles", "Untitled"));
        File.WriteAllText(Path.Combine(config, "global.ini"), GlobalIni);
        File.WriteAllText(Path.Combine(config, "user.ini"), GlobalIni);
        File.WriteAllText(Path.Combine(config, "basic", "profiles", "Untitled", "basic.ini"), ProfileIni);
        var exe = Path.Combine(root, ExecutableRelative);
        if (!File.Exists(exe)) throw new InvalidDataException("obs64.exe wasn't unpacked.");
        return exe;
    }

    /// <summary>The newest OBS log of a portable copy, or null before OBS wrote one.</summary>
    public static string? NewestLog(string folder)
    {
        var logs = new DirectoryInfo(Path.Combine(folder, "config", "obs-studio", "logs"));
        if (!logs.Exists) return null;
        var newest = logs.GetFiles("*.txt").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (newest is null) return null;
        using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Stand-ins for Streamlabs Desktop's obs64.exe and obs-browser-page.exe: same file names as OBS's own, at
    /// Streamlabs' folder layout under <paramref name="root"/>. Stream Studio must never touch them.
    /// </summary>
    public static (string Obs, string BrowserPage) CreateStreamlabsDecoys(string ffmpegPath, string root)
    {
        var folder = Path.Combine(root, "slobs", "resources", "app.asar.unpacked", "node_modules", "obs-studio-node");
        Directory.CreateDirectory(folder);
        var obs = Path.Combine(folder, "obs64.exe");
        var page = Path.Combine(folder, "obs-browser-page.exe");
        File.Copy(ffmpegPath, obs, overwrite: true);
        File.Copy(ffmpegPath, page, overwrite: true);
        return (obs, page);
    }

    private static bool Wanted(string relative)
    {
        if (relative.StartsWith("bin/64bit/", StringComparison.OrdinalIgnoreCase))
        {
            // The encoder checks (amf, nvenc, qsv) would probe the graphics card.
            return !relative.EndsWith("-test.exe", StringComparison.OrdinalIgnoreCase);
        }

        if (relative.StartsWith("data/libobs/", StringComparison.OrdinalIgnoreCase) || relative.StartsWith("data/obs-studio/", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var plugin in Plugins)
        {
            if (relative.StartsWith($"data/obs-plugins/{plugin}/", StringComparison.OrdinalIgnoreCase)) return true;
            if (relative.StartsWith("obs-plugins/64bit/", StringComparison.OrdinalIgnoreCase)
                && Path.GetFileNameWithoutExtension(relative["obs-plugins/64bit/".Length..]).Equals(plugin, StringComparison.OrdinalIgnoreCase)
                && !relative["obs-plugins/64bit/".Length..].Contains('/'))
            {
                return true;
            }
        }

        return false;
    }
}
