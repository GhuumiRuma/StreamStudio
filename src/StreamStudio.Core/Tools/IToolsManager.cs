namespace StreamStudio.Core.Tools;

/// <summary>Where the streaming tools (MediaMTX, FFmpeg) are. Paths are null until installed.</summary>
public interface IToolLocator
{
    string? MediaMtxPath { get; }
    string? FfmpegPath { get; }
    string? FfprobePath { get; }

    /// <summary>True when MediaMTX and FFmpeg are both installed and verified.</summary>
    bool IsReady { get; }

    event EventHandler? Changed;
}

public enum ToolsState { NotInstalled, Installing, Ready, Failed }

/// <summary>Where the built-in video engine's OBS runtime is (the folder holding bin\64bit, data and obs-plugins).</summary>
public interface IEngineRuntimeLocator
{
    /// <summary>Null until the pinned OBS runtime is installed and checked.</summary>
    string? EngineRuntimeDirectory { get; }

    event EventHandler? Changed;
}

/// <param name="State">MediaMTX and FFmpeg (the relay). The built-in engine has its own <see cref="EngineState"/>.</param>
/// <param name="Error">Plain-language reason for <see cref="ToolsState.Failed"/>.</param>
public sealed record ToolsStatus(
    ToolsState State,
    string? MediaMtxVersion,
    string? FfmpegVersion,
    bool UsingCustomFfmpeg,
    string? Error)
{
    /// <summary>The built-in video engine's OBS runtime (downloaded separately, about 180 MB).</summary>
    public ToolsState EngineState { get; init; } = ToolsState.NotInstalled;

    /// <summary>The OBS version the built-in engine runs, when it's installed.</summary>
    public string? EngineVersion { get; init; }

    /// <summary>Plain-language reason for an <see cref="EngineState"/> of <see cref="ToolsState.Failed"/>.</summary>
    public string? EngineError { get; init; }
}

/// <param name="Stage">Plain words, e.g. "Downloading FFmpeg", "Checking the download", "Unpacking".</param>
public sealed record ToolInstallProgress(string Stage, long BytesDone, long? BytesTotal)
{
    public double? Fraction => BytesTotal is > 0 ? Math.Clamp((double)BytesDone / BytesTotal.Value, 0, 1) : null;
}

/// <param name="Problems">Plain-language reasons the FFmpeg can't be used (missing rtmps, libx264, ...); empty when OK.</param>
public sealed record CustomFfmpegCheck(bool Ok, string? Version, IReadOnlyList<string> Problems);

public sealed record ToolLicense(string Name, string Version, string LicenseName, string? LicenseFilePath, string SourceUrl, string HomepageUrl);

/// <summary>Downloads (pinned version + SHA-256), verifies, installs and reports the streaming tools.</summary>
public interface IToolsManager : IToolLocator, IEngineRuntimeLocator
{
    ToolsStatus Status { get; }

    /// <summary>Raised when anything in <see cref="Status"/> or the tool paths changes.</summary>
    new event EventHandler? Changed;

    /// <summary>
    /// Downloads and installs whatever is missing: MediaMTX and FFmpeg, plus the built-in video engine when that's the
    /// chosen engine. Throws <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    Task InstallAsync(IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Downloads and installs only the built-in video engine (OBS's libobs runtime).</summary>
    Task InstallEngineAsync(IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Installs from an official release zip the user downloaded themselves (offline); it must match a pinned hash.</summary>
    Task ImportZipAsync(string zipPath, IProgress<ToolInstallProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes sure game capture's signed hook files (from the same pinned OBS release as the engine) are next to the
    /// installed engine. Engines installed by Stream Studio 0.3 don't have them, so this fetches just those files
    /// (about 1 MB) rather than the whole engine again. True when they're all there and match their fingerprints.
    /// Never throws, except <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    /// <param name="allowFullDownload">Only when the user asked: if the server won't send just those parts, download
    /// the whole engine package (about 190 MB) once to take them from it. Automatic checks never do that.</param>
    Task<bool> EnsureGameCaptureFilesAsync(bool allowFullDownload = false, CancellationToken cancellationToken = default) => Task.FromResult(true);

    /// <summary>Checks an ffmpeg.exe the user already has (e.g. winget) and uses it; null goes back to the downloaded one.</summary>
    Task<CustomFfmpegCheck> SetCustomFfmpegAsync(string? ffmpegPath, CancellationToken cancellationToken = default);

    /// <summary>ffmpeg.exe files found on this PC (PATH, winget links, common folders), for "Use my own FFmpeg".</summary>
    IReadOnlyList<string> FindFfmpegCandidates();

    IReadOnlyList<ToolLicense> Licenses { get; }
}
