using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tools;

/// <summary>
/// Keeps the downloaded tools, the video engine and their working files in <see cref="AppPaths.LocalRoot"/>, outside
/// the folder Velopack replaces, and checks them when Stream Studio opens.
/// </summary>
public static class ToolDataMigration
{
    private static readonly string[] MigratedDirectories = ["tools", "engine", "logs", "runtime", "webview"];

    /// <summary>Added to a damaged tools folder's name before it's deleted, so a folder that's only partly deleted is out of ToolsManager's way.</summary>
    private const string RemovalMarker = ".ss-remove-";

    private const string OlderCopy = "an older copy; the tools are already in the new place";

    /// <summary>Velopack's after-install hook. It doesn't read any tool files (the hook only has 30 seconds).</summary>
    public static ToolDataMigrationResult MigrateAfterInstall(AppPaths paths)
    {
        var result = new ToolDataMigrationResult();
        Migrate(paths, includeRenamedVelopackSiblings: true, startup: false, ToolManifest.CreateDefault(), ComputeHashAsync, result, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    /// <summary>
    /// The tools check when Stream Studio opens. Only the copy that holds the single-instance lock runs it, before it
    /// starts any tools: opening Stream Studio again while it's in the tray (even live) or still closing must never move
    /// or delete tools the open copy is using. It moves anything left in the old place, and deletes a tools folder only
    /// when installed.json definitely doesn't match it and nothing is using it. It reads installed.json and checks the
    /// files it lists are there, without reading them; ToolsManager checks their fingerprints in the background and
    /// offers Repair. It never throws.
    /// </summary>
    public static ToolDataMigrationResult CheckAtStartup(AppPaths paths, Mutex singleInstanceLock) =>
        CheckAtStartup(paths, singleInstanceLock, ToolManifest.CreateDefault(), ComputeHashAsync);

    internal static ToolDataMigrationResult CheckAtStartup(AppPaths paths, Mutex singleInstanceLock, ToolManifest manifest, Func<string, CancellationToken, Task<string>> hashFile)
    {
        if (!TryTakeLock(singleInstanceLock))
        {
            return new ToolDataMigrationResult { NotOwner = true };
        }

        var watch = Stopwatch.StartNew();
        var result = new ToolDataMigrationResult();
        try
        {
            Migrate(paths, includeRenamedVelopackSiblings: false, startup: true, manifest, hashFile, result, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            // Stream Studio still opens; ToolsManager finds anything missing or damaged and offers Repair.
            result.Failed.Add((paths.ToolsDir, ex.Message));
        }
        finally
        {
            singleInstanceLock.ReleaseMutex();
            result.Elapsed = watch.Elapsed;
        }

        return result;
    }

    public static ToolDataMigrationResult RemoveLocalDataForUninstall(AppPaths paths)
    {
        var result = new ToolDataMigrationResult();
        TryDeleteOwnLocalRoot(paths.LocalRoot, result);
        return result;
    }

    /// <summary>Writes what the start-up check did to Stream Studio's log: paths and counts only.</summary>
    public static void Log(ToolDataMigrationResult result, ILogger logger)
    {
        if (result.NotOwner)
        {
            logger.LogInformation("Startup tools check skipped: another copy of Stream Studio is open.");
            return;
        }

        foreach (var (source, destination) in result.Moved)
        {
            logger.LogInformation("Startup tools check: moved {Source} to {Destination}.", source, destination);
        }

        foreach (var (path, reason) in result.Deleted)
        {
            logger.LogInformation("Startup tools check: deleted {Path} ({Reason}).", path, reason);
        }

        foreach (var path in result.CheckedOk)
        {
            logger.LogDebug("Startup tools check: {Path} is OK.", path);
        }

        foreach (var path in result.SkippedNotOurs)
        {
            logger.LogInformation("Startup tools check: left {Path} alone; it isn't Stream Studio's.", path);
        }

        foreach (var path in result.SkippedDestinationExists)
        {
            logger.LogInformation("Startup tools check: kept {Path}; the new place already has something there.", path);
        }

        foreach (var (path, reason) in result.SkippedInUse)
        {
            logger.LogWarning("Startup tools check: kept {Path} because it's in use ({Reason}).", path, reason);
        }

        foreach (var (path, reason) in result.SkippedCouldNotCheck)
        {
            logger.LogWarning("Startup tools check: kept {Path} because it couldn't be checked ({Reason}).", path, reason);
        }

        foreach (var (path, error) in result.Failed)
        {
            logger.LogWarning("Startup tools check: couldn't finish with {Path} ({Error}).", path, error);
        }

        logger.LogInformation(
            "Startup tools check finished: {Moved} moved, {Deleted} deleted, {Skipped} skipped, {Failed} failed, {Ok} OK ({Milliseconds} ms).",
            result.Moved.Count,
            result.Deleted.Count,
            result.SkippedCount,
            result.Failed.Count,
            result.CheckedOk.Count,
            (long)result.Elapsed.TotalMilliseconds);
    }

    /// <param name="startup">True for the start-up check; false for Velopack's after-install hook.</param>
    internal static async Task<ToolDataMigrationResult> MigrateForTestsAsync(
        AppPaths paths,
        ToolManifest manifest,
        bool includeRenamedVelopackSiblings = false,
        bool startup = true,
        Func<string, CancellationToken, Task<string>>? hashFile = null,
        CancellationToken cancellationToken = default)
    {
        var result = new ToolDataMigrationResult();
        await Migrate(paths, includeRenamedVelopackSiblings, startup, manifest, hashFile ?? ComputeHashAsync, result, cancellationToken).ConfigureAwait(false);
        return result;
    }

    internal static bool LooksLikeOwnToolsFolderForTests(string toolsDir, ToolManifest manifest) => LooksLikeOwnToolsFolder(toolsDir, manifest);

    /// <summary>True when this thread holds the lock. It's taken once more here, and let go once after the check.</summary>
    private static bool TryTakeLock(Mutex singleInstanceLock)
    {
        try
        {
            return singleInstanceLock.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // The copy that held it ended without letting go, so it's this copy's now.
            return true;
        }
    }

    private static async Task Migrate(
        AppPaths paths,
        bool includeRenamedVelopackSiblings,
        bool startup,
        ToolManifest manifest,
        Func<string, CancellationToken, Task<string>> hashFile,
        ToolDataMigrationResult result,
        CancellationToken cancellationToken)
    {
        foreach (var oldRoot in FindOldLocalRoots(paths, includeRenamedVelopackSiblings))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await MigrateRootAsync(paths.LocalRoot, oldRoot, manifest, startup, hashFile, result, cancellationToken).ConfigureAwait(false);
        }

        if (startup)
        {
            DeleteRemovalLeftovers(paths.ToolsDir, manifest, result);
            CheckCurrentPackages(paths.ToolsDir, manifest, result);
        }
    }

    private static async Task MigrateRootAsync(
        string destinationRoot,
        string oldRoot,
        ToolManifest manifest,
        bool startup,
        Func<string, CancellationToken, Task<string>> hashFile,
        ToolDataMigrationResult result,
        CancellationToken cancellationToken)
    {
        if (SamePath(destinationRoot, oldRoot) || !Directory.Exists(oldRoot))
        {
            return;
        }

        foreach (var name in MigratedDirectories)
        {
            var source = Path.Combine(oldRoot, name);
            if (!Directory.Exists(source))
            {
                continue;
            }

            var destination = Path.Combine(destinationRoot, name);
            if (name == "tools")
            {
                await MigrateToolsAsync(source, destination, manifest, startup, hashFile, result, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                TryMoveDirectory(source, destination, result);
            }
        }

        TryDeleteIfEmpty(oldRoot);
    }

    private static async Task MigrateToolsAsync(
        string source,
        string destination,
        ToolManifest manifest,
        bool startup,
        Func<string, CancellationToken, Task<string>> hashFile,
        ToolDataMigrationResult result,
        CancellationToken cancellationToken)
    {
        if (!LooksLikeOwnToolsFolder(source, manifest))
        {
            result.SkippedNotOurs.Add(source);
            return;
        }

        if (!Directory.Exists(destination))
        {
            TryMoveDirectory(source, destination, result);
            return;
        }

        if (!startup)
        {
            // Velopack deletes the old version's folder straight after this hook anyway.
            if (LooksLikeOwnToolsFolder(destination, manifest))
            {
                TryDeleteDirectory(source, OlderCopy, result);
            }
            else
            {
                result.SkippedDestinationExists.Add(source);
            }

            return;
        }

        // The only time the start-up check reads whole files: before deleting an old copy, make sure the copy in the
        // new place is good. Both being there only happens once, when an earlier move didn't finish.
        string? couldNotCheck = null;
        foreach (var package in manifest.Packages)
        {
            var check = await CheckFullAsync(Path.Combine(destination, package.Id, package.Version), package, hashFile, cancellationToken).ConfigureAwait(false);
            if (check.Outcome == CheckOutcome.Valid)
            {
                TryDeleteUnused(source, OlderCopy, result);
                return;
            }

            if (check.Outcome == CheckOutcome.CouldNotCheck)
            {
                couldNotCheck ??= check.Reason;
            }
        }

        if (couldNotCheck is not null)
        {
            result.SkippedCouldNotCheck.Add((source, couldNotCheck));
        }
        else
        {
            result.SkippedDestinationExists.Add(source);
        }
    }

    private static IEnumerable<string> FindOldLocalRoots(AppPaths paths, bool includeRenamedVelopackSiblings)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in paths.LegacyLocalRoots)
        {
            foreach (var candidate in RootAndMaybeRenamedSiblings(root, includeRenamedVelopackSiblings))
            {
                if (seen.Add(Path.GetFullPath(candidate)))
                {
                    yield return candidate;
                }
            }
        }
    }

    private static IEnumerable<string> RootAndMaybeRenamedSiblings(string root, bool includeRenamedVelopackSiblings)
    {
        yield return root;
        if (!includeRenamedVelopackSiblings)
        {
            yield break;
        }

        var full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(full);
        var name = Path.GetFileName(full);
        if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrWhiteSpace(name) || !Directory.Exists(parent))
        {
            yield break;
        }

        foreach (var dir in Directory.EnumerateDirectories(parent, name + ".*", SearchOption.TopDirectoryOnly))
        {
            var suffix = Path.GetFileName(dir).Length > name.Length + 1 ? Path.GetFileName(dir)[(name.Length + 1)..] : string.Empty;
            if (suffix.Length == 16 && suffix.All(char.IsLetterOrDigit))
            {
                yield return dir;
            }
        }
    }

