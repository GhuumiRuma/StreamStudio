using Microsoft.Extensions.Logging;
using StreamStudio.Core.Chat;
using StreamStudio.Core.Engine;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Presentation.Changes;
using StreamStudio.Core.Presentation.Chat;
using StreamStudio.Core.Presentation.Studio;
using StreamStudio.Core.Recording;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Security;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Presentation.GoLive;

/// <summary>What the Go Live page remembers between renders (the rest it reads live from the services).</summary>
/// <param name="Keys">The stream keys as typed so far, by destination id.</param>
public sealed record GoLiveState(
    IReadOnlyDictionary<string, string?> Keys,
    EncoderInfo? Encoder,
    string? EncoderError,
    bool Busy,
    string? Problem,
    bool OfferObsUpdate,
    bool ObsConnected);

/// <summary>
/// The Go Live page's logic: what each platform shows, the checklist, going live and stopping, and the stream keys.
/// The page only draws it and asks for confirmations. <see cref="Changed"/> can arrive on any thread.
/// </summary>
public sealed class GoLiveModel : IDisposable
{
    private readonly ISettingsService _settings;
    private readonly ISecretStore _secrets;
    private readonly ISecretMasker _masker;
    private readonly IUndoHistory _history;
    private readonly IToolsManager _tools;
    private readonly IRelayEngine _relay;
    private readonly IObsController _obs;
    private readonly IEngineSupervisor _engine;
    private readonly IObsStudio _obsStudio;
    private readonly IStreamingAppDetector _streamingApps;
    private readonly IOverlayInfo _overlay;
    private readonly IStudioStateProvider _studio;
    private readonly ITikTokChatGuard _chatGuard;
    private readonly IOfflineRecording _offlineRecording;
    private readonly TimeProvider _time;
    private readonly ILogger<GoLiveModel> _logger;
    private readonly object _gate = new();
    private readonly ITimer _timer;
    private GoLiveState _state;
    private bool _offlineBusySeen;
    private bool _disposed;

