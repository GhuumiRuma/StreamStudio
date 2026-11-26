using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Storage;
using StreamStudio.Engine.Contracts.GameCapture;

namespace StreamStudio.Core.Tools;

/// <summary>Unpacks a downloaded or imported zip, tests it and puts it in place.</summary>
internal sealed class ToolInstaller(AppPaths paths, TimeProvider timeProvider, ILogger logger, ToolVerifier verifier, Func<IReadOnlyList<GameCaptureFile>> gameCaptureFiles)
{
    private readonly AppPaths _paths = paths;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly ILogger _logger = logger;
    private readonly ToolVerifier _verifier = verifier;

    private IReadOnlyList<GameCaptureFile> GameCaptureFileSet => gameCaptureFiles();

    internal async Task InstallFromZipAsync(ToolPackage package, string zipPath, IProgress<ToolInstallProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new ToolInstallProgress("Checking the download", 0, package.Length));
        var info = new FileInfo(zipPath);
        if (info.Length != package.Length || !string.Equals(await ToolVerifier.ComputeHashAsync(zipPath, cancellationToken).ConfigureAwait(false), package.ZipSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolFriendlyException("The download didn't match the expected fingerprint, so it wasn't installed. Please try again.");
        }

        progress?.Report(new ToolInstallProgress("Unpacking " + package.DisplayName, 0, package.Length));
        var tempDir = Path.Combine(_paths.ToolsDir, package.Id, package.Version + ".tmp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var map in package.Entries)
                {
                    if (map.IsFolder)
                    {
                        var found = false;
                        foreach (var entry in archive.Entries)
                        {
                            if (!entry.FullName.StartsWith(map.ZipEntry, StringComparison.Ordinal) || entry.FullName.EndsWith('/'))
                            {
                                continue;
                            }

                            var relative = entry.FullName[map.ZipEntry.Length..];
                            if (package.KeepFolderFile is { } keep && !keep(relative))
                            {
                                continue;
                            }

                            ExtractEntry(entry, tempDir, Path.Combine(map.OutputName, relative));
                            found = true;
                        }

                        if (!found)
                        {
                            throw new ToolFriendlyException("The zip did not contain the files Stream Studio expected.");
                        }

                        continue;
                    }

                    var single = archive.GetEntry(map.ZipEntry) ?? throw new ToolFriendlyException("The zip did not contain the files Stream Studio expected.");
                    ExtractEntry(single, tempDir, map.OutputName);
                }
            }

            progress?.Report(new ToolInstallProgress("Testing " + package.DisplayName, package.Length, package.Length));
            await _verifier.TestPackageAsync(package, tempDir, cancellationToken).ConfigureAwait(false);
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(tempDir, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(tempDir, file);
                files[name] = await ToolVerifier.ComputeHashAsync(file, cancellationToken).ConfigureAwait(false);
                sizes[name] = new FileInfo(file).Length;
            }

            var installed = new InstalledTool(package.Version, package.ZipSha256, files, _timeProvider.GetUtcNow(), sizes);
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "installed.json"), JsonSerializer.SerializeToUtf8Bytes(installed, StudioJson.File), cancellationToken).ConfigureAwait(false);
            var finalDir = _verifier.GetInstallDir(package);
            _verifier.ThrowIfInUse(package);
            string? oldDir = null;
            try
            {
                if (Directory.Exists(finalDir))
                {
                    var aside = finalDir + ".old-" + Guid.NewGuid().ToString("N");
                    await MoveWithRetryAsync(() => Directory.Move(finalDir, aside), cancellationToken: cancellationToken).ConfigureAwait(false);
                    oldDir = aside;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(finalDir)!);
                await MoveWithRetryAsync(() => Directory.Move(tempDir, finalDir), cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (oldDir is not null && !Directory.Exists(finalDir))
                {
                    try { Directory.Move(oldDir, finalDir); } catch (Exception restore) when (restore is IOException or UnauthorizedAccessException) { }
                }

                throw new ToolFriendlyException(ToolVerifier.InUseMessage(package), ex);
            }

            if (oldDir is not null)
            {
                try { Directory.Delete(oldDir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            if (package.Id == ToolManifest.EngineId)
            {
                await InstallGameCaptureFilesFromZipAsync(zipPath, finalDir, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Game capture's files go in after the engine itself, outside its installed.json (see <see cref="GameCaptureFiles"/>).
    /// If they can't be written now (an antivirus scan, say, or the install was cancelled at the last moment), the
    /// engine is still installed and works, and they're fetched when it starts.
    /// </summary>
    private async Task InstallGameCaptureFilesFromZipAsync(string zipPath, string runtimeDirectory, CancellationToken cancellationToken)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            var written = await GameCaptureFiles.InstallFromArchiveAsync(archive, runtimeDirectory, GameCaptureFileSet, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Installed game capture's files ({Count} written).", written);
            LogGameCaptureSignatures(runtimeDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            _logger.LogWarning(ex, "Game capture's files couldn't be installed with the video engine; they'll be fetched when the engine starts.");
        }
    }

    /// <summary>Notes in the log whether the files carry a valid code signature (their pinned fingerprints already match).</summary>
    internal void LogGameCaptureSignatures(string runtimeDirectory)
    {
        try
        {
            var problems = new List<string>();
            foreach (var file in GameCaptureFileSet.Where(f => !f.IsVulkanLayer))
            {
                var result = Authenticode.Verify(GameCaptureFilePins.InstalledPath(runtimeDirectory, file));
                if (result != 0)
                {
                    problems.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{file.Name} (0x{result:X8})"));
                }
            }

            if (problems.Count == 0)
            {
                _logger.LogInformation("Game capture's programs and hooks are signed and match OBS {Version}'s fingerprints.", GameCaptureFilePins.ObsVersion);
            }
            else
            {
                _logger.LogWarning("Windows couldn't confirm the signature of {Files}; their fingerprints match OBS {Version}'s.", string.Join(", ", problems), GameCaptureFilePins.ObsVersion);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Couldn't check game capture's signatures.");
        }
    }

    private static void ExtractEntry(ZipArchiveEntry entry, string root, string relativePath)
    {
        var destination = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!PathGuard.IsUnder(destination, root))
        {
            throw new ToolFriendlyException("The zip did not contain the files Stream Studio expected.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        entry.ExtractToFile(destination, overwrite: true);
    }

    /// <summary>
    /// Runs a folder move, trying again for up to about 10 seconds when Windows says the folder is in use. Antivirus
    /// scanners often hold a program open for a moment right after it was run (the install test runs it), and Windows
    /// refuses to move a folder with an open file inside. A lock that lasts is still reported by the caller.
    /// </summary>
    internal static async Task MoveWithRetryAsync(Action move, int maxAttempts = 50, TimeSpan? pause = null, Func<TimeSpan, CancellationToken, Task>? delay = null, CancellationToken cancellationToken = default)
    {
        var wait = pause ?? TimeSpan.FromMilliseconds(200);
        delay ??= Task.Delay;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                move();
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && ex is (IOException and not DirectoryNotFoundException and not FileNotFoundException) or UnauthorizedAccessException)
            {
                await delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Removes older engine runtimes (about 330 MB each) and leftovers from interrupted installs.</summary>
    internal void DeleteOtherVersions(ToolPackage package)
    {
        try
        {
            var root = Path.Combine(_paths.ToolsDir, package.Id);
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                if (!string.Equals(Path.GetFileName(dir), package.Version, StringComparison.OrdinalIgnoreCase))
                {
                    try { Directory.Delete(dir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal void CheckDisk(long needed)
    {
        Directory.CreateDirectory(_paths.ToolsDir);
        var root = Path.GetPathRoot(Path.GetFullPath(_paths.ToolsDir));
        var drive = new DriveInfo(root!);
        if (drive.AvailableFreeSpace < needed)
        {
            var megabytes = (needed / 1_000_000 + 99) / 100 * 100;
            throw new ToolFriendlyException($"There isn't enough free disk space (Stream Studio needs about {Math.Max(400, megabytes)} MB).");
        }
    }
}
