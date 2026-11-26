using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Obs;

/// <param name="Info">OBS's quality now, or null when Stream Studio isn't connected to OBS.</param>
/// <param name="Problem">Why presets can't be used right now, in plain words, or null.</param>
/// <param name="CanRestore">Stream Studio changed OBS's quality and can put it back.</param>
public sealed record ObsQualityState(
    ObsQualityInfo? Info,
    string? Problem,
    IReadOnlyList<string> Description,
    IReadOnlyList<string> Warnings,
    ObsQualityPreset? MatchingPreset,
    bool CanRestore,
    DateTimeOffset? RestorePointCreatedAt)
{
    public static ObsQualityState NotConnected { get; } = new(null, "Connect to OBS to see and change its stream quality.", [], [], null, false, null);

    /// <summary>The built-in video engine isn't answering yet (it's starting, or restarting after a problem).</summary>
    public static ObsQualityState EngineStarting { get; } = new(null, "Stream Studio's video engine is starting. Its stream quality shows here in a moment.", [], [], null, false, null);
}

/// <summary>OBS's stream quality: show it in plain words, apply a one-click preset, and put it back.</summary>
public interface IObsQuality : INotifyChanged
{
    ObsQualityState Current { get; }

    /// <summary>Says the quality is being shown, so it is read as soon as the engine connects (and read again when it is still starting).</summary>
    void Watch();

    /// <summary>Reads OBS's quality settings again (a few small requests).</summary>
    Task<ObsQualityState> RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>What a preset would change, for the confirmation. Null when OBS's settings aren't known.</summary>
    ObsQualityPlan? Plan(ObsQualityPreset preset);

    /// <summary>
    /// Applies a preset: backs up OBS's profile, changes the picture size live, and changes the encoder with OBS closed
    /// (closing and reopening it gracefully). Refuses while OBS streams or records.
    /// </summary>
    Task<ObsActionResult> ApplyAsync(ObsQualityPreset preset, IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Puts back OBS's quality settings from before Stream Studio first changed them.</summary>
    Task<ObsActionResult> RestoreAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>What OBS's quality settings were before Stream Studio changed them (only the first, original values are kept).</summary>
internal sealed class ObsQualityRestorePoint
{
    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; }

    public string ProfileFolder { get; set; } = string.Empty;

    public string ProfileName { get; set; } = string.Empty;

    public string? BackupFolder { get; set; }

    public List<IniChange> IniChanges { get; set; } = [];

    public bool StreamEncoderRecorded { get; set; }

    /// <summary>streamEncoder.json as it was; null when it didn't exist.</summary>
    public string? StreamEncoderText { get; set; }

    public ObsVideoSettings? Video { get; set; }

    public int? ObsVideoBitrateKbps { get; set; }

    public void Record(IEnumerable<IniChange> changes, string? streamEncoderText)
    {
        foreach (var change in changes)
        {
            if (!IniChanges.Any(c => c.Section == change.Section && c.Key == change.Key)) IniChanges.Add(change);
        }

        if (!StreamEncoderRecorded)
        {
            StreamEncoderRecorded = true;
            StreamEncoderText = streamEncoderText;
        }
    }
}

internal sealed class ObsQualityService : IObsQuality, IDisposable
{
    internal const string RestorePointFileName = "quality-restore.json";

    private static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IObsConnection _obs;
    private readonly IObsProcess _process;
    private readonly IObsProfile _profile;
    private readonly ISettingsService _settings;
    private readonly AppPaths _paths;
    private readonly TimeProvider _time;
    private readonly ILogger<ObsQualityService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ObservableState<ObsQualityState> _current;
    private static readonly TimeSpan StartingRetryEvery = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StartingRetryFor = TimeSpan.FromSeconds(10);
    private volatile bool _watched;
    private volatile bool _disposed;
    private bool _stillStarting;
    private int _retrying;
    private long _retryWindowStart;

    public ObsQualityService(IObsConnection obs, IObsProcess process, IObsProfile profile, ISettingsService settings, AppPaths paths, TimeProvider time, ILogger<ObsQualityService> logger)
    {
        _obs = obs;
        _process = process;
        _profile = profile;
        _settings = settings;
        _paths = paths;
        _time = time;
        _logger = logger;
        _current = new ObservableState<ObsQualityState>(ObsQualityState.NotConnected, this, SameQuality, ex => _logger.LogDebug(ex, "An OBS quality listener failed."));
        _obs.Connected += OnConnected;
        _obs.Disconnected += OnDisconnected;
    }

