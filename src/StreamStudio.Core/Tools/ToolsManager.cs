using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Processes;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Engine.Contracts.GameCapture;

namespace StreamStudio.Core.Tools;

internal sealed class ToolsManager : IToolsManager
{
    private readonly AppPaths _paths;
    private readonly ISettingsService _settings;
    private readonly ILogger<ToolsManager> _logger;
    private readonly ToolManifest _manifest;
    private readonly ToolVerifier _verifier;
    private readonly ToolStatusTracker _status;
    private readonly ToolInstaller _installer;
    private readonly ToolDownloader _downloader;
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    public ToolsManager(AppPaths paths, ISettingsService settings, HttpClient http, TimeProvider timeProvider, ILogger<ToolsManager> logger, HelperProcesses? helpers = null)
        : this(paths, settings, http, timeProvider, logger, ToolManifest.CreateDefault(), new ProcessToolRunner(helpers))
    {
    }

    internal ToolsManager(AppPaths paths, ISettingsService settings, HttpClient http, TimeProvider timeProvider, ILogger<ToolsManager> logger, ToolManifest manifest, IToolProcessRunner runner)
    {
        _paths = paths;
        _settings = settings;
        _logger = logger;
        _manifest = manifest;
        _verifier = new ToolVerifier(paths, settings, runner);
        _installer = new ToolInstaller(paths, timeProvider, logger, _verifier, () => GameCaptureFileSet);
        _downloader = new ToolDownloader(paths, http, logger, _verifier, _installer, () => GameCaptureFileSet);
        http.DefaultRequestHeaders.UserAgent.Clear();
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("StreamStudio", typeof(ToolsManager).Assembly.GetName().Version?.ToString() ?? "0.1.0"));
        _status = new ToolStatusTracker(manifest, settings, _verifier, () => Changed?.Invoke(this, EventArgs.Empty));
    }

    public string? MediaMtxPath => _status.Snapshot.MediaMtxPath;
    public string? FfmpegPath => _status.Snapshot.FfmpegPath;
    public string? FfprobePath => _status.Snapshot.FfprobePath;
    public bool IsReady => _status.Snapshot.IsReady;
    public string? EngineRuntimeDirectory => _status.Snapshot.EngineRuntimeDirectory;
    public ToolsStatus Status => _status.Snapshot.Status;

    /// <summary>Game capture's pinned files (tests use made-up ones).</summary>
    internal IReadOnlyList<GameCaptureFile> GameCaptureFileSet { get; init; } = GameCaptureFilePins.Files;

    private ToolPackage? EnginePackage => _manifest.Packages.FirstOrDefault(p => p.Id == ToolManifest.EngineId);

    public IReadOnlyList<ToolLicense> Licenses => _manifest.Packages.Select(p =>
    {
        var license = Path.Combine(_verifier.GetInstallDir(p), "LICENSE");
        return new ToolLicense(p.DisplayName, p.Version, p.LicenseName, File.Exists(license) ? license : null, p.SourceUrl, p.HomepageUrl);
    }).ToList();

    public event EventHandler? Changed;

    public async Task InstallAsync(IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var withEngine = _settings.Current.VideoEngine == VideoEngineKind.BuiltIn && EnginePackage is not null;
            _status.EngineInstalling = withEngine;
            _status.SetSnapshot(_status.Snapshot with { Status = _status.Snapshot.Status with { State = ToolsState.Installing, Error = null, EngineState = withEngine ? ToolsState.Installing : _status.Snapshot.Status.EngineState } });
            try
            {
                var custom = await _verifier.CheckCustomSavedAsync(cancellationToken).ConfigureAwait(false);
                var packages = _manifest.Packages.Where(p => p.Id == "mediamtx" || (p.Id == "ffmpeg" && !custom.Ok)).ToList();
                _installer.CheckDisk((packages.Sum(p => p.Length) + (withEngine ? EnginePackage!.Length : 0)) * 3);
                foreach (var package in packages)
                {
                    if (await _verifier.VerifyInstalledAsync(package, quick: false, cancellationToken).ConfigureAwait(false))
                    {
                        continue;
                    }

                    await _downloader.DownloadAndInstallAsync(package, progress, cancellationToken).ConfigureAwait(false);
                }

                await _status.RefreshCoreAsync(checkHashes: true, checkCustom: true, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _status.EngineInstalling = false;
                _status.SetSnapshot(_status.CreateQuickSnapshot(null));
                throw;
            }
            catch (ToolFriendlyException ex)
            {
                _status.SetFailed(ex.FriendlyMessage);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Tool installation failed.");
                _status.SetFailed("Couldn't download FFmpeg — check your internet connection and try again.");
            }

            if (withEngine)
            {
                await InstallEngineCoreAsync(progress, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _status.EngineInstalling = false;
            _operationGate.Release();
        }
    }

    public async Task InstallEngineAsync(IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await InstallEngineCoreAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _status.EngineInstalling = false;
            _operationGate.Release();
        }
    }

    private async Task InstallEngineCoreAsync(IProgress<ToolInstallProgress>? progress, CancellationToken cancellationToken)
    {
        if (EnginePackage is not { } package)
        {
            return;
        }

        _status.EngineInstalling = true;
        _status.SetSnapshot(_status.WithEngine(_status.Snapshot, installed: false, error: null));
        string? error = null;
        try
        {
            if (!await _verifier.VerifyInstalledAsync(package, quick: false, cancellationToken).ConfigureAwait(false))
            {
                _installer.CheckDisk(package.Length * 3);
                await _downloader.DownloadAndInstallAsync(package, progress, cancellationToken).ConfigureAwait(false);
                _installer.DeleteOtherVersions(package);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _status.EngineInstalling = false;
            _status.SetSnapshot(_status.WithEngine(_status.Snapshot, _verifier.VerifyInstalledQuick(package), null));
            throw;
        }
        catch (ToolFriendlyException ex)
        {
            error = ex.FriendlyMessage;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Video engine installation failed.");
            error = "Couldn't download the video engine — check your internet connection and try again.";
        }

        _status.EngineInstalling = false;
        var installed = await _verifier.VerifyInstalledAsync(package, quick: true, cancellationToken).ConfigureAwait(false);
        _status.SetSnapshot(_status.WithEngine(_status.Snapshot, installed, error ?? (installed ? null : "The video engine couldn't be installed. Please try again.")));
    }

    public async Task ImportZipAsync(string zipPath, IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            try
            {
                var length = new FileInfo(zipPath).Length;
                progress?.Report(new ToolInstallProgress("Checking the download", 0, length));
                var hash = await ToolVerifier.ComputeHashAsync(zipPath, cancellationToken).ConfigureAwait(false);
                var package = _manifest.Packages.FirstOrDefault(p => string.Equals(p.ZipSha256, hash, StringComparison.OrdinalIgnoreCase));
                if (package is null)
                {
                    _status.SetFailed(EnginePackage is null
                        ? "That zip isn't one of the supported releases. Download mediamtx_v1.21.1_windows_amd64.zip or ffmpeg-9.0.2-essentials_build.zip from the links shown."
                        : "That zip isn't one of the supported releases. Download mediamtx_v1.21.1_windows_amd64.zip, ffmpeg-9.0.2-essentials_build.zip or (for the built-in video engine) OBS-Studio-32.2.2-Windows-x64.zip from the links shown.");
                    return;
                }

                progress?.Report(new ToolInstallProgress("Checking the download", length, package.Length));
                if (package.Id == ToolManifest.EngineId)
                {
                    _status.EngineInstalling = true;
                    _status.SetSnapshot(_status.WithEngine(_status.Snapshot, installed: false, error: null));
                    try
                    {
                        await _installer.InstallFromZipAsync(package, zipPath, progress, cancellationToken).ConfigureAwait(false);
                        _installer.DeleteOtherVersions(package);
                    }
                    catch (ToolFriendlyException ex)
                    {
                        _status.EngineInstalling = false;
                        _status.SetSnapshot(_status.WithEngine(_status.Snapshot, _verifier.VerifyInstalledQuick(package), ex.FriendlyMessage));
                        return;
                    }
                    finally
                    {
                        _status.EngineInstalling = false;
                    }
                }
                else
                {
                    await _installer.InstallFromZipAsync(package, zipPath, progress, cancellationToken).ConfigureAwait(false);
                }

                await _status.RefreshCoreAsync(checkHashes: true, checkCustom: true, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _status.EngineInstalling = false;
                _status.SetSnapshot(_status.CreateQuickSnapshot(null));
                throw;
            }
            catch (ToolFriendlyException ex)
            {
                _status.SetFailed(ex.FriendlyMessage);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidDataException)
            {
                _logger.LogWarning(ex, "Could not import a tools zip.");
                _status.SetFailed("Couldn't open that zip — it may be in use by another program.");
            }
        }
        finally
        {
            _status.EngineInstalling = false;
            _operationGate.Release();
        }
    }

    public async Task<CustomFfmpegCheck> SetCustomFfmpegAsync(string? ffmpegPath, CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (string.IsNullOrWhiteSpace(ffmpegPath))
            {
                _settings.Update(s => s.Tools.CustomFfmpegPath = null);
                await _status.RefreshCoreAsync(checkHashes: false, checkCustom: false, cancellationToken).ConfigureAwait(false);
                return new CustomFfmpegCheck(true, null, []);
            }

            var check = await _verifier.CheckFfmpegAsync(ffmpegPath, cancellationToken).ConfigureAwait(false);
            if (check.Ok)
            {
                _settings.Update(s => s.Tools.CustomFfmpegPath = ffmpegPath);
                await _status.RefreshCoreAsync(checkHashes: false, checkCustom: true, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _status.SetFailed(check.Problems.FirstOrDefault() ?? "This FFmpeg can't be used. Pick a different ffmpeg.exe.");
            }

            return check;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public IReadOnlyList<string> FindFfmpegCandidates()
    {
        var results = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                var cleaned = path.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(cleaned)) return;
                var full = Path.GetFullPath(cleaned);
                if (File.Exists(full) && !PathGuard.IsUnder(full, _paths.ToolsDir))
                {
                    results.Add(full);
                }
            }
            catch
            {
            }
        }

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            var cleaned = dir.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(cleaned)) Add(Path.Combine(cleaned, "ffmpeg.exe"));
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe"));
        try
        {
            var winget = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(winget))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
                foreach (var file in Directory.EnumerateFiles(winget, "ffmpeg.exe", options).Take(50))
                {
                    if (file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) Add(file);
                }
            }
        }
        catch
        {
        }

        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey", "bin", "ffmpeg.exe"));
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(Path.Combine(user, "scoop", "shims", "ffmpeg.exe"));
        Add(Path.Combine(user, "scoop", "apps", "ffmpeg", "current", "bin", "ffmpeg.exe"));
        Add("C:\\ffmpeg\\bin\\ffmpeg.exe");
        return results.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal async Task RefreshFromDisk(bool checkHashes, CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _status.RefreshCoreAsync(checkHashes, checkCustom: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async Task<bool> EnsureGameCaptureFilesAsync(bool allowFullDownload = false, CancellationToken cancellationToken = default)
    {
        var package = EnginePackage;
        if (package is null || string.IsNullOrEmpty(EngineRuntimeDirectory))
        {
            return false;
        }

        if (GameCaptureFiles.Check(EngineRuntimeDirectory, GameCaptureFileSet) == GameCaptureFilesState.Ready)
        {
            return true;
        }

        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var runtime = EngineRuntimeDirectory;
            if (string.IsNullOrEmpty(runtime))
            {
                return false;
            }

            var state = GameCaptureFiles.Check(runtime, GameCaptureFileSet);
            if (state == GameCaptureFilesState.Ready)
            {
                return true;
            }

            _logger.LogInformation("Getting game capture's files (they're {State}).", state == GameCaptureFilesState.Missing ? "not there yet" : "incomplete or damaged");
            await _downloader.FetchGameCaptureFilesAsync(package, runtime, allowFullDownload, cancellationToken).ConfigureAwait(false);
            if (GameCaptureFiles.Check(runtime, GameCaptureFileSet) != GameCaptureFilesState.Ready)
            {
                _logger.LogWarning("Game capture's files still don't match after downloading them.");
                return false;
            }

            _installer.LogGameCaptureSignatures(runtime);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't get game capture's files; game capture won't work until they're downloaded.");
            return false;
        }
        finally
        {
            _operationGate.Release();
        }
    }
}
