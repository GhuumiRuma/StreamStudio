using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Tools;

/// <summary>Holds what the tools look like right now and says when that changes.</summary>
internal sealed class ToolStatusTracker
{
    private readonly ToolManifest _manifest;
    private readonly ISettingsService _settings;
    private readonly ToolVerifier _verifier;
    private readonly Action _changed;
    private ToolSnapshot _snapshot;

    public ToolStatusTracker(ToolManifest manifest, ISettingsService settings, ToolVerifier verifier, Action changed)
    {
        _manifest = manifest;
        _settings = settings;
        _verifier = verifier;
        _changed = changed;
        _snapshot = CreateQuickSnapshot(null);
    }

    internal ToolSnapshot Snapshot => _snapshot;

    internal volatile bool EngineInstalling;

    private ToolPackage? EnginePackage => _manifest.Packages.FirstOrDefault(p => p.Id == ToolManifest.EngineId);

    internal async Task RefreshCoreAsync(bool checkHashes, bool checkCustom, CancellationToken cancellationToken)
    {
        var media = _manifest.Packages.FirstOrDefault(p => p.Id == "mediamtx");
        var ffmpeg = _manifest.Packages.FirstOrDefault(p => p.Id == "ffmpeg");
        var mediaReady = media is not null && await _verifier.VerifyInstalledAsync(media, !checkHashes, cancellationToken).ConfigureAwait(false);
        var ffmpegReady = ffmpeg is not null && await _verifier.VerifyInstalledAsync(ffmpeg, !checkHashes, cancellationToken).ConfigureAwait(false);
        var custom = checkCustom ? await _verifier.CheckCustomSavedAsync(cancellationToken).ConfigureAwait(false) : _verifier.QuickCustomCheck();
        var snapshot = CreateSnapshot(media, ffmpeg, mediaReady, ffmpegReady, custom, null);

        if (checkHashes && ((media is not null && !mediaReady && Directory.Exists(_verifier.GetInstallDir(media))) || (ffmpeg is not null && !ffmpegReady && Directory.Exists(_verifier.GetInstallDir(ffmpeg)))))
        {
            var error = ffmpeg is not null && !ffmpegReady && Directory.Exists(_verifier.GetInstallDir(ffmpeg))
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
            var engineReady = await _verifier.VerifyInstalledAsync(engine, quick: true, cancellationToken).ConfigureAwait(false);
            var damaged = !engineReady && File.Exists(Path.Combine(_verifier.GetInstallDir(engine), "installed.json"));
            snapshot = WithEngine(snapshot, engineReady, damaged ? "The video engine looks damaged. Click Repair to download it again." : null);
        }

        SetSnapshot(snapshot);
    }

    internal ToolSnapshot CreateQuickSnapshot(string? error)
    {
        var media = _manifest.Packages.FirstOrDefault(p => p.Id == "mediamtx");
        var ffmpeg = _manifest.Packages.FirstOrDefault(p => p.Id == "ffmpeg");
        var mediaReady = media is not null && _verifier.VerifyInstalledQuick(media);
        var ffmpegReady = ffmpeg is not null && _verifier.VerifyInstalledQuick(ffmpeg);
        var snapshot = CreateSnapshot(media, ffmpeg, mediaReady, ffmpegReady, _verifier.QuickCustomCheck(), error);
        return EnginePackage is { } engine ? WithEngine(snapshot, _verifier.VerifyInstalledQuick(engine), null) : snapshot;
    }

    /// <summary>Fills in the built-in engine's part of a snapshot.</summary>
    internal ToolSnapshot WithEngine(ToolSnapshot snapshot, bool installed, string? error)
    {
        var package = EnginePackage;
        var state = EngineInstalling ? ToolsState.Installing
            : error is not null ? ToolsState.Failed
            : installed ? ToolsState.Ready
            : ToolsState.NotInstalled;
        return snapshot with
        {
            EngineRuntimeDirectory = installed && !EngineInstalling && package is not null ? _verifier.GetInstallDir(package) : null,
            Status = snapshot.Status with
            {
                EngineState = state,
                EngineVersion = installed && package is not null ? package.Version : null,
                EngineError = EngineInstalling ? null : error,
            },
        };
    }

    internal ToolSnapshot CreateSnapshot(ToolPackage? media, ToolPackage? ffmpeg, bool mediaReady, bool ffmpegReady, CustomFfmpegCheck custom, string? error)
    {
        var customPath = _settings.Current.Tools.CustomFfmpegPath;
        var customReady = custom.Ok;
        var mediaPath = mediaReady && media is not null ? Path.Combine(_verifier.GetInstallDir(media), "mediamtx.exe") : null;
        var downloadedFfmpeg = ffmpegReady && ffmpeg is not null ? Path.Combine(_verifier.GetInstallDir(ffmpeg), "ffmpeg.exe") : null;
        var downloadedFfprobe = ffmpegReady && ffmpeg is not null ? Path.Combine(_verifier.GetInstallDir(ffmpeg), "ffprobe.exe") : null;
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

    internal void SetFailed(string error) => SetSnapshot(_snapshot with { Status = _snapshot.Status with { State = ToolsState.Failed, Error = error } });

    internal void SetSnapshot(ToolSnapshot snapshot)
    {
        _snapshot = snapshot;
        _changed();
    }
}
