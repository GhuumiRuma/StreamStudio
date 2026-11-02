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
    private readonly HttpClient _http;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ToolsManager> _logger;
    private readonly ToolManifest _manifest;
    private readonly IToolProcessRunner _runner;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private ToolSnapshot _snapshot;
    private volatile bool _engineInstalling;

    public ToolsManager(AppPaths paths, ISettingsService settings, HttpClient http, TimeProvider timeProvider, ILogger<ToolsManager> logger, HelperProcesses? helpers = null)
        : this(paths, settings, http, timeProvider, logger, ToolManifest.CreateDefault(), new ProcessToolRunner(helpers))
    {
    }

    internal ToolsManager(AppPaths paths, ISettingsService settings, HttpClient http, TimeProvider timeProvider, ILogger<ToolsManager> logger, ToolManifest manifest, IToolProcessRunner runner)
    {
        _paths = paths;
        _settings = settings;
        _http = http;
        _timeProvider = timeProvider;
        _logger = logger;
        _manifest = manifest;
        _runner = runner;
        _http.DefaultRequestHeaders.UserAgent.Clear();
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("StreamStudio", typeof(ToolsManager).Assembly.GetName().Version?.ToString() ?? "0.1.0"));
        _snapshot = CreateQuickSnapshot(null);
    }

    public string? MediaMtxPath => _snapshot.MediaMtxPath;
    public string? FfmpegPath => _snapshot.FfmpegPath;
    public string? FfprobePath => _snapshot.FfprobePath;
    public bool IsReady => _snapshot.IsReady;
    public string? EngineRuntimeDirectory => _snapshot.EngineRuntimeDirectory;
    public ToolsStatus Status => _snapshot.Status;

    /// <summary>Game capture's pinned files (tests use made-up ones).</summary>
    internal IReadOnlyList<GameCaptureFile> GameCaptureFileSet { get; init; } = GameCaptureFilePins.Files;

    private ToolPackage? EnginePackage => _manifest.Packages.FirstOrDefault(p => p.Id == ToolManifest.EngineId);

    public IReadOnlyList<ToolLicense> Licenses => _manifest.Packages.Select(p =>
    {
        var license = Path.Combine(GetInstallDir(p), "LICENSE");
        return new ToolLicense(p.DisplayName, p.Version, p.LicenseName, File.Exists(license) ? license : null, p.SourceUrl, p.HomepageUrl);
    }).ToList();

    public event EventHandler? Changed;

    public async Task InstallAsync(IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var withEngine = _settings.Current.VideoEngine == VideoEngineKind.BuiltIn && EnginePackage is not null;
            _engineInstalling = withEngine;
            SetSnapshot(_snapshot with { Status = _snapshot.Status with { State = ToolsState.Installing, Error = null, EngineState = withEngine ? ToolsState.Installing : _snapshot.Status.EngineState } });
            try
            {
                var custom = await CheckCustomSavedAsync(cancellationToken).ConfigureAwait(false);
                var packages = _manifest.Packages.Where(p => p.Id == "mediamtx" || (p.Id == "ffmpeg" && !custom.Ok)).ToList();
                CheckDisk((packages.Sum(p => p.Length) + (withEngine ? EnginePackage!.Length : 0)) * 3);
                foreach (var package in packages)
                {
                    if (await VerifyInstalledAsync(package, quick: false, cancellationToken).ConfigureAwait(false))
                    {
                        continue;
                    }

                    await DownloadAndInstallAsync(package, progress, cancellationToken).ConfigureAwait(false);
                }

                await RefreshCoreAsync(checkHashes: true, checkCustom: true, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _engineInstalling = false;
                SetSnapshot(CreateQuickSnapshot(null));
                throw;
            }
            catch (ToolFriendlyException ex)
            {
                SetFailed(ex.FriendlyMessage);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Tool installation failed.");
                SetFailed("Couldn't download FFmpeg — check your internet connection and try again.");
            }

            if (withEngine)
            {
                await InstallEngineCoreAsync(progress, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _engineInstalling = false;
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
            _engineInstalling = false;
            _operationGate.Release();
        }
    }

    private async Task InstallEngineCoreAsync(IProgress<ToolInstallProgress>? progress, CancellationToken cancellationToken)
    {
        if (EnginePackage is not { } package)
        {
            return;
        }

        _engineInstalling = true;
        SetSnapshot(WithEngine(_snapshot, installed: false, error: null));
        string? error = null;
        try
        {
            if (!await VerifyInstalledAsync(package, quick: false, cancellationToken).ConfigureAwait(false))
            {
                CheckDisk(package.Length * 3);
                await DownloadAndInstallAsync(package, progress, cancellationToken).ConfigureAwait(false);
                DeleteOtherVersions(package);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _engineInstalling = false;
            SetSnapshot(WithEngine(_snapshot, VerifyInstalledQuick(package), null));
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

        _engineInstalling = false;
        var installed = await VerifyInstalledAsync(package, quick: true, cancellationToken).ConfigureAwait(false);
        SetSnapshot(WithEngine(_snapshot, installed, error ?? (installed ? null : "The video engine couldn't be installed. Please try again.")));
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
                var hash = await ComputeHashAsync(zipPath, cancellationToken).ConfigureAwait(false);
                var package = _manifest.Packages.FirstOrDefault(p => string.Equals(p.ZipSha256, hash, StringComparison.OrdinalIgnoreCase));
                if (package is null)
                {
                    SetFailed(EnginePackage is null
                        ? "That zip isn't one of the supported releases. Download mediamtx_v1.21.1_windows_amd64.zip or ffmpeg-9.0.2-essentials_build.zip from the links shown."
                        : "That zip isn't one of the supported releases. Download mediamtx_v1.21.1_windows_amd64.zip, ffmpeg-9.0.2-essentials_build.zip or (for the built-in video engine) OBS-Studio-32.2.2-Windows-x64.zip from the links shown.");
                    return;
                }

                progress?.Report(new ToolInstallProgress("Checking the download", length, package.Length));
                if (package.Id == ToolManifest.EngineId)
                {
                    _engineInstalling = true;
                    SetSnapshot(WithEngine(_snapshot, installed: false, error: null));
                    try
                    {
                        await InstallFromZipAsync(package, zipPath, progress, cancellationToken).ConfigureAwait(false);
                        DeleteOtherVersions(package);
                    }
                    catch (ToolFriendlyException ex)
                    {
                        _engineInstalling = false;
                        SetSnapshot(WithEngine(_snapshot, VerifyInstalledQuick(package), ex.FriendlyMessage));
                        return;
                    }
                    finally
                    {
                        _engineInstalling = false;
                    }
                }
                else
                {
                    await InstallFromZipAsync(package, zipPath, progress, cancellationToken).ConfigureAwait(false);
                }

                await RefreshCoreAsync(checkHashes: true, checkCustom: true, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _engineInstalling = false;
                SetSnapshot(CreateQuickSnapshot(null));
                throw;
            }
            catch (ToolFriendlyException ex)
            {
                SetFailed(ex.FriendlyMessage);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidDataException)
            {
                _logger.LogWarning(ex, "Could not import a tools zip.");
                SetFailed("Couldn't open that zip — it may be in use by another program.");
            }
        }
        finally
        {
            _engineInstalling = false;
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
                await RefreshCoreAsync(checkHashes: false, checkCustom: false, cancellationToken).ConfigureAwait(false);
                return new CustomFfmpegCheck(true, null, []);
            }

            var check = await CheckFfmpegAsync(ffmpegPath, cancellationToken).ConfigureAwait(false);
            if (check.Ok)
            {
                _settings.Update(s => s.Tools.CustomFfmpegPath = ffmpegPath);
                await RefreshCoreAsync(checkHashes: false, checkCustom: true, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                SetFailed(check.Problems.FirstOrDefault() ?? "This FFmpeg can't be used. Pick a different ffmpeg.exe.");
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
                if (File.Exists(full) && !full.StartsWith(Path.GetFullPath(_paths.ToolsDir), StringComparison.OrdinalIgnoreCase))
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
            await RefreshCoreAsync(checkHashes, checkCustom: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task RefreshCoreAsync(bool checkHashes, bool checkCustom, CancellationToken cancellationToken)
    {
        var media = _manifest.Packages.FirstOrDefault(p => p.Id == "mediamtx");
        var ffmpeg = _manifest.Packages.FirstOrDefault(p => p.Id == "ffmpeg");
        var mediaReady = media is not null && await VerifyInstalledAsync(media, !checkHashes, cancellationToken).ConfigureAwait(false);
        var ffmpegReady = ffmpeg is not null && await VerifyInstalledAsync(ffmpeg, !checkHashes, cancellationToken).ConfigureAwait(false);
        var custom = checkCustom ? await CheckCustomSavedAsync(cancellationToken).ConfigureAwait(false) : QuickCustomCheck();
        var snapshot = CreateSnapshot(media, ffmpeg, mediaReady, ffmpegReady, custom, null);

        if (checkHashes && ((media is not null && !mediaReady && Directory.Exists(GetInstallDir(media))) || (ffmpeg is not null && !ffmpegReady && Directory.Exists(GetInstallDir(ffmpeg)))))
        {
            var error = ffmpeg is not null && !ffmpegReady && Directory.Exists(GetInstallDir(ffmpeg))
                ? "FFmpeg looks damaged. Click Repair to download it again."
                : "MediaMTX looks damaged. Click Repair to download it again.";
            snapshot = snapshot with { Status = snapshot.Status with { State = ToolsState.Failed, Error = error } };
        }
        else if (!custom.Ok && custom.Problems.Count > 0)
        {
            snapshot = snapshot with { Status = snapshot.Status with { Error = custom.Problems[0] } };
        }

        // The engine's runtime is about 330 MB, so startup only checks that every file is there with the right size;
        // installing and Repair check the fingerprints.
        if (EnginePackage is { } engine)
        {
            var engineReady = await VerifyInstalledAsync(engine, quick: true, cancellationToken).ConfigureAwait(false);
            var damaged = !engineReady && File.Exists(Path.Combine(GetInstallDir(engine), "installed.json"));
            snapshot = WithEngine(snapshot, engineReady, damaged ? "The video engine looks damaged. Click Repair to download it again." : null);
        }

        SetSnapshot(snapshot);
    }

    private ToolSnapshot CreateQuickSnapshot(string? error)
    {
        var media = _manifest.Packages.FirstOrDefault(p => p.Id == "mediamtx");
        var ffmpeg = _manifest.Packages.FirstOrDefault(p => p.Id == "ffmpeg");
        var mediaReady = media is not null && VerifyInstalledQuick(media);
        var ffmpegReady = ffmpeg is not null && VerifyInstalledQuick(ffmpeg);
        var snapshot = CreateSnapshot(media, ffmpeg, mediaReady, ffmpegReady, QuickCustomCheck(), error);
        return EnginePackage is { } engine ? WithEngine(snapshot, VerifyInstalledQuick(engine), null) : snapshot;
    }

    /// <summary>Fills in the built-in engine's part of a snapshot.</summary>
    private ToolSnapshot WithEngine(ToolSnapshot snapshot, bool installed, string? error)
    {
        var package = EnginePackage;
        var state = _engineInstalling ? ToolsState.Installing
            : error is not null ? ToolsState.Failed
            : installed ? ToolsState.Ready
            : ToolsState.NotInstalled;
        return snapshot with
        {
            EngineRuntimeDirectory = installed && !_engineInstalling && package is not null ? GetInstallDir(package) : null,
            Status = snapshot.Status with
            {
                EngineState = state,
                EngineVersion = installed && package is not null ? package.Version : null,
                EngineError = _engineInstalling ? null : error,
            },
        };
    }

    private ToolSnapshot CreateSnapshot(ToolPackage? media, ToolPackage? ffmpeg, bool mediaReady, bool ffmpegReady, CustomFfmpegCheck custom, string? error)
    {
        var customPath = _settings.Current.Tools.CustomFfmpegPath;
        var customReady = custom.Ok;
        var mediaPath = mediaReady && media is not null ? Path.Combine(GetInstallDir(media), "mediamtx.exe") : null;
        var downloadedFfmpeg = ffmpegReady && ffmpeg is not null ? Path.Combine(GetInstallDir(ffmpeg), "ffmpeg.exe") : null;
        var downloadedFfprobe = ffmpegReady && ffmpeg is not null ? Path.Combine(GetInstallDir(ffmpeg), "ffprobe.exe") : null;
        var ffmpegPath = customReady && !string.IsNullOrWhiteSpace(customPath) ? customPath : downloadedFfmpeg;
        var ffprobePath = downloadedFfprobe;
        if (customReady && !string.IsNullOrWhiteSpace(customPath))
        {
            var probe = Path.Combine(Path.GetDirectoryName(customPath)!, "ffprobe.exe");
            if (File.Exists(probe)) ffprobePath = probe;
        }

        var ready = mediaReady && (ffmpegReady || customReady);
        var state = error is not null ? ToolsState.Failed : ready ? ToolsState.Ready : ToolsState.NotInstalled;
        var status = new ToolsStatus(state, mediaReady && media is not null ? media.Version : null, customReady ? custom.Version : (ffmpegReady && ffmpeg is not null ? ffmpeg.Version : null), customReady, error);
        return new ToolSnapshot(status, mediaPath, ffmpegPath, ffprobePath, ready);
    }

    private CustomFfmpegCheck QuickCustomCheck()
    {
        var custom = _settings.Current.Tools.CustomFfmpegPath;
        if (string.IsNullOrWhiteSpace(custom)) return new CustomFfmpegCheck(false, null, []);
        return File.Exists(custom)
            ? new CustomFfmpegCheck(true, null, [])
            : new CustomFfmpegCheck(false, null, ["The custom FFmpeg path no longer exists. Stream Studio will use the downloaded copy instead."]);
    }

    private async Task DownloadAndInstallAsync(ToolPackage package, IProgress<ToolInstallProgress>? progress, CancellationToken cancellationToken)
    {
        ThrowIfInUse(package);
        Directory.CreateDirectory(Path.Combine(_paths.ToolsDir, "downloads"));
        var partial = Path.Combine(_paths.ToolsDir, "downloads", package.Id + ".partial");
        try
        {
            progress?.Report(new ToolInstallProgress("Downloading " + package.DisplayName, 0, package.Length));
            using var response = await _http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var output = new FileStream(partial, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 64 * 1024, useAsync: true))
            {
                var buffer = new byte[128 * 1024];
                long done = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    done += read;
                    progress?.Report(new ToolInstallProgress("Downloading " + package.DisplayName, done, package.Length));
                }
            }

            await InstallFromZipAsync(package, partial, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDelete(partial);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException)
        {
            throw new ToolFriendlyException($"Couldn't download {package.DisplayName} — check your internet connection and try again.", ex);
        }
        finally
        {
            TryDelete(partial);
        }
    }

    private async Task InstallFromZipAsync(ToolPackage package, string zipPath, IProgress<ToolInstallProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new ToolInstallProgress("Checking the download", 0, package.Length));
        var info = new FileInfo(zipPath);
        if (info.Length != package.Length || !string.Equals(await ComputeHashAsync(zipPath, cancellationToken).ConfigureAwait(false), package.ZipSha256, StringComparison.OrdinalIgnoreCase))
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
            await TestPackageAsync(package, tempDir, cancellationToken).ConfigureAwait(false);
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(tempDir, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(tempDir, file);
                files[name] = await ComputeHashAsync(file, cancellationToken).ConfigureAwait(false);
                sizes[name] = new FileInfo(file).Length;
            }

            var installed = new InstalledTool(package.Version, package.ZipSha256, files, _timeProvider.GetUtcNow(), sizes);
            await File.WriteAllBytesAsync(Path.Combine(tempDir, "installed.json"), JsonSerializer.SerializeToUtf8Bytes(installed, StudioJson.File), cancellationToken).ConfigureAwait(false);
            var finalDir = GetInstallDir(package);
            ThrowIfInUse(package);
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

                throw new ToolFriendlyException(InUseMessage(package), ex);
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
            await FetchGameCaptureFilesAsync(package, runtime, allowFullDownload, cancellationToken).ConfigureAwait(false);
            if (GameCaptureFiles.Check(runtime, GameCaptureFileSet) != GameCaptureFilesState.Ready)
            {
                _logger.LogWarning("Game capture's files still don't match after downloading them.");
                return false;
            }

            LogGameCaptureSignatures(runtime);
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

    /// <summary>
    /// Reads just the needed parts of the pinned OBS zip from the server (about 1 MB). If the server or a proxy won't
    /// send parts of files and the user asked, it downloads the whole zip instead, checks its fingerprint, and deletes it after.
    /// </summary>
    private async Task FetchGameCaptureFilesAsync(ToolPackage package, string runtimeDirectory, bool allowFullDownload, CancellationToken cancellationToken)
    {
        try
        {
            await using var remote = new HttpRangeStream(_http, new Uri(package.Url), package.Length);
            using var archive = await ZipArchive.CreateAsync(remote, ZipArchiveMode.Read, leaveOpen: true, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
            var written = await GameCaptureFiles.InstallFromArchiveAsync(archive, runtimeDirectory, GameCaptureFileSet, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Got game capture's files ({Count} written; {Kilobytes} KB downloaded in {Requests} requests).", written, remote.BytesFetched / 1024, remote.Requests);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (allowFullDownload && ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            _logger.LogInformation(ex, "Couldn't fetch just game capture's files; downloading the whole engine package instead.");
        }

        CheckDisk(package.Length * 2);
        Directory.CreateDirectory(Path.Combine(_paths.ToolsDir, "downloads"));
        var partial = Path.Combine(_paths.ToolsDir, "downloads", package.Id + "-game-capture.partial");
        try
        {
            using (var response = await _http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, useAsync: true);
                await input.CopyToAsync(output, 128 * 1024, cancellationToken).ConfigureAwait(false);
            }

            if (new FileInfo(partial).Length != package.Length || !string.Equals(await ComputeHashAsync(partial, cancellationToken).ConfigureAwait(false), package.ZipSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The engine package didn't match its fingerprint.");
            }

            using var archive = ZipFile.OpenRead(partial);
            var written = await GameCaptureFiles.InstallFromArchiveAsync(archive, runtimeDirectory, GameCaptureFileSet, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Got game capture's files from the full engine package ({Count} written).", written);
        }
        finally
        {
            TryDelete(partial);
        }
    }

    /// <summary>Notes in the log whether the files carry a valid code signature (their pinned fingerprints already match).</summary>
    private void LogGameCaptureSignatures(string runtimeDirectory)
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
        var fullRoot = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var destination = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!destination.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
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

    private static string InUseMessage(ToolPackage package) => package.Id == ToolManifest.EngineId
        ? "The video engine is still running, so it couldn't be replaced. Restart Stream Studio, then click Repair."
        : "Stop the stream first, then click Repair.";

    /// <summary>
    /// Windows lets a folder be renamed or partly deleted while programs run from it, so replacing it then would pull
    /// files out from under MediaMTX, FFmpeg or the engine. A running program or loaded DLL can't be opened exclusively.
    /// </summary>
    private void ThrowIfInUse(ToolPackage package)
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

    private async Task TestPackageAsync(ToolPackage package, string dir, CancellationToken cancellationToken)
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
                ? await _runner.RunAsync(exe, ["--version"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false)
                : await _runner.RunAsync(exe, ["-version"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            var output = package.Id == "ffmpeg" ? result.Output.Split('\n').FirstOrDefault() ?? string.Empty : result.Output;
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

    private bool VerifyInstalledQuick(ToolPackage package)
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
    private async Task<bool> VerifyInstalledAsync(ToolPackage package, bool quick, CancellationToken cancellationToken)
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

    /// <summary>Removes older engine runtimes (about 330 MB each) and leftovers from interrupted installs.</summary>
    private void DeleteOtherVersions(ToolPackage package)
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

    private async Task<CustomFfmpegCheck> CheckCustomSavedAsync(CancellationToken cancellationToken)
    {
        var custom = _settings.Current.Tools.CustomFfmpegPath;
        if (string.IsNullOrWhiteSpace(custom)) return new CustomFfmpegCheck(false, null, []);
        if (!File.Exists(custom)) return new CustomFfmpegCheck(false, null, ["The custom FFmpeg path no longer exists. Stream Studio will use the downloaded copy instead."]);
        return await CheckFfmpegAsync(custom, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CustomFfmpegCheck> CheckFfmpegAsync(string path, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        if (!File.Exists(path)) return new CustomFfmpegCheck(false, null, ["Couldn't find that FFmpeg file. Pick ffmpeg.exe and try again."]);
        try
        {
            var version = await _runner.RunAsync(path, ["-version"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            var versionLine = version.Output.Split('\n').FirstOrDefault()?.Trim();
            var protocols = await _runner.RunAsync(path, ["-hide_banner", "-protocols"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            var encoders = await _runner.RunAsync(path, ["-hide_banner", "-encoders"], TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            if (!ContainsToken(protocols.Output, "rtmp")) problems.Add("This FFmpeg can't send RTMP streams.");
            if (!ContainsToken(protocols.Output, "rtmps")) problems.Add("This FFmpeg can't send RTMPS, which YouTube needs.");
            if (!ContainsToken(encoders.Output, "libx264")) problems.Add("This FFmpeg can't make H.264 streams with libx264.");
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

    private static bool ContainsToken(string text, string token) => text.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Any(p => string.Equals(p, token, StringComparison.OrdinalIgnoreCase));

    private static async Task<string> ComputeHashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private string GetInstallDir(ToolPackage package) => Path.Combine(_paths.ToolsDir, package.Id, package.Version);

    private void CheckDisk(long needed)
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

    private void SetFailed(string error) => SetSnapshot(_snapshot with { Status = _snapshot.Status with { State = ToolsState.Failed, Error = error } });

    private void SetSnapshot(ToolSnapshot snapshot)
    {
        _snapshot = snapshot;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}

internal sealed class ToolsStartupHostedService(ToolsManager manager) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _ = Task.Run(() => manager.RefreshFromDisk(checkHashes: true, stoppingToken), CancellationToken.None);
        return Task.CompletedTask;
    }
}

internal sealed record ToolSnapshot(ToolsStatus Status, string? MediaMtxPath, string? FfmpegPath, string? FfprobePath, bool IsReady, string? EngineRuntimeDirectory = null);
internal sealed class ToolFriendlyException(string friendlyMessage, Exception? inner = null) : Exception(friendlyMessage, inner) { public string FriendlyMessage { get; } = friendlyMessage; }

/// <param name="ZipEntry">A file in the zip, or a folder ending in "/" whose files are all unpacked (see <see cref="ToolPackage.KeepFolderFile"/>).</param>
/// <param name="OutputName">Where it goes, relative to the install folder.</param>
internal sealed record ToolEntry(string ZipEntry, string OutputName)
{
    public bool IsFolder => ZipEntry.EndsWith('/');
}

/// <param name="KeepFolderFile">For folder entries: which files (by path relative to the folder) to unpack. Null keeps all.</param>
internal sealed record ToolPackage(string Id, string DisplayName, string Version, string Url, long Length, string ZipSha256, IReadOnlyList<ToolEntry> Entries, string LicenseName, string SourceUrl, string HomepageUrl, Func<string, bool>? KeepFolderFile = null);

/// <param name="Sizes">File sizes when installed (missing in installs made before 0.3), for the quick check at startup.</param>
internal sealed record InstalledTool(string Version, string ZipSha256, Dictionary<string, string> Files, DateTimeOffset InstalledAt, Dictionary<string, long>? Sizes = null);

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

internal sealed record ToolProcessResult(int ExitCode, string Output);

internal interface IToolProcessRunner
{
    Task<ToolProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>Runs a tool's quick check (for example ffmpeg -version); the tool is tied to Stream Studio while it runs.</summary>
internal sealed class ProcessToolRunner(HelperProcesses? helpers = null) : IToolProcessRunner
{
    public async Task<ToolProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        var psi = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start the tool.");
        helpers?.Track(process, "tool check");
        var outputTask = process.StandardOutput.ReadToEndAsync(cts.Token);
        var errorTask = process.StandardError.ReadToEndAsync(cts.Token);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        return new ToolProcessResult(process.ExitCode, await outputTask.ConfigureAwait(false) + await errorTask.ConfigureAwait(false));
    }
}
