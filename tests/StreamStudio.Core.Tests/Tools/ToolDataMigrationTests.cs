using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Tests.Tools;

public sealed class ToolDataMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-tool-migration-" + Guid.NewGuid().ToString("N"));
    private readonly ToolPackage _package = new("mediamtx", "MediaMTX", "1.0.0", "https://example/mediamtx", 123, "zip-hash", [new("mediamtx.exe", "mediamtx.exe")], "MIT", "source", "home");
    private readonly ToolManifest _manifest;

    public ToolDataMigrationTests()
    {
        _manifest = new ToolManifest([_package]);
    }

    [Fact]
    public async Task MovesOldRootToolsAndLocalEngineDataToTheNewDataFolder()
    {
        var paths = Paths("StreamStudio");
        InstallTool(Path.Combine(paths.LegacyLocalRoots[0], "tools"), _package, "ok");
        Directory.CreateDirectory(Path.Combine(paths.LegacyLocalRoots[0], "engine"));
        await File.WriteAllTextAsync(Path.Combine(paths.LegacyLocalRoots[0], "engine", "browser-cache.txt"), "cache");

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);

        Assert.Contains(result.Moved, move => move.Destination == paths.ToolsDir);
        Assert.True(File.Exists(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "mediamtx.exe")));
        Assert.True(File.Exists(Path.Combine(paths.EngineCacheDir, "browser-cache.txt")));
        Assert.False(Directory.Exists(Path.Combine(paths.LegacyLocalRoots[0], "tools")));
    }

    [Fact]
    public async Task RecognizesToolFoldersEvenWhenMediaMtxIsNotInstalled()
    {
        var paths = Paths("StreamStudio");
        var ffmpeg = new ToolPackage("ffmpeg", "FFmpeg", "2.0.0", "https://example/ffmpeg", 123, "zip-hash-2", [new("ffmpeg.exe", "ffmpeg.exe")], "GPL", "source", "home");
        var manifest = new ToolManifest([_package, ffmpeg]);
        InstallTool(Path.Combine(paths.LegacyLocalRoots[0], "tools"), ffmpeg, "ffmpeg");

        await ToolDataMigration.MigrateForTestsAsync(paths, manifest);

        Assert.True(File.Exists(Path.Combine(paths.ToolsDir, "ffmpeg", "2.0.0", "ffmpeg.exe")));
    }

    [Fact]
    public async Task InstallHookMovesToolsFromVelopackRenamedSibling()
    {
        var paths = Paths("StreamStudio");
        var renamed = Path.Combine(_root, "StreamStudio.ABC123def456GHI7");
        InstallTool(Path.Combine(renamed, "tools"), _package, "ok");

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest, includeRenamedVelopackSiblings: true, startup: false);

        Assert.Contains(result.Moved, move => move.Source == Path.Combine(renamed, "tools") && move.Destination == paths.ToolsDir);
        Assert.True(File.Exists(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "mediamtx.exe")));
    }

    [Fact]
    public async Task WhenOldRootAndRenamedSiblingBothExistTheAlreadyMovedValidToolsWin()
    {
        var paths = Paths("StreamStudio");
        var renamed = Path.Combine(_root, "StreamStudio.ABC123def456GHI7");
        InstallTool(Path.Combine(paths.LegacyLocalRoots[0], "tools"), _package, "first");
        InstallTool(Path.Combine(renamed, "tools"), _package, "second");

        await ToolDataMigration.MigrateForTestsAsync(paths, _manifest, includeRenamedVelopackSiblings: true);

        Assert.Equal("first", await File.ReadAllTextAsync(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "mediamtx.exe")));
        Assert.False(Directory.Exists(Path.Combine(renamed, "tools")));
    }

    [Fact]
    public async Task NothingToMigrateIsANoOp()
    {
        var paths = Paths("StreamStudio");

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest, includeRenamedVelopackSiblings: true);

        Assert.Empty(result.Moved);
        Assert.Empty(result.Deleted);
        Assert.Empty(result.Failed);
        Assert.False(Directory.Exists(paths.LocalRoot));
    }

    [Fact]
    public async Task ExistingValidDestinationIsKeptAndOldToolsAreDeleted()
    {
        var paths = Paths("StreamStudio");
        InstallTool(paths.ToolsDir, _package, "new");
        InstallTool(Path.Combine(paths.LegacyLocalRoots[0], "tools"), _package, "old");
        var hashes = 0;

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest, hashFile: CountingHasher(() => hashes++));

        // Before deleting an old copy, the copy in the new place is checked file by file.
        Assert.True(hashes > 0);
        Assert.Contains(result.Deleted, deleted => deleted.Path == Path.Combine(paths.LegacyLocalRoots[0], "tools"));
        Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "mediamtx.exe")));
    }

    [Fact]
    public async Task AChangedFileIsLeftForToolsManagerWhichOffersRepair()
    {
        var paths = Paths("StreamStudio");
        InstallTool(Path.Combine(paths.LegacyLocalRoots[0], "tools"), _package, "ok", recordedHash: Sha("different"));

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);

        // The start-up check doesn't read whole files, so it moves and keeps them; ToolsManager checks fingerprints.
        var dir = Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0");
        Assert.Equal(dir, Assert.Single(result.CheckedOk));
        Assert.Empty(result.Deleted);
        Assert.True(File.Exists(Path.Combine(dir, "mediamtx.exe")));
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        var manager = new ToolsManager(paths, settings, new HttpClient(new EmptyHandler()), TimeProvider.System, NullLogger<ToolsManager>.Instance, _manifest, new FakeRunner());

        await manager.RefreshFromDisk(checkHashes: true);

        Assert.False(manager.IsReady);
        Assert.Null(manager.MediaMtxPath);
        Assert.Equal(ToolsState.Failed, manager.Status.State);
    }

    [Fact]
    public async Task DestinationThatIsNotValidIsNotOverwrittenOrDeleted()
    {
        var paths = Paths("StreamStudio");
        InstallTool(Path.Combine(paths.LegacyLocalRoots[0], "tools"), _package, "old");
        Directory.CreateDirectory(paths.ToolsDir);
        await File.WriteAllTextAsync(Path.Combine(paths.ToolsDir, "partial.txt"), "partial");

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);

        Assert.Contains(result.SkippedDestinationExists, path => path == Path.Combine(paths.LegacyLocalRoots[0], "tools"));
        Assert.True(File.Exists(Path.Combine(paths.LegacyLocalRoots[0], "tools", "mediamtx", "1.0.0", "mediamtx.exe")));
        Assert.True(File.Exists(Path.Combine(paths.ToolsDir, "partial.txt")));
    }

    [Fact]
    public async Task LockedOldToolsAreNotDeletedWhenDestinationAlreadyHasAValidCopy()
    {
        var paths = Paths("StreamStudio");
        InstallTool(paths.ToolsDir, _package, "new");
        var oldExe = InstallTool(Path.Combine(paths.LegacyLocalRoots[0], "tools"), _package, "old");
        await using var locked = new FileStream(oldExe, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);

        Assert.Contains(result.SkippedInUse, kept => kept.Path == Path.Combine(paths.LegacyLocalRoots[0], "tools"));
        Assert.Empty(result.Deleted);
        Assert.Empty(result.Failed);
        Assert.True(File.Exists(oldExe));
        Assert.True(File.Exists(Path.Combine(paths.LegacyLocalRoots[0], "tools", "mediamtx", "1.0.0", "installed.json")));
        Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "mediamtx.exe")));
    }

    [Fact]
    public async Task FoldersThatDoNotLookLikeStreamStudioToolsAreNeverDeleted()
    {
        var paths = Paths("StreamStudio");
        var oldTools = Path.Combine(paths.LegacyLocalRoots[0], "tools");
        Directory.CreateDirectory(oldTools);
        await File.WriteAllTextAsync(Path.Combine(oldTools, "some-other-tool.exe"), "not ours");
        InstallTool(paths.ToolsDir, _package, "new");

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);

        Assert.Contains(result.SkippedNotOurs, path => path == oldTools);
        Assert.True(File.Exists(Path.Combine(oldTools, "some-other-tool.exe")));
    }

    [Fact]
    public void UninstallDeletesOnlyTheNewLocalDataFolderItOwns()
    {
        var paths = Paths("SSUpdateTest040");
        Directory.CreateDirectory(paths.LocalRoot);
        File.WriteAllText(Path.Combine(paths.LocalRoot, "log.txt"), "log");
        var notOurs = new AppPaths(Path.Combine(_root, "roaming2"), Path.Combine(_root, "ImportantFolder"));
        Directory.CreateDirectory(notOurs.LocalRoot);
        File.WriteAllText(Path.Combine(notOurs.LocalRoot, "keep.txt"), "keep");

        var removed = ToolDataMigration.RemoveLocalDataForUninstall(paths);
        var skipped = ToolDataMigration.RemoveLocalDataForUninstall(notOurs);

        Assert.Contains(removed.Deleted, deleted => deleted.Path == paths.LocalRoot);
        Assert.False(Directory.Exists(paths.LocalRoot));
        Assert.Contains(skipped.SkippedNotOurs, path => path == notOurs.LocalRoot);
        Assert.True(File.Exists(Path.Combine(notOurs.LocalRoot, "keep.txt")));
    }

    [Fact]
    public void ASecondLaunchWhileStreamStudioIsOpenDoesNotMoveDeleteOrReadAnything()
    {
        var paths = Paths("StreamStudio");
        var ffmpeg = new ToolPackage("ffmpeg", "FFmpeg", "2.0.0", "https://example/ffmpeg", 123, "zip-hash-2", [new("ffmpeg.exe", "ffmpeg.exe")], "GPL", "source", "home");
        var manifest = new ToolManifest([_package, ffmpeg]);
        InstallTool(paths.ToolsDir, _package, "new");
        var oldTools = Path.Combine(paths.LegacyLocalRoots[0], "tools");
        InstallTool(oldTools, _package, "old");
        var damaged = Path.GetDirectoryName(InstallTool(paths.ToolsDir, ffmpeg, "ffmpeg"))!;
        RewriteInstalled(damaged, installed => installed with { Version = "1.9.0" });
        var leftover = Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0.ss-remove-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(leftover);
        var hashes = 0;
        var lockName = "Local\\ss-tools-check-test-" + Guid.NewGuid().ToString("N");
        var openCopy = new OpenCopy(lockName);
        using var secondLaunch = new Mutex(initiallyOwned: true, lockName, out var createdNew);
        ToolDataMigrationResult skipped;
        try
        {
            Assert.False(createdNew);
            skipped = ToolDataMigration.CheckAtStartup(paths, secondLaunch, manifest, CountingHasher(() => hashes++));
        }
        finally
        {
            openCopy.Dispose();
        }

        Assert.True(skipped.NotOwner);
        Assert.Equal(0, hashes);
        Assert.Empty(skipped.Moved);
        Assert.Empty(skipped.Deleted);
        Assert.Empty(skipped.CheckedOk);
        Assert.Equal(0, skipped.SkippedCount);
        Assert.Empty(skipped.Failed);
        Assert.True(File.Exists(Path.Combine(oldTools, "mediamtx", "1.0.0", "mediamtx.exe")));
        Assert.True(File.Exists(Path.Combine(damaged, "ffmpeg.exe")));
        Assert.True(Directory.Exists(leftover));

        // Once the open copy has closed, this copy opens and checks.
        var ran = ToolDataMigration.CheckAtStartup(paths, secondLaunch, manifest, CountingHasher(() => hashes++));

        Assert.False(ran.NotOwner);
        Assert.True(hashes > 0);
        Assert.Contains(ran.Deleted, deleted => deleted.Path == oldTools);
        Assert.Contains(ran.Deleted, deleted => deleted.Path == damaged);
        Assert.Contains(ran.Deleted, deleted => deleted.Path == leftover);
        Assert.False(Directory.Exists(oldTools));
        Assert.False(Directory.Exists(damaged));
        Assert.False(Directory.Exists(leftover));
        Assert.Equal("new", File.ReadAllText(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "mediamtx.exe")));

        // The check lets go of the lock it took.
        Assert.Throws<ApplicationException>(() => secondLaunch.ReleaseMutex());
    }

    [Fact]
    public void TheStartupCheckDoesNotReadTheToolFiles()
    {
        var paths = Paths("StreamStudio");
        var exe = InstallTool(paths.ToolsDir, _package, "new");
        var hashes = 0;
        using var openingCopy = new Mutex(initiallyOwned: true, "Local\\ss-tools-check-test-" + Guid.NewGuid().ToString("N"), out var createdNew);
        Assert.True(createdNew);
        ToolDataMigrationResult result;

        // Nothing else can read the file while it's open like this, so the check can't have read it.
        using (new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = ToolDataMigration.CheckAtStartup(paths, openingCopy, _manifest, CountingHasher(() => hashes++));
        }

        openingCopy.ReleaseMutex();
        Assert.False(result.NotOwner);
        Assert.Equal(0, hashes);
        Assert.Equal(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0"), Assert.Single(result.CheckedOk));
        Assert.Empty(result.Deleted);
        Assert.Equal(0, result.SkippedCount);
        Assert.Empty(result.Failed);
        Assert.Equal("new", File.ReadAllText(exe));
    }

    [Fact]
    public async Task AFolderThatCannotBeReadJustNowIsKeptEvenIfItWouldNotMatch()
    {
        var paths = Paths("StreamStudio");
        var dir = Path.GetDirectoryName(InstallTool(paths.ToolsDir, _package, "new"))!;
        RewriteInstalled(dir, installed => installed with { Version = "0.9.0" });
        ToolDataMigrationResult result;

        // A virus scan, say, has installed.json open.
        await using (new FileStream(Path.Combine(dir, "installed.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);
        }

        Assert.Contains(result.SkippedCouldNotCheck, kept => kept.Path == dir);
        Assert.Empty(result.Deleted);
        Assert.Empty(result.Failed);
        Assert.True(File.Exists(Path.Combine(dir, "mediamtx.exe")));
        Assert.True(File.Exists(Path.Combine(dir, "installed.json")));

        // Once it can be read, it definitely doesn't match, so it goes.
        var later = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);

        Assert.Contains(later.Deleted, deleted => deleted.Path == dir);
        Assert.False(Directory.Exists(dir));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenTheNewCopyCannotBeReadTheOldCopyIsKept(bool accessDenied)
    {
        var paths = Paths("StreamStudio");
        InstallTool(paths.ToolsDir, _package, "new");
        var oldTools = Path.Combine(paths.LegacyLocalRoots[0], "tools");
        InstallTool(oldTools, _package, "old");
        Func<string, CancellationToken, Task<string>> unreadable = (_, _) =>
        {
            if (accessDenied)
            {
                throw new UnauthorizedAccessException("Access is denied.");
            }

            throw new IOException("The file is in use.");
        };

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest, hashFile: unreadable);

        Assert.Contains(result.SkippedCouldNotCheck, kept => kept.Path == oldTools);
        Assert.Empty(result.Deleted);
        Assert.Empty(result.Failed);
        Assert.True(File.Exists(Path.Combine(oldTools, "mediamtx", "1.0.0", "mediamtx.exe")));
        Assert.True(File.Exists(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "mediamtx.exe")));
    }

    [Fact]
    public async Task WhenTheNewCopyHasAChangedFileTheOldCopyIsKeptAndNeitherIsDeleted()
    {
        var paths = Paths("StreamStudio");
        InstallTool(paths.ToolsDir, _package, "new", recordedHash: Sha("different"));
        var oldTools = Path.Combine(paths.LegacyLocalRoots[0], "tools");
        InstallTool(oldTools, _package, "old");

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);

        Assert.Contains(result.SkippedDestinationExists, path => path == oldTools);
        Assert.Contains(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0"), result.CheckedOk);
        Assert.Empty(result.Deleted);
        Assert.True(File.Exists(Path.Combine(oldTools, "mediamtx", "1.0.0", "mediamtx.exe")));
    }

    [Theory]
    [InlineData("another version")]
    [InlineData("another download")]
    [InlineData("listed file missing")]
    [InlineData("needed file missing")]
    [InlineData("needed file is a folder")]
    [InlineData("damaged installed.json")]
    [InlineData("empty installed.json")]
    public async Task AFolderThatDefinitelyDoesNotMatchIsDeleted(string problem)
    {
        var paths = Paths("StreamStudio");
        var exe = InstallTool(paths.ToolsDir, _package, "new");
        var dir = Path.GetDirectoryName(exe)!;
        switch (problem)
        {
            case "another version":
                RewriteInstalled(dir, installed => installed with { Version = "0.9.0" });
                break;
            case "another download":
                RewriteInstalled(dir, installed => installed with { ZipSha256 = "other-zip-hash" });
                break;
            case "listed file missing":
                RewriteInstalled(dir, installed => installed with { Files = new Dictionary<string, string>(installed.Files) { ["lib/missing.dll"] = Sha("gone") } });
                break;
            case "needed file missing":
                File.Delete(exe);
                break;
            case "needed file is a folder":
                File.Delete(exe);
                Directory.CreateDirectory(exe);
                break;
            case "damaged installed.json":
                await File.WriteAllTextAsync(Path.Combine(dir, "installed.json"), "{ \"version\": ");
                break;
            case "empty installed.json":
                await File.WriteAllBytesAsync(Path.Combine(dir, "installed.json"), []);
                break;
        }

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);

        Assert.Contains(result.Deleted, deleted => deleted.Path == dir);
        Assert.Empty(result.Failed);
        Assert.Equal(0, result.SkippedCount);
        Assert.False(Directory.Exists(dir));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(paths.ToolsDir, "mediamtx")));
    }

    [Fact]
    public async Task AFolderThatDoesNotMatchButIsInUseIsKept()
    {
        var paths = Paths("StreamStudio");
        var exe = InstallTool(paths.ToolsDir, _package, "new");
        var dir = Path.GetDirectoryName(exe)!;
        RewriteInstalled(dir, installed => installed with { Version = "0.9.0" });
        ToolDataMigrationResult result;

        // Open the way Windows holds a running program's file.
        await using (new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);
        }

        Assert.Contains(result.SkippedInUse, kept => kept.Path == dir && kept.Reason.Contains("mediamtx.exe", StringComparison.Ordinal));
        Assert.Empty(result.Deleted);
        Assert.Empty(result.Failed);
        Assert.Equal("new", await File.ReadAllTextAsync(exe));
        Assert.True(File.Exists(Path.Combine(dir, "installed.json")));
        Assert.Single(Directory.GetDirectories(Path.Combine(paths.ToolsDir, "mediamtx")));
    }

    [Fact]
    public async Task OnlyFoldersAnEarlierStartRenamedToDeleteAreFinishedOff()
    {
        var paths = Paths("StreamStudio");
        InstallTool(paths.ToolsDir, _package, "new");
        var packageRoot = Path.Combine(paths.ToolsDir, "mediamtx");
        var leftover = Path.Combine(packageRoot, "1.0.0.ss-remove-" + Guid.NewGuid().ToString("N"));
        var keep = new[]
        {
            Path.Combine(packageRoot, "1.0.0.tmp-" + Guid.NewGuid().ToString("N")),
            Path.Combine(packageRoot, "1.0.0.ss-remove-not-a-guid"),
            Path.Combine(packageRoot, "1.0.0.ss-remove-" + Guid.NewGuid().ToString("N")[1..]),
            Path.Combine(packageRoot, ".ss-remove-" + Guid.NewGuid().ToString("N")),
        };
        foreach (var dir in keep.Append(leftover))
        {
            Directory.CreateDirectory(Path.Combine(dir, "bin"));
            await File.WriteAllTextAsync(Path.Combine(dir, "bin", "file.txt"), "x");
        }

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest);

        Assert.Contains(result.Deleted, deleted => deleted.Path == leftover);
        Assert.False(Directory.Exists(leftover));
        Assert.All(keep, dir => Assert.True(File.Exists(Path.Combine(dir, "bin", "file.txt"))));
        Assert.True(File.Exists(Path.Combine(packageRoot, "1.0.0", "mediamtx.exe")));
    }

    [Fact]
    public async Task TheInstallHookNeverReadsToolFilesOrChecksTheCurrentFolder()
    {
        var paths = Paths("StreamStudio");
        InstallTool(paths.ToolsDir, _package, "new", recordedHash: Sha("different"));
        var renamed = Path.Combine(_root, "StreamStudio.ABC123def456GHI7");
        InstallTool(Path.Combine(renamed, "tools"), _package, "old");
        var hashes = 0;

        var result = await ToolDataMigration.MigrateForTestsAsync(paths, _manifest, includeRenamedVelopackSiblings: true, startup: false, hashFile: CountingHasher(() => hashes++));

        Assert.Equal(0, hashes);
        Assert.Contains(result.Deleted, deleted => deleted.Path == Path.Combine(renamed, "tools"));
        Assert.Empty(result.CheckedOk);
        Assert.True(File.Exists(Path.Combine(paths.ToolsDir, "mediamtx", "1.0.0", "mediamtx.exe")));
    }

    [Fact]
    public void TheLogSaysWhatHappenedWithPathsAndCounts()
    {
        var result = new ToolDataMigrationResult { Elapsed = TimeSpan.FromMilliseconds(12) };
        result.Moved.Add((@"C:\Old\tools", @"C:\New\tools"));
        result.Deleted.Add((@"C:\New\tools\ffmpeg\2.0.0", "installed.json is for another version"));
        result.CheckedOk.Add(@"C:\New\tools\mediamtx\1.0.0");
        result.SkippedInUse.Add((@"C:\New\tools\obs\32.2.2", @"bin\64bit\obs.dll is open in another program"));
        result.SkippedCouldNotCheck.Add((@"C:\New\tools\mediamtx\2.0.0", "installed.json couldn't be read: in use"));
        result.Failed.Add((@"C:\New\tools\ffmpeg\2.0.0.ss-remove-x", "Access is denied."));
        var logger = new CaptureLogger();

        ToolDataMigration.Log(result, logger);

        Assert.Contains(logger.Lines, line => line.Level == LogLevel.Information && line.Message.Contains(@"moved C:\Old\tools to C:\New\tools", StringComparison.Ordinal));
        Assert.Contains(logger.Lines, line => line.Level == LogLevel.Information && line.Message.Contains(@"deleted C:\New\tools\ffmpeg\2.0.0", StringComparison.Ordinal));
        Assert.Contains(logger.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains(@"C:\New\tools\obs\32.2.2", StringComparison.Ordinal));
        Assert.Contains(logger.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains(@"C:\New\tools\mediamtx\2.0.0", StringComparison.Ordinal));
        Assert.Contains(logger.Lines, line => line.Level == LogLevel.Warning && line.Message.Contains(@"C:\New\tools\ffmpeg\2.0.0.ss-remove-x", StringComparison.Ordinal));
        Assert.Equal(
            "Startup tools check finished: 1 moved, 1 deleted, 2 skipped, 1 failed, 1 OK (12 ms).",
            Assert.Single(logger.Lines, line => line.Message.StartsWith("Startup tools check finished", StringComparison.Ordinal)).Message);

        var secondLaunch = new CaptureLogger();
        ToolDataMigration.Log(new ToolDataMigrationResult { NotOwner = true }, secondLaunch);

        Assert.Contains("another copy", Assert.Single(secondLaunch.Lines).Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private AppPaths Paths(string installName) => AppPaths.ForVelopackRoot(Path.Combine(_root, installName), Path.Combine(_root, "roaming"));

    private static string InstallTool(string toolsRoot, ToolPackage package, string contents, string? recordedHash = null)
    {
        var dir = Path.Combine(toolsRoot, package.Id, package.Version);
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, package.Entries[0].OutputName);
        File.WriteAllText(exe, contents);
        var installed = new InstalledTool(
            package.Version,
            package.ZipSha256,
            new Dictionary<string, string> { [package.Entries[0].OutputName] = recordedHash ?? Sha(contents) },
            DateTimeOffset.UtcNow,
            new Dictionary<string, long> { [package.Entries[0].OutputName] = new FileInfo(exe).Length });
        File.WriteAllText(Path.Combine(dir, "installed.json"), JsonSerializer.Serialize(installed, StudioJson.File));
        return exe;
    }

    private static string Sha(string text) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static void RewriteInstalled(string dir, Func<InstalledTool, InstalledTool> change)
    {
        var path = Path.Combine(dir, "installed.json");
        var installed = JsonSerializer.Deserialize<InstalledTool>(File.ReadAllBytes(path), StudioJson.File)!;
        File.WriteAllText(path, JsonSerializer.Serialize(change(installed), StudioJson.File));
    }

    private static Func<string, CancellationToken, Task<string>> CountingHasher(Action counted) => async (path, cancellationToken) =>
    {
        counted();
        return Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, cancellationToken))).ToLowerInvariant();
    };

    /// <summary>Stands in for the copy of Stream Studio that's already open: it holds the lock on its own thread.</summary>
    private sealed class OpenCopy : IDisposable
    {
        private readonly ManualResetEventSlim _holding = new();
        private readonly ManualResetEventSlim _close = new();
        private readonly Thread _thread;

        public OpenCopy(string lockName)
        {
            _thread = new Thread(() =>
            {
                using var mutex = new Mutex(initiallyOwned: true, lockName, out _);
                _holding.Set();
                _close.Wait();
                mutex.ReleaseMutex();
            })
            { IsBackground = true };
            _thread.Start();
            Assert.True(_holding.Wait(TimeSpan.FromSeconds(10)));
        }

        public void Dispose()
        {
            _close.Set();
            Assert.True(_thread.Join(TimeSpan.FromSeconds(10)));
        }
    }

    private sealed class CaptureLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add((logLevel, formatter(state, exception)));
    }

    private sealed class EmptyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private sealed class FakeRunner : IToolProcessRunner
    {
        public Task<ToolProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromResult(new ToolProcessResult(0, "v1.0.0"));
    }
}
