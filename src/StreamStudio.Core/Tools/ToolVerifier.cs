using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tools;

/// <summary>Looks at what is on disk: where each tool lives, whether it is whole, whether it starts, and whether a custom FFmpeg can be used.</summary>
internal sealed class ToolVerifier(AppPaths paths, ISettingsService settings, IToolRunner runner)
{
    private readonly AppPaths _paths = paths;
    private readonly ISettingsService _settings = settings;
    private readonly IToolRunner _runner = runner;

    internal CustomFfmpegCheck QuickCustomCheck()
    {
        var custom = _settings.Current.Tools.CustomFfmpegPath;
        if (string.IsNullOrWhiteSpace(custom)) return new CustomFfmpegCheck(false, null, []);
        return File.Exists(custom)
            ? new CustomFfmpegCheck(true, null, [])
            : new CustomFfmpegCheck(false, null, ["The custom FFmpeg path no longer exists. Stream Studio will use the downloaded copy instead."]);
    }

    internal static string InUseMessage(ToolPackage package) => package.Id == ToolManifest.EngineId
        ? "The video engine is still running, so it couldn't be replaced. Restart Stream Studio, then click Repair."
        : "Stop the stream first, then click Repair.";

    /// <summary>
    /// Windows lets a folder be renamed or partly deleted while programs run from it, so replacing it then would pull
    /// files out from under MediaMTX, FFmpeg or the engine. A running program or loaded DLL can't be opened exclusively.
    /// </summary>
    internal void ThrowIfInUse(ToolPackage package)
    {
        var dir = GetInstallDir(package);
        if (!Directory.Exists(dir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            try
            {
                using var probe = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException)
            {
                throw new ToolFriendlyException(InUseMessage(package), ex);
            }
        }
    }

    internal async Task TestPackageAsync(ToolPackage package, string dir, CancellationToken cancellationToken)
    {
        if (package.Id == ToolManifest.EngineId)
        {
            // The engine itself starts later, under supervision; here it's enough that libobs and its renderer are there.
            if (ToolManifest.EngineRequiredFiles.Any(f => !File.Exists(Path.Combine(dir, f))))
            {
                throw new ToolFriendlyException("The video engine was downloaded but some of its files are missing. Your antivirus may have removed them — allow them, then click Repair.");
            }

            return;
        }

        var exe = Path.Combine(dir, package.Id == "mediamtx" ? "mediamtx.exe" : "ffmpeg.exe");
        try
        {
            var result = package.Id == "mediamtx"
                ? await CheckAsync(exe, ["--version"], cancellationToken).ConfigureAwait(false)
                : await CheckAsync(exe, ["-version"], cancellationToken).ConfigureAwait(false);
            var output = package.Id == "ffmpeg" ? result.Split('\n').FirstOrDefault() ?? string.Empty : result;
            if (!output.Contains(package.Version, StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolFriendlyException($"{package.DisplayName} was downloaded but wouldn't start. Your antivirus may have blocked it — allow it, then click Repair.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or Win32Exception or InvalidOperationException)
        {
            throw new ToolFriendlyException($"{package.DisplayName} was downloaded but wouldn't start. Your antivirus may have blocked it — allow it, then click Repair.", ex);
        }
    }

    internal bool VerifyInstalledQuick(ToolPackage package)
    {
        try
        {
            var dir = GetInstallDir(package);
            if (!File.Exists(Path.Combine(dir, "installed.json"))) return false;
            return package.Entries.All(e => e.IsFolder ? Directory.Exists(Path.Combine(dir, e.OutputName)) : File.Exists(Path.Combine(dir, e.OutputName)));
        }
        catch
        {
            return false;
        }
    }

    /// <param name="quick">Checks every file is there (and has the size it had when installed) instead of re-hashing it.</param>
    internal async Task<bool> VerifyInstalledAsync(ToolPackage package, bool quick, CancellationToken cancellationToken)
    {
        try
        {
            var dir = GetInstallDir(package);
            var installedPath = Path.Combine(dir, "installed.json");
            if (!File.Exists(installedPath)) return false;
            var installed = JsonSerializer.Deserialize<InstalledTool>(await File.ReadAllBytesAsync(installedPath, cancellationToken).ConfigureAwait(false), StudioJson.File);
            if (installed is null || installed.Version != package.Version || !string.Equals(installed.ZipSha256, package.ZipSha256, StringComparison.OrdinalIgnoreCase)) return false;
            foreach (var entry in package.Entries)
            {
                var path = Path.Combine(dir, entry.OutputName);
                if (entry.IsFolder ? !Directory.Exists(path) : !File.Exists(path)) return false;
            }

            if (quick)
            {
                if (installed.Sizes is { } sizes)
                {
                    foreach (var (name, size) in sizes)
                    {
                        var file = new FileInfo(Path.Combine(dir, name));
                        if (!file.Exists || file.Length != size) return false;
                    }
                }
            }
            else
            {
                foreach (var (name, hash) in installed.Files)
                {
                    var path = Path.Combine(dir, name);
                    if (!File.Exists(path) || !string.Equals(await ComputeHashAsync(path, cancellationToken).ConfigureAwait(false), hash, StringComparison.OrdinalIgnoreCase)) return false;
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal async Task<CustomFfmpegCheck> CheckCustomSavedAsync(CancellationToken cancellationToken)
    {
        var custom = _settings.Current.Tools.CustomFfmpegPath;
        if (string.IsNullOrWhiteSpace(custom)) return new CustomFfmpegCheck(false, null, []);
        if (!File.Exists(custom)) return new CustomFfmpegCheck(false, null, ["The custom FFmpeg path no longer exists. Stream Studio will use the downloaded copy instead."]);
        return await CheckFfmpegAsync(custom, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<CustomFfmpegCheck> CheckFfmpegAsync(string path, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        if (!File.Exists(path)) return new CustomFfmpegCheck(false, null, ["Couldn't find that FFmpeg file. Pick ffmpeg.exe and try again."]);
        try
        {
            var version = await CheckAsync(path, ["-version"], cancellationToken).ConfigureAwait(false);
            var versionLine = version.Split('\n').FirstOrDefault()?.Trim();
            var protocols = await CheckAsync(path, ["-hide_banner", "-protocols"], cancellationToken).ConfigureAwait(false);
            var encoders = await CheckAsync(path, ["-hide_banner", "-encoders"], cancellationToken).ConfigureAwait(false);
            if (!ContainsToken(protocols, "rtmp")) problems.Add("This FFmpeg can't send RTMP streams.");
            if (!ContainsToken(protocols, "rtmps")) problems.Add("This FFmpeg can't send RTMPS, which YouTube needs.");
            if (!ContainsToken(encoders, "libx264")) problems.Add("This FFmpeg can't make H.264 streams with libx264.");
            return new CustomFfmpegCheck(problems.Count == 0, versionLine, problems);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new CustomFfmpegCheck(false, null, ["That FFmpeg didn't respond. Pick a different ffmpeg.exe."]);
        }
        catch (Win32Exception)
        {
            return new CustomFfmpegCheck(false, null, ["Couldn't run that file. Pick ffmpeg.exe."]);
        }
    }

    /// <summary>
    /// Runs a tool's quick check (for example ffmpeg -version) for at most ten seconds, tied to Stream Studio while it
    /// runs, and gives back everything it printed: its output, then its errors.
    /// </summary>
    private async Task<string> CheckAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var check = new ToolRun(program, arguments) { TrackAs = "tool check", Timeout = TimeSpan.FromSeconds(10), OnCancel = ToolCancel.Abandon };
        var result = await _runner.RunAsync(check, cancellationToken).ConfigureAwait(false);
        return result.Output + result.Errors;
    }

    private static bool ContainsToken(string text, string token) => text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Any(p => string.Equals(p, token, StringComparison.OrdinalIgnoreCase));

    internal static async Task<string> ComputeHashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    internal string GetInstallDir(ToolPackage package) => Path.Combine(_paths.ToolsDir, package.Id, package.Version);
}
