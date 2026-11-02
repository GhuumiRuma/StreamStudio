using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StreamStudio.Core;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;
using Velopack;

var installRoot = FindInstallRoot();
var stateRoot = Environment.GetEnvironmentVariable("SSUPDATE_TEST_STATE") ?? Path.Combine(Path.GetTempPath(), "ss040-tools-velopack-state");
var roamingRoot = Path.Combine(stateRoot, "roaming");
var paths = AppPaths.ForVelopackRoot(installRoot, roamingRoot);

VelopackApp.Build()
    .OnAfterInstallFastCallback(_ => { ToolDataMigration.MigrateAfterInstall(paths); })
    .OnBeforeUninstallFastCallback(_ => { ToolDataMigration.RemoveLocalDataForUninstall(paths); })
    .Run();

Directory.CreateDirectory(stateRoot);
var version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
WriteStartupCheck(RunStartupCheck(paths, stateRoot), Path.Combine(stateRoot, "startup-check-" + version + ".txt"));
if (version == "1.0.0")
{
    CreateFakeLegacyTools(Path.Combine(installRoot, "tools"));
}

File.WriteAllText(Path.Combine(stateRoot, "started-" + version + ".txt"), installRoot);
return 0;

// Stream Studio's start-up tools check, which runs once the opening copy holds the single-instance lock.
static (ToolDataMigrationResult Check, bool HeldMediaMtx) RunStartupCheck(AppPaths paths, string stateRoot)
{
    var lockName = "Local\\SSUpdateTest040-" + Sha(Encoding.UTF8.GetBytes(stateRoot.ToUpperInvariant()))[..16];
    using var singleInstanceLock = new Mutex(initiallyOwned: true, lockName, out var ownsLock);

    // Nothing else can open the moved MediaMTX while it's held like this, so the check can't have read it.
    var mediaMtx = Path.Combine(paths.ToolsDir, "mediamtx", "1.21.1", "mediamtx.exe");
    var held = File.Exists(mediaMtx) ? new FileStream(mediaMtx, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
    try
    {
        return (ToolDataMigration.CheckAtStartup(paths, singleInstanceLock), held is not null);
    }
    finally
    {
        held?.Dispose();
        if (ownsLock)
        {
            singleInstanceLock.ReleaseMutex();
        }
    }
}

static void WriteStartupCheck((ToolDataMigrationResult Check, bool HeldMediaMtx) run, string file)
{
    var (check, heldMediaMtx) = run;
    var lines = new List<string>
    {
        "notOwner=" + check.NotOwner,
        "heldMediaMtx=" + heldMediaMtx,
        "moved=" + check.Moved.Count,
        "deleted=" + check.Deleted.Count,
        "skipped=" + check.SkippedCount,
        "failed=" + check.Failed.Count,
    };
    lines.AddRange(check.CheckedOk.Select(path => "ok=" + path));
    File.WriteAllLines(file, lines);
}

static string FindInstallRoot()
{
    var dir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    if (Path.GetFileName(dir).Equals("current", StringComparison.OrdinalIgnoreCase))
    {
        return Path.GetDirectoryName(dir)!;
    }

    return dir;
}

static void CreateFakeLegacyTools(string toolsRoot)
{
    const string version = "1.21.1";
    const string zipSha256 = "faa97974861eb75a68b5aa326c78e7e7a6f670b5ef191bace78e715130381f23";
    var dir = Path.Combine(toolsRoot, "mediamtx", version);
    Directory.CreateDirectory(dir);
    Write(Path.Combine(dir, "mediamtx.exe"), "fake mediamtx");
    Write(Path.Combine(dir, "LICENSE"), "fake license");
    var files = Directory.EnumerateFiles(dir)
        .ToDictionary(path => Path.GetFileName(path), path => Sha(File.ReadAllBytes(path)), StringComparer.Ordinal);
    var sizes = Directory.EnumerateFiles(dir)
        .ToDictionary(path => Path.GetFileName(path), path => new FileInfo(path).Length, StringComparer.Ordinal);
    var installed = new { version, zipSha256, files, installedAt = DateTimeOffset.UtcNow, sizes };
    File.WriteAllText(Path.Combine(dir, "installed.json"), JsonSerializer.Serialize(installed, StudioJson.File));
}

static void Write(string path, string contents)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, contents);
}

static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