    public ObsQualityState Current => _current.Current;

    public event EventHandler? Changed
    {
        add => _current.Changed += value;
        remove => _current.Changed -= value;
    }

    private string RestorePointPath => Path.Combine(_paths.ObsBackupsDir, RestorePointFileName);

    /// <summary>Stream Studio streams with its built-in engine: quality lives in the engine's own settings, and OBS's files are never touched.</summary>
    private bool BuiltIn => _settings.Current.UsesBuiltInEngine();

    public void Watch() => _watched = true;

    public async Task<ObsQualityState> RefreshAsync(CancellationToken cancellationToken = default)
    {
        _watched = true;
        var (state, stillStarting) = await RefreshOnceAsync(cancellationToken).ConfigureAwait(false);
        if (stillStarting) RetryWhileStarting();
        return state;
    }

    private async Task<(ObsQualityState State, bool StillStarting)> RefreshOnceAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
            return (state, _stillStarting);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Just after connecting, the engine can still answer "starting"; read again for a few seconds instead of staying on that.
    private void RetryWhileStarting()
    {
        if (Interlocked.Exchange(ref _retrying, 1) == 1) return;
        Interlocked.Exchange(ref _retryWindowStart, _time.GetTimestamp());
        _ = Task.Run(async () =>
        {
            try
            {
                // A reconnect moves the start, so each connection gets its own ten seconds.
                while (!_disposed && _obs.IsConnected && _time.GetElapsedTime(Interlocked.Read(ref _retryWindowStart)) < StartingRetryFor)
                {
                    await Task.Delay(StartingRetryEvery, _time).ConfigureAwait(false);
                    if (_disposed || !_obs.IsConnected) break;
                    var (_, stillStarting) = await RefreshOnceAsync(CancellationToken.None).ConfigureAwait(false);
                    if (!stillStarting) break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Couldn't read the quality settings again.");
            }
            finally
            {
                Volatile.Write(ref _retrying, 0);
            }
        });
    }

    public ObsQualityPlan? Plan(ObsQualityPreset preset) => Current.Info is { } info ? ObsQuality.Plan(info, preset) : null;

    private async Task<ObsQualityState> RefreshCoreAsync(CancellationToken cancellationToken)
    {
        ObsQualityState next;
        _stillStarting = false;
        try
        {
            next = await ReadStateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _stillStarting = _obs.IsConnected && ex is ObsRequestException { Code: 207 };
            _logger.LogDebug(ex, "Couldn't read OBS's quality settings.");
            var notConnected = BuiltIn ? ObsQualityState.EngineStarting : ObsQualityState.NotConnected;
            next = _obs.IsConnected ? notConnected with { Problem = ObsErrors.Describe(ex) } : notConnected;
        }

        Publish(next);
        return next;
    }

    private async Task<ObsQualityState> ReadStateAsync(CancellationToken cancellationToken)
    {
        if (BuiltIn) return await ReadEngineStateAsync(cancellationToken).ConfigureAwait(false);
        var restore = LoadRestorePoint();
        if (!_obs.IsConnected) return ObsQualityState.NotConnected with { CanRestore = restore is not null, RestorePointCreatedAt = restore?.CreatedAt };

        // OBS's stream settings include her stream key, so they're never read from OBS on another computer.
        var remote = !ObsProcessManager.IsLocalHost(_settings.Current.Obs.Host);
        List<ObsBatchRequest> requests = [new("GetVideoSettings", null)];
        if (!remote) requests.Add(new("GetStreamServiceSettings", null));
        requests.AddRange(
        [
            Parameter("Output", "Mode"),
            Parameter("SimpleOutput", "StreamEncoder"),
            Parameter("SimpleOutput", "VBitrate"),
            Parameter("AdvOut", "Encoder"),
            Parameter("AdvOut", "ApplyServiceSettings"),
        ]);
        var answers = await _obs.RequestBatchAsync(requests, false, cancellationToken).ConfigureAwait(false);
        if (answers.Count < requests.Count) throw new ObsException("OBS didn't say what its quality settings are.");

        var service = remote ? null : answers[1];
        var first = remote ? 1 : 2;
        var (mode, simpleEncoder, simpleBitrate, advancedEncoder, applyService) = (answers[first], answers[first + 1], answers[first + 2], answers[first + 3], answers[first + 4]);
        if (!answers[0].Success || !mode.Success) throw new ObsException("OBS didn't say what its quality settings are.");

        var profile = await _profile.RefreshAsync(cancellationToken).ConfigureAwait(false);
        var video = ObsVideoSettings.FromJson(answers[0].ResponseData);
        var customServer = service is not { Success: true } || !string.Equals(ObsSources.ReadString(service.ResponseData, "streamServiceType"), "rtmp_common", StringComparison.Ordinal);
        var advanced = string.Equals(Value(mode), "Advanced", StringComparison.OrdinalIgnoreCase);
        ObsQualityInfo info;
        if (advanced)
        {
            string? rate = null;
            int? bitrate = null;
            var keyint = 0;
            if (profile.Location is { } location)
            {
                (rate, bitrate, keyint) = ObsQuality.ReadEncoderSettings(ObsProfileFiles.ReadJsonObject(location.StreamEncoderJson), Value(advancedEncoder));
            }

            var serviceKeyframes = !customServer && ObsQuality.IsTrue(Value(applyService) ?? "true") && (keyint == 0 || keyint > ObsQualityPreset.KeyframeSeconds);
            info = new ObsQualityInfo(video, true, Value(advancedEncoder), rate, bitrate, keyint, serviceKeyframes, _obs.Capabilities.ObsVersion);
        }
        else
        {
            var bitrate = int.TryParse(Value(simpleBitrate), NumberStyles.Integer, CultureInfo.InvariantCulture, out var kbps) ? kbps : (int?)null;
            info = new ObsQualityInfo(video, false, Value(simpleEncoder), "CBR", bitrate, 0, !customServer, _obs.Capabilities.ObsVersion);
        }

        string? problem = null;
        if (remote) problem = "Stream Studio is connected to OBS on another computer, so it can only show its quality. Change it in OBS on that computer.";
        else if (profile.Location is null) problem = (profile.Problem ?? "Stream Studio can't find OBS's settings files.") + " Until then, it can only show OBS's quality.";

        return new ObsQualityState(info, problem, ObsQuality.Describe(info), ObsQuality.Warnings(info), ObsQuality.MatchingPreset(info), restore is not null, restore?.CreatedAt);

        static ObsBatchRequest Parameter(string category, string name) =>
            new("GetProfileParameter", new JsonObject { ["parameterCategory"] = category, ["parameterName"] = name });

        static string? Value(ObsBatchResult result) =>
            result.Success ? ObsSources.ReadString(result.ResponseData, "parameterValue") ?? ObsSources.ReadString(result.ResponseData, "defaultParameterValue") : null;
    }

    /// <summary>
    /// The built-in engine's quality. It always sends constant bitrate with a keyframe every 2 seconds; the picture size,
    /// frame rate and bitrate are its own settings (kept like an OBS profile in Simple output mode).
    /// </summary>
    private async Task<ObsQualityState> ReadEngineStateAsync(CancellationToken cancellationToken)
    {
        if (!_obs.IsConnected) return ObsQualityState.EngineStarting;
        var results = await _obs.RequestBatchAsync(
            [
                new("GetVideoSettings", null),
                EngineParameter("Output", "Mode"),
                EngineParameter("SimpleOutput", "StreamEncoder"),
                EngineParameter("SimpleOutput", "VBitrate"),
                EngineParameter("AdvOut", "Encoder"),
            ],
            false,
            cancellationToken).ConfigureAwait(false);
        if (results.Count < 5 || !results[0].Success) throw new ObsException("The video engine didn't say what its quality settings are.");

        var video = ObsVideoSettings.FromJson(results[0].ResponseData);
        var advanced = string.Equals(EngineValue(results[1]), "Advanced", StringComparison.OrdinalIgnoreCase);
        var encoder = EngineEncoderId(advanced ? EngineValue(results[4]) : EngineValue(results[2]));
        var bitrate = int.TryParse(EngineValue(results[3]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var kbps) ? kbps : (int?)null;
        var info = new ObsQualityInfo(video, true, encoder, "CBR", bitrate, ObsQualityPreset.KeyframeSeconds, false, _obs.Capabilities.ObsVersion);
        return new ObsQualityState(info, null, ObsQuality.Describe(info, builtInEngine: true), ObsQuality.Warnings(info), ObsQuality.MatchingPreset(info), false, null);
    }

    private static ObsBatchRequest EngineParameter(string category, string name) =>
        new("GetProfileParameter", new JsonObject { ["parameterCategory"] = category, ["parameterName"] = name });

    private static string? EngineValue(ObsBatchResult result) =>
        result.Success ? ObsSources.ReadString(result.ResponseData, "parameterValue") ?? ObsSources.ReadString(result.ResponseData, "defaultParameterValue") : null;

    /// <summary>The engine's encoder as an Advanced-mode id (what <see cref="ObsQuality"/> expects); the engine never switches it for a preset.</summary>
    internal static string? EngineEncoderId(string? value) => ObsQuality.FamilyOf(value) switch
    {
        ObsEncoderFamily.Nvenc => "obs_nvenc_h264_tex",
        ObsEncoderFamily.X264 => "obs_x264",
        _ => null,
    };

    /// <summary>
    /// Applies a preset to the built-in engine: the picture size and frame rate straight away, and the bitrate for the next
    /// time she goes live. Refuses while she's live, like OBS does.
    /// </summary>
    private async Task<ObsActionResult> ApplyToEngineAsync(ObsQualityPreset preset, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var state = await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
        if (state.Info is not { } info) return ObsActionResult.Failure(state.Problem ?? ObsQualityState.EngineStarting.Problem!);
        var plan = ObsQuality.Plan(info, preset);
        if (plan.NothingToDo)
        {
            _settings.Update(s => s.Relay.ObsVideoBitrateKbps = preset.BitrateKbps);
            return ObsActionResult.Success("Stream Studio already uses these settings.");
        }

        try
        {
            var status = await _obs.RequestAsync("GetStreamStatus", cancellationToken: cancellationToken).ConfigureAwait(false);
            if (ObsSources.ReadBool(status, "outputActive") == true) return ObsActionResult.Failure("You're live, so the quality can't change right now. Stop streaming first, then pick the preset again.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Couldn't check whether the video engine is streaming.");
            return ObsActionResult.Failure("Stream Studio couldn't check whether you're live. Try again in a moment.");
        }

        if (plan.NewVideo is { } newVideo)
        {
            progress?.Report(VideoStep(info.Video, newVideo));
            try
            {
                await _obs.RequestAsync("SetVideoSettings", VideoRequest(newVideo), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The video engine refused the new video settings.");
                await RefreshCoreAsync(CancellationToken.None).ConfigureAwait(false);
                return ObsActionResult.Failure($"The video engine didn't accept {VideoRefused(info.Video, newVideo)}, so nothing was changed. " + ObsErrors.Describe(ex));
            }
        }

        if (plan.EncoderChange)
        {
            progress?.Report("Changing the bitrate…");
            try
            {
                await _obs.RequestAsync(
                    "SetProfileParameter",
                    new JsonObject
                    {
                        ["parameterCategory"] = "SimpleOutput",
                        ["parameterName"] = "VBitrate",
                        ["parameterValue"] = preset.BitrateKbps.ToString(CultureInfo.InvariantCulture),
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The video engine refused the new bitrate.");
                if (plan.NewVideo is not null && info.Video is { } oldVideo) await TryPutVideoBackAsync(oldVideo).ConfigureAwait(false);
                await RefreshCoreAsync(CancellationToken.None).ConfigureAwait(false);
                return ObsActionResult.Failure("The video engine didn't accept the new bitrate, so nothing was changed. " + ObsErrors.Describe(ex));
            }
        }

        _settings.Update(s => s.Relay.ObsVideoBitrateKbps = preset.BitrateKbps);
        _logger.LogInformation("Applied quality preset {Preset} to the built-in video engine.", preset.Id);
        await RefreshCoreAsync(CancellationToken.None).ConfigureAwait(false);
        return ObsActionResult.Success($"Done. Stream Studio now sends {preset.Short} with a keyframe every 2 seconds. Twitch gets this quality unchanged.");
    }

    public async Task<ObsActionResult> ApplyAsync(ObsQualityPreset preset, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (BuiltIn) return await ApplyToEngineAsync(preset, progress, cancellationToken).ConfigureAwait(false);
            var state = await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
            if (state.Info is not { } info) return ObsActionResult.Failure(state.Problem ?? "Connect to OBS first.");
            if (state.Problem is not null) return ObsActionResult.Failure(state.Problem);
            var location = _profile.Current.Location;
            if (location is null) return ObsActionResult.Failure("Stream Studio can't find OBS's settings files.");

            var plan = ObsQuality.Plan(info, preset);
            if (plan.NothingToDo)
            {
                _settings.Update(s => s.Relay.ObsVideoBitrateKbps = preset.BitrateKbps);
                return ObsActionResult.Success("OBS already uses these settings.");
            }

            if (await _process.WhyNotSafeToCloseAsync(cancellationToken).ConfigureAwait(false) is { } reason) return ObsActionResult.Failure(reason);

            progress?.Report("Backing up OBS's settings…");
            var restore = LoadRestorePoint();
            if (restore is not null && !SamePath(restore.ProfileFolder, location.Folder)) restore = null;
            var createdNow = restore is null;
            var backup = ObsProfileFiles.Backup(location, _paths.ObsBackupsDir, "quality", _time.GetUtcNow());
            restore ??= new ObsQualityRestorePoint { CreatedAt = _time.GetUtcNow(), ProfileFolder = location.Folder, ProfileName = location.Name, BackupFolder = backup };
            if (plan.NewVideo is not null) restore.Video ??= info.Video;
            restore.ObsVideoBitrateKbps ??= _settings.Current.Relay.ObsVideoBitrateKbps;
            SaveRestorePoint(restore);
            _logger.LogInformation("Applying OBS quality preset {Preset}. Backup: {Backup}", preset.Id, backup);

            if (plan.NewVideo is { } newVideo)
            {
                progress?.Report(VideoStep(info.Video, newVideo));
                try
                {
                    await _obs.RequestAsync("SetVideoSettings", VideoRequest(newVideo), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "OBS refused the new video settings.");
                    if (createdNow) ForgetRestorePoint();
                    await RefreshCoreAsync(CancellationToken.None).ConfigureAwait(false);
                    return ObsActionResult.Failure($"OBS didn't accept {VideoRefused(info.Video, newVideo)}, so nothing was changed. " + ObsErrors.Describe(ex));
                }
            }

            if (plan.EncoderChange)
            {
                var written = false;
                var result = await _process.RunWithObsClosedAsync(_ =>
                {
                    WriteEncoderFiles(location, restore, preset, plan.EncoderId);
                    written = true;
                    return Task.FromResult(DoneMessage(preset));
                }, progress, cancellationToken).ConfigureAwait(false);

                if (!result.Ok)
                {
                    // Written but OBS didn't open again: OBS still uses the new settings when it next opens.
                    if (written) _settings.Update(s => s.Relay.ObsVideoBitrateKbps = preset.BitrateKbps);
                    var videoBack = written || plan.NewVideo is null || (info.Video is { } oldVideo && await TryPutVideoBackAsync(oldVideo).ConfigureAwait(false));
                    if (!written && createdNow && videoBack) ForgetRestorePoint();
                    await RefreshCoreAsync(CancellationToken.None).ConfigureAwait(false);
                    return result;
                }
            }

            _settings.Update(s => s.Relay.ObsVideoBitrateKbps = preset.BitrateKbps);
            await RefreshCoreAsync(CancellationToken.None).ConfigureAwait(false);
            return ObsActionResult.Success(DoneMessage(preset));
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string DoneMessage(ObsQualityPreset preset) =>
        $"Done. OBS now sends {preset.Short} with a keyframe every 2 seconds. Twitch gets this quality unchanged.";

    /// <summary>True when only the frames a second change (for example Recommended to Sharp and smooth), not the picture size.</summary>
    private static bool OnlyFpsChanges(ObsVideoSettings? old, ObsVideoSettings next) =>
        old is { } o
        && o.BaseWidth == next.BaseWidth && o.BaseHeight == next.BaseHeight
        && o.OutputWidth == next.OutputWidth && o.OutputHeight == next.OutputHeight;

    internal static string VideoStep(ObsVideoSettings? old, ObsVideoSettings next) =>
        OnlyFpsChanges(old, next) ? $"Changing to {ObsQuality.FormatFps(next.Fps)} frames a second…" : "Changing the picture size…";

    private static string VideoRefused(ObsVideoSettings? old, ObsVideoSettings next) =>
        OnlyFpsChanges(old, next) ? $"{ObsQuality.FormatFps(next.Fps)} frames a second" : "the new picture size";

    /// <summary>Writes basic.ini and streamEncoder.json (OBS is closed). If basic.ini can't be written, streamEncoder.json is put back.</summary>
    private void WriteEncoderFiles(ObsProfileLocation expected, ObsQualityRestorePoint restore, ObsQualityPreset preset, string encoderId)
    {
        var profile = ObsProfileFiles.FindActive(expected.ConfigRoot) ?? expected;
        if (!SamePath(profile.Folder, expected.Folder)) throw new InvalidOperationException("OBS switched to another profile, so nothing was changed. Try again.");
        var basic = IniDocument.Load(profile.BasicIni);
        var oldJson = File.Exists(profile.StreamEncoderJson) ? File.ReadAllText(profile.StreamEncoderJson) : null;
        var write = ObsQuality.WriteEncoder(basic, oldJson, preset, encoderId);
        restore.Record(write.IniChanges, oldJson);
        SaveRestorePoint(restore);

        ObsProfileFiles.WriteAtomically(profile.StreamEncoderJson, write.NewStreamEncoderText);
        try
        {
            basic.Save(profile.BasicIni);
        }
        catch
        {
            PutBackStreamEncoder(profile, oldJson);
            throw;
        }

        _logger.LogInformation("Wrote OBS's encoder settings ({Encoder}, {Bitrate} kbps, CBR, 2 s keyframes) for profile {Profile}.", encoderId, preset.BitrateKbps, profile.Name);
    }

    public async Task<ObsActionResult> RestoreAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        if (BuiltIn) return ObsActionResult.Failure(ObsProcessManager.BuiltInEngineMessage);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var restore = LoadRestorePoint();
            if (restore is null) return ObsActionResult.Success("There's nothing to put back: Stream Studio hasn't changed OBS's quality.");
            var state = await RefreshCoreAsync(cancellationToken).ConfigureAwait(false);
            if (state.Info is not { } info) return ObsActionResult.Failure(state.Problem ?? "Connect to OBS first.");
            if (!ObsProcessManager.IsLocalHost(_settings.Current.Obs.Host)) return ObsActionResult.Failure("Stream Studio is connected to OBS on another computer, so it can't change OBS's settings files.");
            var location = _profile.Current.Location;
            if (location is null) return ObsActionResult.Failure("Stream Studio can't find OBS's settings files.");
            if (!SamePath(location.Folder, restore.ProfileFolder)) return ObsActionResult.Failure($"OBS is using a different profile now. In OBS, choose the profile \"{restore.ProfileName}\" from the Profile menu, then try again.");
            if (await _process.WhyNotSafeToCloseAsync(cancellationToken).ConfigureAwait(false) is { } reason) return ObsActionResult.Failure(reason);

            progress?.Report("Backing up OBS's settings…");
            ObsProfileFiles.Backup(location, _paths.ObsBackupsDir, "before-undo", _time.GetUtcNow());

            if (restore.Video is { } oldVideo && info.Video is { } video && (video.OutputWidth != oldVideo.OutputWidth || video.OutputHeight != oldVideo.OutputHeight || video.FpsNumerator != oldVideo.FpsNumerator || video.FpsDenominator != oldVideo.FpsDenominator))
            {
                progress?.Report("Putting the picture size back…");
                try
                {
                    await _obs.RequestAsync("SetVideoSettings", VideoRequest(oldVideo), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "OBS refused the old video settings.");
                    return ObsActionResult.Failure("OBS didn't accept the old picture size, so nothing was changed. " + ObsErrors.Describe(ex));
                }
            }

            ObsActionResult? closedResult = null;
            if (restore.IniChanges.Count > 0 || restore.StreamEncoderRecorded)
            {
                var restored = false;
                closedResult = await _process.RunWithObsClosedAsync(_ =>
                {
                    var profile = ObsProfileFiles.FindActive(location.ConfigRoot) ?? location;
                    if (!SamePath(profile.Folder, restore.ProfileFolder)) throw new InvalidOperationException("OBS switched to another profile, so nothing was changed. Try again.");
                    var basic = IniDocument.Load(profile.BasicIni);
                    foreach (var change in Enumerable.Reverse(restore.IniChanges)) basic.Revert(change);
                    var currentJson = File.Exists(profile.StreamEncoderJson) ? File.ReadAllText(profile.StreamEncoderJson) : null;
                    if (restore.StreamEncoderRecorded) PutBackStreamEncoder(profile, restore.StreamEncoderText);
                    try
                    {
                        basic.Save(profile.BasicIni);
                    }
                    catch
                    {
                        PutBackStreamEncoder(profile, currentJson);
                        throw;
                    }

                    restored = true;
                    return Task.FromResult("OBS's quality settings are back to how they were.");
                }, progress, cancellationToken).ConfigureAwait(false);

                // When the files are back but OBS didn't open again, the undo is still done; the message says what went wrong.
                if (!closedResult.Ok && !restored)
                {
                    await RefreshCoreAsync(CancellationToken.None).ConfigureAwait(false);
                    return closedResult;
                }
            }

            if (restore.ObsVideoBitrateKbps is { } kbps) _settings.Update(s => s.Relay.ObsVideoBitrateKbps = kbps);
            ForgetRestorePoint();
            await RefreshCoreAsync(CancellationToken.None).ConfigureAwait(false);
            return closedResult is { Ok: false } ? closedResult : ObsActionResult.Success("OBS's quality settings are back to how they were.");
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void PutBackStreamEncoder(ObsProfileLocation profile, string? text)
    {
        if (text is null)
        {
            if (File.Exists(profile.StreamEncoderJson)) File.Delete(profile.StreamEncoderJson);
        }
        else
        {
            ObsProfileFiles.WriteAtomically(profile.StreamEncoderJson, text);
        }
    }

    /// <summary>Puts OBS's video settings back after a failed change. True when they're back.</summary>
    private async Task<bool> TryPutVideoBackAsync(ObsVideoSettings video)
    {
        if (!_obs.IsConnected) return false;
        try
        {
            await _obs.RequestAsync("SetVideoSettings", VideoRequest(video), CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't put OBS's video settings back.");
            return false;
        }
    }

    internal static JsonObject VideoRequest(ObsVideoSettings video) => new()
    {
        ["outputWidth"] = video.OutputWidth,
        ["outputHeight"] = video.OutputHeight,
        ["fpsNumerator"] = video.FpsNumerator,
        ["fpsDenominator"] = video.FpsDenominator,
    };

    internal ObsQualityRestorePoint? LoadRestorePoint()
    {
        try
        {
            if (!File.Exists(RestorePointPath)) return null;
            var restore = JsonSerializer.Deserialize<ObsQualityRestorePoint>(File.ReadAllText(RestorePointPath), ManifestJson);
            return restore is { Version: 1 } && restore.ProfileFolder.Length > 0 ? restore : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "Couldn't read Stream Studio's OBS quality restore point.");
            return null;
        }
    }

    private void SaveRestorePoint(ObsQualityRestorePoint restore)
    {
        Directory.CreateDirectory(_paths.ObsBackupsDir);
        ObsProfileFiles.WriteAtomically(RestorePointPath, JsonSerializer.Serialize(restore, ManifestJson));
    }

    /// <summary>Removes the restore point (OBS's quality is back to its original, or nothing was changed).</summary>
    private void ForgetRestorePoint()
    {
        try
        {
            if (File.Exists(RestorePointPath)) File.Delete(RestorePointPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Couldn't remove the OBS quality restore point.");
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private void Publish(ObsQualityState next) => _current.Update(_ => next);

    private static readonly IEqualityComparer<ObsQualityState> SameQuality =
        EqualityComparer<ObsQualityState>.Create((a, b) => ReferenceEquals(a, b) || (a is not null && b is not null && Equivalent(a, b)));

    private static bool Equivalent(ObsQualityState a, ObsQualityState b) =>
        a.Info == b.Info && a.Problem == b.Problem && a.MatchingPreset == b.MatchingPreset && a.CanRestore == b.CanRestore && a.RestorePointCreatedAt == b.RestorePointCreatedAt
        && a.Description.SequenceEqual(b.Description) && a.Warnings.SequenceEqual(b.Warnings);

    private void OnConnected(object? sender, EventArgs e)
    {
        if (!_watched) return;
        Interlocked.Exchange(ref _retryWindowStart, _time.GetTimestamp());
        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Couldn't refresh OBS's quality settings.");
            }
        });
    }

    private void OnDisconnected(object? sender, EventArgs e)
    {
        if (BuiltIn)
        {
            Publish(ObsQualityState.EngineStarting);
            return;
        }

        var restore = Current;
        Publish(ObsQualityState.NotConnected with { CanRestore = restore.CanRestore, RestorePointCreatedAt = restore.RestorePointCreatedAt });
    }

    public void Dispose()
    {
        _disposed = true;
        _obs.Connected -= OnConnected;
        _obs.Disconnected -= OnDisconnected;
    }
}