    private static void TryMoveDirectory(string source, string destination, ToolDataMigrationResult result)
    {
        try
        {
            if (Directory.Exists(destination))
            {
                result.SkippedDestinationExists.Add(source);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            Directory.Move(source, destination);
            result.Moved.Add((source, destination));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Failed.Add((source, ex.Message));
        }
    }

    private static void TryDeleteDirectory(string source, string reason, ToolDataMigrationResult result)
    {
        try
        {
            Directory.Delete(source, recursive: true);
            result.Deleted.Add((source, reason));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Failed.Add((source, ex.Message));
        }
    }

    private static void TryDeleteOwnLocalRoot(string localRoot, ToolDataMigrationResult result)
    {
        try
        {
            if (!Directory.Exists(localRoot))
            {
                return;
            }

            var name = Path.GetFileName(Path.GetFullPath(localRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name) || (!name.EndsWith("Data", StringComparison.OrdinalIgnoreCase) && !name.Equals("local", StringComparison.OrdinalIgnoreCase)))
            {
                result.SkippedNotOurs.Add(localRoot);
                return;
            }

            Directory.Delete(localRoot, recursive: true);
            result.Deleted.Add((localRoot, "uninstalling Stream Studio"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Failed.Add((localRoot, ex.Message));
        }
    }

    private static void TryDeleteIfEmpty(string root)
    {
        try
        {
            if (Directory.Exists(root) && !Directory.EnumerateFileSystemEntries(root).Any())
            {
                Directory.Delete(root);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool LooksLikeOwnToolsFolder(string toolsDir, ToolManifest manifest)
    {
        try
        {
            foreach (var package in manifest.Packages)
            {
                var packageRoot = Path.Combine(toolsDir, package.Id);
                if (Directory.Exists(packageRoot) && Directory.EnumerateDirectories(packageRoot, "*", SearchOption.TopDirectoryOnly)
                    .Any(versionDir => File.Exists(Path.Combine(versionDir, "installed.json"))))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks each tools folder the app uses, quickly. It deletes one only when installed.json definitely doesn't match
    /// it and nothing is using it. If something couldn't be read (a virus scan, say), it keeps the folder.
    /// </summary>
    private static void CheckCurrentPackages(string toolsDir, ToolManifest manifest, ToolDataMigrationResult result)
    {
        foreach (var package in manifest.Packages)
        {
            var dir = Path.Combine(toolsDir, package.Id, package.Version);
            var check = CheckQuick(dir, package);
            switch (check.Outcome)
            {
                case CheckOutcome.Valid:
                    result.CheckedOk.Add(dir);
                    break;
                case CheckOutcome.CouldNotCheck:
                    result.SkippedCouldNotCheck.Add((dir, check.Reason));
                    break;
                case CheckOutcome.Mismatch:
                    TryRemoveDamaged(dir, check.Reason, result);
                    break;
            }
        }
    }

    /// <summary>
    /// Reads installed.json and checks it's for this download, and that every file the download needs and every file
    /// installed.json lists is there. It doesn't open those files. ToolsManager checks their fingerprints.
    /// </summary>
    private static PackageCheck CheckQuick(string dir, ToolPackage package)
    {
        InstalledTool? installed;
        try
        {
            installed = JsonSerializer.Deserialize<InstalledTool>(File.ReadAllBytes(Path.Combine(dir, "installed.json")), StudioJson.File);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(CheckOutcome.NotInstalled, "not installed", null);
        }
        catch (JsonException)
        {
            return new(CheckOutcome.Mismatch, "installed.json is damaged", null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new(CheckOutcome.CouldNotCheck, $"installed.json couldn't be read: {ex.Message}", null);
        }

        if (installed?.Files is null)
        {
            return new(CheckOutcome.Mismatch, "installed.json is damaged", installed);
        }

        if (installed.Version != package.Version)
        {
            return new(CheckOutcome.Mismatch, "installed.json is for another version", installed);
        }

        if (!string.Equals(installed.ZipSha256, package.ZipSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new(CheckOutcome.Mismatch, "installed.json is for a different download", installed);
        }

        foreach (var entry in package.Entries)
        {
            var check = CheckListedPath(dir, entry.OutputName, entry.IsFolder, installed);
            if (check.Outcome != CheckOutcome.Valid)
            {
                return check;
            }
        }

        foreach (var name in installed.Files.Keys)
        {
            var check = CheckListedPath(dir, name, folder: false, installed);
            if (check.Outcome != CheckOutcome.Valid)
            {
                return check;
            }
        }

        return new(CheckOutcome.Valid, "OK", installed);
    }

    private static PackageCheck CheckListedPath(string dir, string name, bool folder, InstalledTool installed)
    {
        try
        {
            var isFolder = File.GetAttributes(Path.Combine(dir, name)).HasFlag(FileAttributes.Directory);
            return isFolder == folder
                ? new(CheckOutcome.Valid, "OK", installed)
                : new(CheckOutcome.Mismatch, folder ? $"{name} isn't a folder" : $"{name} isn't a file", installed);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(CheckOutcome.Mismatch, $"{name} is missing", installed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(CheckOutcome.CouldNotCheck, $"{name} couldn't be checked: {ex.Message}", installed);
        }
    }

    /// <summary>The quick check, then each file's fingerprint. Only used before deleting an old copy.</summary>
    private static async Task<PackageCheck> CheckFullAsync(string dir, ToolPackage package, Func<string, CancellationToken, Task<string>> hashFile, CancellationToken cancellationToken)
    {
        var check = CheckQuick(dir, package);
        if (check.Outcome != CheckOutcome.Valid)
        {
            return check;
        }

        foreach (var (name, expected) in check.Installed!.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string actual;
            try
            {
                actual = await hashFile(Path.Combine(dir, name), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return check with { Outcome = CheckOutcome.Mismatch, Reason = $"{name} is missing" };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return check with { Outcome = CheckOutcome.CouldNotCheck, Reason = $"{name} couldn't be read: {ex.Message}" };
            }

            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                return check with { Outcome = CheckOutcome.Mismatch, Reason = $"{name} has changed since it was installed" };
            }
        }

        return check;
    }

    /// <summary>
    /// Deletes a tools folder that definitely doesn't match, once nothing is using it. It's renamed first, so a folder that's
    /// only partly deleted (a virus scan opened a file, say) is out of ToolsManager's way; the next start finishes it.
    /// </summary>
    private static void TryRemoveDamaged(string dir, string reason, ToolDataMigrationResult result)
    {
        if (!IsUnused(dir, result))
        {
            return;
        }

        var aside = dir + RemovalMarker + Guid.NewGuid().ToString("N");
        try
        {
            Directory.Move(dir, aside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Failed.Add((dir, ex.Message));
            return;
        }

        result.Deleted.Add((dir, reason));
        try
        {
            Directory.Delete(aside, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Failed.Add((aside, ex.Message));
        }
    }

    private static void TryDeleteUnused(string dir, string reason, ToolDataMigrationResult result)
    {
        if (IsUnused(dir, result))
        {
            TryDeleteDirectory(dir, reason, result);
        }
    }

    /// <summary>
    /// Opens every file for exclusive use, the way ToolsManager checks before it replaces tools. A running program, a
    /// loaded DLL or a file another program has open all say no. Renaming or deleting can't be trusted to: Windows
    /// renames a folder even while a program in it is running.
    /// </summary>
    private static bool IsUnused(string dir, ToolDataMigrationResult result)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                }
                catch (IOException ex) when (IsSharingViolation(ex))
                {
                    result.SkippedInUse.Add((dir, $"{Path.GetRelativePath(dir, file)} is open in another program"));
                    return false;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result.SkippedCouldNotCheck.Add((dir, $"{Path.GetRelativePath(dir, file)} couldn't be opened: {ex.Message}"));
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.SkippedCouldNotCheck.Add((dir, ex.Message));
            return false;
        }
    }

    private static bool IsSharingViolation(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    /// <summary>Finishes deleting folders an earlier start renamed to delete. Nothing else is touched.</summary>
    private static void DeleteRemovalLeftovers(string toolsDir, ToolManifest manifest, ToolDataMigrationResult result)
    {
        foreach (var package in manifest.Packages)
        {
            var packageRoot = Path.Combine(toolsDir, package.Id);
            string[] leftovers;
            try
            {
                if (!Directory.Exists(packageRoot))
                {
                    continue;
                }

                leftovers = Directory.GetDirectories(packageRoot, "*" + RemovalMarker + "*", SearchOption.TopDirectoryOnly)
                    .Where(IsRemovalLeftover)
                    .ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result.SkippedCouldNotCheck.Add((packageRoot, ex.Message));
                continue;
            }

            foreach (var leftover in leftovers)
            {
                TryDeleteDirectory(leftover, "left over from an earlier clean-up", result);
            }
        }
    }

    private static bool IsRemovalLeftover(string dir)
    {
        var name = Path.GetFileName(dir);
        var marker = name.LastIndexOf(RemovalMarker, StringComparison.Ordinal);
        if (marker <= 0)
        {
            return false;
        }

        var suffix = name[(marker + RemovalMarker.Length)..];
        return suffix.Length == 32 && suffix.All(char.IsAsciiHexDigit);
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static async Task<string> ComputeHashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private enum CheckOutcome
    {
        Valid,
        NotInstalled,

        /// <summary>installed.json definitely doesn't match the folder.</summary>
        Mismatch,

        /// <summary>Something couldn't be read just now, so nothing is deleted.</summary>
        CouldNotCheck,
    }

    private readonly record struct PackageCheck(CheckOutcome Outcome, string Reason, InstalledTool? Installed);
}

/// <summary>What the tools check did. Paths only: no file contents and no fingerprints.</summary>
public sealed class ToolDataMigrationResult
{
    /// <summary>Another copy of Stream Studio is open, so the start-up check didn't look at anything.</summary>
    public bool NotOwner { get; init; }

    public TimeSpan Elapsed { get; internal set; }

    public List<(string Source, string Destination)> Moved { get; } = [];
    public List<(string Path, string Reason)> Deleted { get; } = [];
    public List<string> CheckedOk { get; } = [];
    public List<string> SkippedNotOurs { get; } = [];
    public List<string> SkippedDestinationExists { get; } = [];
    public List<(string Path, string Reason)> SkippedInUse { get; } = [];
    public List<(string Path, string Reason)> SkippedCouldNotCheck { get; } = [];
    public List<(string Path, string Error)> Failed { get; } = [];

    public int SkippedCount => SkippedNotOurs.Count + SkippedDestinationExists.Count + SkippedInUse.Count + SkippedCouldNotCheck.Count;
}