    public GoLiveModel(
        ISettingsService settings,
        ISecretStore secrets,
        ISecretMasker masker,
        IUndoHistory history,
        IToolsManager tools,
        IRelayEngine relay,
        IObsController obs,
        IEngineSupervisor engine,
        IObsStudio obsStudio,
        IStreamingAppDetector streamingApps,
        IOverlayInfo overlay,
        IStudioStateProvider studio,
        ITikTokChatGuard chatGuard,
        IOfflineRecording offlineRecording,
        TimeProvider time,
        ILogger<GoLiveModel> logger)
    {
        _settings = settings;
        _secrets = secrets;
        _masker = masker;
        _history = history;
        _tools = tools;
        _relay = relay;
        _obs = obs;
        _engine = engine;
        _obsStudio = obsStudio;
        _streamingApps = streamingApps;
        _overlay = overlay;
        _studio = studio;
        _chatGuard = chatGuard;
        _offlineRecording = offlineRecording;
        _time = time;
        _logger = logger;
        _state = new GoLiveState(ReadKeys(), null, null, false, null, false, obsStudio.State.Connected);

        settings.Changed += OnAnyChanged;
        offlineRecording.Changed += OnOfflineChanged;
        secrets.Changed += OnSecretChanged;
        relay.StatusChanged += OnAnyChanged;
        obs.StatusChanged += OnAnyChanged;
        engine.StatusChanged += OnAnyChanged;
        obsStudio.StateChanged += OnObsStudioChanged;
        overlay.Changed += OnAnyChanged;
        tools.Changed += OnAnyChanged;
        studio.Changed += OnStudioChanged;
        chatGuard.Changed += OnAnyChanged;
        _timer = time.CreateTimer(_ => Raise(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    /// <summary>Raised when the page should draw again. Can arrive on any thread.</summary>
    public event EventHandler? Changed;

    public GoLiveState State
    {
        get { lock (_gate) { return _state; } }
    }

    // What the page shows, read live from the services.
    public string? LoadWarning => _settings.LoadWarning ?? _secrets.LoadWarning;
    public AppSettings Current => _settings.Current;
    public RelayStatus RelayStatus => _relay.Status;
    public ObsStatus ObsStatus => _obs.Status;
    public string ObsStreamKey => _relay.ObsStreamKey;
    public string ObsServerUrl => _relay.ObsServerUrl;
    public LanIngestStatus LanStatus => _relay.LanStatus;
    public string OverlayUrl => _overlay.OverlayUrl;
    public bool BuiltIn => Current.UsesBuiltInEngine();
    public bool ObsConnected => State.ObsConnected;
    public bool Busy => State.Busy;
    public string? Problem => State.Problem;
    public bool OfferObsUpdate => State.OfferObsUpdate;

    public IEnumerable<DestinationSettings> PrimaryDestinations => Current.Destinations.Where(d => d.Id is DestinationSettings.TwitchId or DestinationSettings.TikTokId);
    public IEnumerable<DestinationSettings> MoreDestinations => Current.Destinations.Where(d => d.Id is not DestinationSettings.TwitchId and not DestinationSettings.TikTokId);
    public bool MoreOpen => MoreDestinations.Any(d => d.Enabled);
    public DestinationSettings? TikTok => Current.Destinations.FirstOrDefault(d => d.Id == DestinationSettings.TikTokId);
    public DestinationStatus? TikTokStatus => _relay.Status.Destinations.FirstOrDefault(d => d.Id == DestinationSettings.TikTokId);
    public BandwidthEstimate Estimate => _relay.EstimateBandwidth(Current);
    public int EnabledPlatformCount => Estimate.CopyDestinations + Estimate.VerticalDestinations;
    public bool AnyVertical => Current.Destinations.Any(d => d.Enabled && d.Mode is DestinationMode.Vertical or DestinationMode.VerticalFit);
    public string HeaderText => GoLivePresenter.StatusHeader(_relay.Status, _time, BuiltIn);
    public string? DisabledReason => GoLivePresenter.DisabledReason(Current, _tools.Status, KeyValue);
    public IReadOnlyList<PreflightItem> Checklist => GoLivePresenter.BuildChecklist(Current, _tools.Status, _relay.Status, _obs.Status, _overlay.ObsClientCount > 0, KeyValue, _time.GetUtcNow(), ChatOnStreamPresenter.GoLiveItems(Current, _studio.Current.Chat, _chatGuard.Report));
    public string TikTokAgeText => GoLivePresenter.TikTokKeyAge(TikTok?.KeyUpdatedAt, _time.GetUtcNow(), _relay.Status, TikTokStatus);
    public bool TikTokKeyIsFresh => TikTok?.KeyUpdatedAt is not null && _time.GetUtcNow() - TikTok.KeyUpdatedAt.Value <= TimeSpan.FromHours(12);
    public VerticalEncoderNote EncoderNote => GoLivePresenter.DescribeVerticalEncoder(State.Encoder, State.EncoderError);

    public string? StreamingAppWarning
    {
        get
        {
            var apps = _streamingApps.Detect();
            if (apps.StreamlabsOpen) return GoLiveWords.StreamlabsOpen;
            if (BuiltIn && apps.ObsStudioOpen) return GoLiveWords.ObsStudioOpen;
            return null;
        }
    }

    public bool ToolsMissing => _tools.Status.State != ToolsState.Ready || (BuiltIn && _tools.Status.EngineState != ToolsState.Ready);

    public string ToolsMissingText => !BuiltIn
        ? GoLiveWords.ToolsNeeded
        : _tools.Status.State == ToolsState.Installing || _tools.Status.EngineState == ToolsState.Installing
        ? GoLiveWords.ToolsDownloading
        : GoLiveWords.ToolsNeededBuiltIn;

    /// <summary>With the built-in engine, Go Live is ready as soon as the engine is running: no OBS to point anywhere.</summary>
    public bool CanControlObs => _obs.Status.State == ObsConnectionState.Connected
        && (BuiltIn ? _obs.Status.BuiltInEngine : Current.Obs.ControlStreaming);

    public bool IsLive => _relay.Status.Phase == RelayPhase.Live || _obs.Status.Streaming;
    public bool OfflineBusy => _offlineRecording.Status.Phase is StreamRecordingPhase.Starting or StreamRecordingPhase.Recording or StreamRecordingPhase.Finishing;
    public string ControlButtonText => IsLive ? GoLiveWords.StopStreaming : GoLiveWords.GoLive;

    public string BuiltInHeroText => IsLive
        ? LiveDetailText
        : CanControlObs
        ? GoLiveWords.OneClick
        : _engine.Status.Message ?? GoLiveWords.EngineStarting;

    public string LiveDetailText
    {
        get
        {
            var duration = GoLivePresenter.LiveDuration(_relay.Status, _time);
            return (string.IsNullOrWhiteSpace(duration) ? string.Empty : GoLiveWords.LiveFor(duration))
                + (BuiltIn ? GoLiveWords.StopBuiltIn : GoLiveWords.StopInObs);
        }
    }

    public string ObsButtonText => _obs.Status.State switch
    {
        ObsConnectionState.Connected => GoLiveWords.ObsConnected,
        ObsConnectionState.Connecting => GoLiveWords.ObsConnecting,
        _ => GoLiveWords.ConnectObs,
    };

    public string EstimateText => EnabledPlatformCount > 0
        ? GoLiveWords.UploadEstimate(Estimate.TotalKbps, UploadEstimateParts)
        : GoLiveWords.TurnOnPlatform;

    private string UploadEstimateParts
    {
        get
        {
            var parts = new List<string>();
            var copyKbps = Current.Relay.ObsVideoBitrateKbps + Current.Relay.ObsAudioBitrateKbps;
            var verticalKbps = FfmpegArgs.VerticalBitrateKbps(Current.Relay) + Current.Relay.ObsAudioBitrateKbps;
            if (Estimate.CopyDestinations > 0) parts.Add(GoLiveWords.LandscapePart(copyKbps, Estimate.CopyDestinations));
            if (Estimate.VerticalDestinations > 0) parts.Add(GoLiveWords.VerticalPart(verticalKbps, Estimate.VerticalDestinations));
            return string.Join(" + ", parts);
        }
    }

    public DestinationStatus? StatusFor(string id) => _relay.Status.Destinations.FirstOrDefault(d => d.Id == id);
    public string ChipText(DestinationSettings destination) => GoLivePresenter.DestinationChip(destination, StatusFor(destination.Id), _time, BuiltIn);

    public string? KeyValue(string id) => State.Keys.TryGetValue(id, out var value) ? value : _secrets.Get(SecretNames.DestinationKey(id));

    /// <summary>Starts what needs the page to be open: the chat check and the encoder look-up.</summary>
    public async Task StartAsync()
    {
        _chatGuard.Refresh();
        await DetectEncoderAsync();
    }

    public void SetDraftKey(string id, string? value) => Update(s => s with { Keys = WithKey(s.Keys, id, value) });

    public Task SaveKeyAsync(string id, string? value)
    {
        var destination = Current.Destinations.First(d => d.Id == id);
        var parts = DestinationUrl.SplitPasted(value, destination.ServerUrl);
        var key = parts.Key ?? value;
        var before = _secrets.Get(SecretNames.DestinationKey(id));
        Update(s => s with { Keys = WithKey(s.Keys, id, key) });
        using var group = _history.BeginGroup(HistoryAreas.Destinations, HistoryWords.ChangedStreamKey);
        _secrets.Set(SecretNames.DestinationKey(id), key);
        _settings.Update(s =>
        {
            var d = s.Destinations.First(x => x.Id == id);
            if (!string.IsNullOrWhiteSpace(parts.Server)) d.ServerUrl = parts.Server;
            d.KeyUpdatedAt = string.IsNullOrWhiteSpace(key) ? null : _time.GetUtcNow();
        });
        // The keys live in these two closures, in memory only. They never reach a log, a report or the list's words.
        var entry = StreamKeyChange.Entry(id, before, key, SetKey);
        if (entry is not null)
        {
            _history.Record(entry);
        }

        return Task.CompletedTask;
    }

    public void SetEnabled(string id, object? value) => _settings.Update(s => s.Destinations.First(d => d.Id == id).Enabled = value as bool? ?? string.Equals(value?.ToString(), "true", StringComparison.OrdinalIgnoreCase), HistoryWords.TurnedDestinationOnOff);

    public void SetMode(string id, string? value)
    {
        if (Enum.TryParse<DestinationMode>(value, out var mode)) _settings.Update(s => s.Destinations.First(d => d.Id == id).Mode = mode, HistoryWords.ChangedDestination);
        _ = DetectEncoderAsync();
    }

    public void SetServer(string id, string? value) => _settings.Update(s => s.Destinations.First(d => d.Id == id).ServerUrl = value?.Trim() ?? string.Empty, HistoryWords.ChangedServer, "dest.server." + id);

    public void SetDisplayName(string id, string? value) => _settings.Update(s => s.Destinations.First(d => d.Id == id).DisplayName = string.IsNullOrWhiteSpace(value) ? "Custom" : value.Trim(), HistoryWords.RenamedDestination, "dest.name." + id);

    public void ResetServer(string id) => _settings.Update(s => s.Destinations.First(d => d.Id == id).ServerUrl = id == DestinationSettings.TwitchId ? DestinationSettings.TwitchDefaultServer : DestinationSettings.YouTubeDefaultServer, HistoryWords.ResetServer);

    /// <summary>Goes live or stops, after <paramref name="confirm"/> says yes.</summary>
    public async Task ToggleLiveAsync(Func<ConfirmView, Task<bool>> confirm)
    {
        if (State.Busy) return;
        Update(s => s with { Problem = null, Busy = true });
        try
        {
            if (!CanControlObs)
            {
                return;
            }

            if (IsLive)
            {
                if (!await confirm(GoLivePresenter.ConfirmStop(BuiltIn)))
                {
                    return;
                }

                await _obs.StopStreamingAsync();
            }
            else
            {
                if (!await confirm(GoLivePresenter.ConfirmGoLive(BuiltIn)))
                {
                    return;
                }

                await _obs.StartStreamingAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not toggle streaming from Go Live.");
            var problem = BuiltIn
                ? (IsLive ? GoLiveWords.CouldntStopBuiltIn : GoLiveWords.CouldntGoLiveBuiltIn) + _masker.Mask(ObsErrors.Describe(ex, BuiltIn))
                : IsLive
                ? GoLiveWords.CouldntStopInObs
                : GoLiveWords.CouldntStartInObs;
            Update(s => s with { Problem = problem });
        }
        finally
        {
            Update(s => s with { Busy = false });
        }
    }

    public async Task ApplyNowAsync(string id)
    {
        Update(s => s with { Problem = null });
        try { await _relay.ApplyNowAsync(id); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not apply destination changes for {DestinationId}.", id);
            Update(s => s with { Problem = GoLiveWords.CouldntApply });
        }
    }

    /// <summary>The details of a platform's last problem with keys masked, ready to copy; null when there are none.</summary>
    public string? DetailsToCopy(string id)
    {
        var detail = StatusFor(id)?.LastErrorDetail;
        return string.IsNullOrWhiteSpace(detail) ? null : _masker.Mask(detail);
    }

    public async Task RegenerateKeyAsync(Func<ConfirmView, Task<bool>> confirm)
    {
        if (_relay.Status.Phase == RelayPhase.Live) return;
        if (!await confirm(GoLivePresenter.ConfirmNewKey(BuiltIn))) return;
        await _relay.RegeneratePublishKeyAsync();
        var offer = _obs.Status.State == ObsConnectionState.Connected;
        Update(s => s with { OfferObsUpdate = offer });
    }

    public async Task UpdateObsNowAsync()
    {
        await _obs.SetUpAsync(new ObsSetupOptions(SetStreamSettings: true, AddOverlay: false, EnableSoundMonitoring: false, ApplyRecommendedOutput: false));
        Update(s => s with { OfferObsUpdate = false });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _settings.Changed -= OnAnyChanged;
        _offlineRecording.Changed -= OnOfflineChanged;
        _secrets.Changed -= OnSecretChanged;
        _relay.StatusChanged -= OnAnyChanged;
        _obs.StatusChanged -= OnAnyChanged;
        _engine.StatusChanged -= OnAnyChanged;
        _obsStudio.StateChanged -= OnObsStudioChanged;
        _overlay.Changed -= OnAnyChanged;
        _tools.Changed -= OnAnyChanged;
        _studio.Changed -= OnStudioChanged;
        _chatGuard.Changed -= OnAnyChanged;
        _timer.Dispose();
    }

    private async Task DetectEncoderAsync()
    {
        if (!AnyVertical) return;
        try
        {
            var encoder = await _relay.DetectVerticalEncoderAsync();
            Update(s => s with { Encoder = encoder, EncoderError = null });
        }
        catch (Exception ex)
        {
            var error = _masker.Mask(ex.Message);
            Update(s => s with { EncoderError = error });
        }
    }

    private void SetKey(string id, string? value)
    {
        _secrets.Set(SecretNames.DestinationKey(id), value);
        Update(s => s with { Keys = WithKey(s.Keys, id, value) });
    }

    private Dictionary<string, string?> ReadKeys()
    {
        var keys = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var destination in Current.Destinations)
        {
            keys[destination.Id] = _secrets.Get(SecretNames.DestinationKey(destination.Id));
        }

        return keys;
    }

    private static Dictionary<string, string?> WithKey(IReadOnlyDictionary<string, string?> keys, string id, string? value)
    {
        var copy = new Dictionary<string, string?>(keys, StringComparer.OrdinalIgnoreCase) { [id] = value };
        return copy;
    }

    // Every change to the page's own state goes through here, so answers and events arriving together can't undo each other.
    private void Update(Func<GoLiveState, GoLiveState> change)
    {
        lock (_gate)
        {
            _state = change(_state);
        }

        Raise();
    }

    private void Raise()
    {
        lock (_gate)
        {
            if (_disposed) return;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnAnyChanged(object? sender, EventArgs e) => Raise();

    private void OnSecretChanged(object? sender, string name)
    {
        if (name.StartsWith("destination-key:", StringComparison.Ordinal))
        {
            var keys = ReadKeys();
            Update(s => s with { Keys = keys });
        }
        else
        {
            Raise();
        }
    }

    // The recorder reports its clock every second; this page only needs to know when a recording starts or ends.
    private void OnOfflineChanged(object? sender, EventArgs e)
    {
        var busy = OfflineBusy;
        lock (_gate)
        {
            if (busy == _offlineBusySeen) return;
            _offlineBusySeen = busy;
        }

        Raise();
    }

    private void OnStudioChanged(object? sender, StudioChangedEventArgs e)
    {
        if (e.Area is "chat" or "all") Raise();
    }

    private void OnObsStudioChanged(object? sender, EventArgs e)
    {
        var connected = _obsStudio.State.Connected;
        bool changed;
        lock (_gate)
        {
            changed = connected != _state.ObsConnected;
            if (changed) _state = _state with { ObsConnected = connected };
        }

        if (changed) Raise();
    }
}
