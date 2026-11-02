using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace StreamStudio.IntegrationTests.Tools;

public sealed class VelopackToolMigrationE2ETests : IDisposable
{
    private const string PackId = "SSUpdateTest040";

    /// <summary>Velopack logs here (the real folder, whatever LOCALAPPDATA says), so the test deletes the log it caused.</summary>
    private static readonly string VelopackLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "velopack", "velopack_" + PackId + ".log");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss040-tools-e2e-" + Guid.NewGuid().ToString("N"));
    private readonly List<int> _startedPids = [];
    private bool _velopackLogExisted = true;

    [Fact]
    public async Task SetupUpdateMovesDownloadedToolsOutOfTheVelopackRoot()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run Velopack update tests.");
        _velopackLogExisted = File.Exists(VelopackLog);
        var sourceProject = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "StreamStudio.VelopackUpdateTestApp", "StreamStudio.VelopackUpdateTestApp.csproj"));
        var toolPath = Path.Combine(Path.GetTempPath(), "ss040-tools-vpk");
        var stateRoot = Path.Combine(_root, "state");
        var installRoot = Path.Combine(_root, PackId);
        var fakeAppData = Path.Combine(_root, "fake-appdata");
        var fakeLocalAppData = Path.Combine(_root, "fake-localappdata");
        var dataRoot = Path.Combine(_root, PackId + "Data");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(fakeAppData);
        Directory.CreateDirectory(fakeLocalAppData);

        var environment = new Dictionary<string, string?>
        {
            ["SSUPDATE_TEST_STATE"] = stateRoot,
            ["APPDATA"] = fakeAppData,
            ["LOCALAPPDATA"] = fakeLocalAppData,
        };

        try
        {
            await EnsureVpkAsync(toolPath);
            var setup100 = await PackAsync(sourceProject, toolPath, "1.0.0");
            await RunAsync(setup100, ["--installto", installRoot, "-s", "-l", Path.Combine(_root, "install-100.log")], environment, TimeSpan.FromMinutes(2));
            await RunInstalledAppAsync(installRoot, environment);
            await WaitForFileAsync(Path.Combine(stateRoot, "started-1.0.0.txt"));
            var oldTools = Path.Combine(installRoot, "tools");
            Assert.True(File.Exists(Path.Combine(oldTools, "mediamtx", "1.21.1", "installed.json")));
            var firstCheck = await File.ReadAllLinesAsync(Path.Combine(stateRoot, "startup-check-1.0.0.txt"));
            Assert.Contains("notOwner=False", firstCheck);
            Assert.Contains("failed=0", firstCheck);

            var setup101 = await PackAsync(sourceProject, toolPath, "1.0.1");
            await RunAsync(setup101, ["--installto", installRoot, "-s", "-l", Path.Combine(_root, "install-101.log")], environment, TimeSpan.FromMinutes(2));
            await RunInstalledAppAsync(installRoot, environment);
            await WaitForFileAsync(Path.Combine(stateRoot, "started-1.0.1.txt"));

            var migratedDir = Path.Combine(dataRoot, "tools", "mediamtx", "1.21.1");
            Assert.True(File.Exists(Path.Combine(migratedDir, "installed.json")));
            Assert.True(InstalledHashesMatch(migratedDir));
            Assert.False(Directory.Exists(Path.Combine(installRoot, "tools")));
            Assert.False(Directory.Exists(Path.Combine(fakeLocalAppData, "StreamStudio")));
            Assert.False(Directory.Exists(Path.Combine(fakeAppData, "StreamStudio")));

            // The update's install hook moved the tools. The new version's first start only checked them, quickly
            // (MediaMTX was held so nothing else could read it), and kept them, so they aren't downloaded again.
            var check = await File.ReadAllLinesAsync(Path.Combine(stateRoot, "startup-check-1.0.1.txt"));
            Assert.Contains("notOwner=False", check);
            Assert.Contains("heldMediaMtx=True", check);
            Assert.Contains("moved=0", check);
            Assert.Contains("deleted=0", check);
            Assert.Contains("skipped=0", check);
            Assert.Contains("failed=0", check);
            Assert.Contains(check, line => line.StartsWith("ok=", StringComparison.Ordinal)
                && string.Equals(Path.GetFullPath(line[3..]), Path.GetFullPath(migratedDir), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await TryUninstallAsync(installRoot, environment);
            DeleteUninstallKey();
        }

        Assert.Null(Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + PackId));
    }

    public void Dispose()
    {
        foreach (var pid in _startedPids)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
        }

        // The uninstaller removes its own Update.exe a few seconds after it exits, so the folder can still be in use.
        var deadline = Stopwatch.StartNew();
        while (Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (deadline.Elapsed > TimeSpan.FromSeconds(20))
                {
                    break;
                }

                Thread.Sleep(500);
            }
        }

        // Last, once the uninstaller has finished removing itself, so nothing writes the log again.
        for (var attempt = 0; !_velopackLogExisted && attempt < 10 && File.Exists(VelopackLog); attempt++)
        {
            try
            {
                File.Delete(VelopackLog);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(500);
            }
        }
    }

    private async Task EnsureVpkAsync(string toolPath)
    {
        if (File.Exists(Path.Combine(toolPath, "vpk.exe")))
        {
            return;
        }

        await RunAsync("dotnet", ["tool", "install", "vpk", "--version", "1.2.158", "--tool-path", toolPath, "--verbosity", "quiet"], new Dictionary<string, string?>(), TimeSpan.FromMinutes(2));
    }

    private async Task<string> PackAsync(string sourceProject, string toolPath, string version)
    {
        var publishDir = Path.Combine(_root, "publish-" + version);
        var releasesDir = Path.Combine(_root, "releases-" + version);
        await RunAsync("dotnet", [
            "publish", sourceProject, "-c", "Release", "-o", publishDir,
            "/p:Version=" + version, "/p:AssemblyVersion=" + version + ".0", "/p:FileVersion=" + version + ".0",
        ], new Dictionary<string, string?>(), TimeSpan.FromMinutes(2));
        await RunAsync(Path.Combine(toolPath, "vpk.exe"), [
            "pack",
            "--packId", PackId,
            "--packVersion", version,
            "--packDir", publishDir,
            "--mainExe", PackId + ".exe",
            "--outputDir", releasesDir,
            "--packAuthors", "Stream Studio Tests",
            "--packTitle", "SS Update Test 040",
            "--shortcuts", "",
            "--delta", "None",
        ], new Dictionary<string, string?>(), TimeSpan.FromMinutes(2));
        return Path.Combine(releasesDir, PackId + "-win-Setup.exe");
    }

    private async Task TryUninstallAsync(string installRoot, IReadOnlyDictionary<string, string?> environment)
    {
        var update = Path.Combine(installRoot, "Update.exe");
        if (!File.Exists(update))
        {
            return;
        }

        try
        {
            await RunAsync(update, ["--uninstall", "-s"], environment, TimeSpan.FromMinutes(1));
        }
        catch
        {
        }
    }

    private async Task RunInstalledAppAsync(string installRoot, IReadOnlyDictionary<string, string?> environment)
    {
        var app = Path.Combine(installRoot, "current", PackId + ".exe");
        if (File.Exists(app))
        {
            await RunAsync(app, [], environment, TimeSpan.FromSeconds(30));
        }
    }

    private async Task RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string?> environment, TimeSpan timeout)
    {
        var info = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _root,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in environment)
        {
            info.Environment[key] = value;
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start " + fileName);
        _startedPids.Add(process.Id);
        using var cts = new CancellationTokenSource(timeout);
        var output = process.StandardOutput.ReadToEndAsync(cts.Token);
        var error = process.StandardError.ReadToEndAsync(cts.Token);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                using var byId = Process.GetProcessById(process.Id);
                byId.Kill(entireProcessTree: true);
            }
            catch
            {
            }

            throw;
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(fileName)} exited with {process.ExitCode}: {await output}{await error}");
        }
    }

    private static async Task WaitForFileAsync(string path)
    {
        var deadline = Stopwatch.StartNew();
        while (!File.Exists(path))
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(20))
            {
                throw new TimeoutException("Timed out waiting for " + path);
            }

            await Task.Delay(100);
        }
    }

    private static bool InstalledHashesMatch(string dir)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "installed.json")));
        foreach (var file in doc.RootElement.GetProperty("files").EnumerateObject())
        {
            var path = Path.Combine(dir, file.Name);
            var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            if (!string.Equals(actual, file.Value.GetString(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static void DeleteUninstallKey()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + PackId, throwOnMissingSubKey: false);
        }
        catch
        {
        }
    }
}
