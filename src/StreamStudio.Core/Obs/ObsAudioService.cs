using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Obs;

/// <summary>
/// The mixer. Which sources are listed comes from the Studio snapshot (no extra polling); each source's volume,
/// mute and headphones setting is read once per connection and then kept up to date from OBS's events.
/// Live levels are only requested while a mixer is on screen.
/// </summary>
internal sealed class ObsAudioService : IObsAudio, IDisposable
{
    internal static TimeSpan ProbeDebounce { get; set; } = TimeSpan.FromMilliseconds(100);
    internal static readonly TimeSpan LevelsInterval = TimeSpan.FromMilliseconds(80);

    private readonly IObsConnection _obs;
    private readonly IObsStudio _studio;
    private readonly ISettingsService _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<ObsAudioService> _logger;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, Probe> _probes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _global = new(StringComparer.Ordinal);
    private string? _globalMic;
    private bool _globalLoaded;
    private int _generation;
    private bool _probeQueued;
    private bool _probeRunning;
    private ObsAudioState _state = ObsAudioState.Disconnected;
    private IReadOnlyDictionary<string, ObsAudioLevel> _levels = new Dictionary<string, ObsAudioLevel>(StringComparer.Ordinal);
    private readonly IAppVisibility? _visibility;
    private int _levelWatchers;
    private IDisposable? _levelLease;
    private bool _leasing;
    private long _lastLevelsRaised;
    private bool _disposed;

    /// <param name="visibility">Meters stop asking OBS for levels while Stream Studio's window is hidden. Null = always visible.</param>
    public ObsAudioService(IObsConnection obs, IObsStudio studio, ISettingsService settings, TimeProvider time, ILogger<ObsAudioService> logger, IAppVisibility? visibility = null)
    {
        _obs = obs;
        _studio = studio;
        _settings = settings;
        _time = time;
        _logger = logger;
        _visibility = visibility;
        _obs.Connected += OnConnected;
        _obs.Disconnected += OnDisconnected;
        _obs.EventReceived += OnObsEvent;
        _studio.StateChanged += OnStudioChanged;
        _settings.Changed += OnSettingsChanged;
        if (_visibility is not null) _visibility.Changed += OnVisibilityChanged;
        if (_obs.IsConnected) OnConnected(this, EventArgs.Empty);
    }

    public ObsAudioState State { get { lock (_gate) return _state; } }

    public event EventHandler? StateChanged;

    public IReadOnlyDictionary<string, ObsAudioLevel> Levels { get { lock (_gate) return _levels; } }

    public event EventHandler? LevelsChanged;

    public IDisposable WatchLevels()
    {
        lock (_gate) _levelWatchers++;
        UpdateLevelLease();
        return new Lease(StopWatchingLevels);
    }

    private void StopWatchingLevels()
    {
        lock (_gate) _levelWatchers = Math.Max(0, _levelWatchers - 1);
        UpdateLevelLease();
    }

    private void OnVisibilityChanged(object? sender, EventArgs e) => UpdateLevelLease();

    /// <summary>Holds the high-volume meter subscription only while a mixer is on screen and the window can be seen.</summary>
    private void UpdateLevelLease()
    {
        IDisposable? release = null;
        var acquire = false;
        lock (_gate)
        {
            if (_disposed) return;
            if (WantsLevels())
            {
                if (_levelLease is null && !_leasing) acquire = _leasing = true;
            }
            else if (_levelLease is not null)
            {
                release = _levelLease;
                _levelLease = null;
                _levels = new Dictionary<string, ObsAudioLevel>(StringComparer.Ordinal);
            }
        }

        release?.Dispose();
        if (!acquire) return;

        // Taken outside the lock: leasing may send Reidentify to OBS.
        var lease = _obs.LeaseEvents(ObsEventSubscriptions.InputVolumeMeters);
        bool keep;
        lock (_gate)
        {
            _leasing = false;
            keep = !_disposed && WantsLevels() && _levelLease is null;
            if (keep) _levelLease = lease;
        }

        if (!keep)
        {
            lease.Dispose();
            UpdateLevelLease();
        }
    }

    private bool WantsLevels() => _levelWatchers > 0 && (_visibility?.IsVisible ?? true);

    public async Task SetVolumeDbAsync(string inputName, double volumeDb, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var (field, value) = ObsAudioMath.VolumeRequest(volumeDb);
        await _obs.RequestAsync("SetInputVolume", new JsonObject { ["inputName"] = inputName, [field] = value }, cancellationToken).ConfigureAwait(false);
        var db = field == "inputVolumeMul" ? double.NegativeInfinity : value;
        PatchProbe(inputName, p => p.VolumeDb = db);
    }

    public async Task SetMutedAsync(string inputName, bool muted, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        await _obs.RequestAsync("SetInputMute", new JsonObject { ["inputName"] = inputName, ["inputMuted"] = muted }, cancellationToken).ConfigureAwait(false);
        PatchProbe(inputName, p => p.Muted = muted);
    }

    public Task SetMonitoringAsync(string inputName, bool hearInHeadphones, CancellationToken cancellationToken = default) =>
        SetMonitorTypeAsync(inputName, hearInHeadphones ? ObsAudioMath.MonitorAndOutput : ObsAudioMath.MonitorNone, cancellationToken);

    public async Task SetMonitorTypeAsync(string inputName, string monitorType, CancellationToken cancellationToken = default)
    {
        RequireConnected();
        var type = monitorType;
        await _obs.RequestAsync("SetInputAudioMonitorType", new JsonObject { ["inputName"] = inputName, ["monitorType"] = type }, cancellationToken).ConfigureAwait(false);
        PatchProbe(inputName, p => p.MonitorType = type);
    }

    public Task SetNoiseSuppressionAsync(string inputName, bool enabled, CancellationToken cancellationToken = default) =>
        SetFilterAsync(inputName, enabled, "noise_suppress_filter", ObsAudioMath.NoiseSuppressionName,
            [(ObsAudioMath.NoiseSuppressionKind, new JsonObject { ["method"] = "rnnoise" }), ("noise_suppress_filter", new JsonObject { ["suppress_level"] = -30 })],
            cancellationToken);

    public Task SetNoiseGateAsync(string inputName, bool enabled, CancellationToken cancellationToken = default) =>
        SetFilterAsync(inputName, enabled, "noise_gate_filter", ObsAudioMath.NoiseGateName, [(ObsAudioMath.NoiseGateKind, new JsonObject())], cancellationToken);

    /// <summary>Turns a mic helper on (re-enabling an existing filter, or adding one) or off (disabling it, never deleting her filter).</summary>
    private async Task SetFilterAsync(string inputName, bool enabled, string unversionedKind, string name, IReadOnlyList<(string Kind, JsonObject Settings)> kinds, CancellationToken cancellationToken)
    {
        RequireConnected();
        var filters = await ReadFiltersAsync(inputName, cancellationToken).ConfigureAwait(false);
        var matching = filters.Where(f => string.Equals(ObsSources.Unversioned(f.Kind), unversionedKind, StringComparison.Ordinal)).ToList();
        if (enabled)
        {
            if (matching.Count > 0)
            {
                if (!matching.Any(f => f.Enabled))
                {
                    await _obs.RequestAsync("SetSourceFilterEnabled", new JsonObject { ["sourceName"] = inputName, ["filterName"] = matching[0].Name, ["filterEnabled"] = true }, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                var filterName = ObsSources.UniqueName(name, filters.Select(f => f.Name));
                ObsRequestException? last = null;
                foreach (var (kind, settings) in kinds)
                {
                    try
                    {
                        await _obs.RequestAsync("CreateSourceFilter", new JsonObject
                        {
                            ["sourceName"] = inputName,
                            ["filterName"] = filterName,
                            ["filterKind"] = kind,
                            ["filterSettings"] = settings.DeepClone(),
                        }, cancellationToken).ConfigureAwait(false);
                        last = null;
                        break;
                    }
                    catch (ObsRequestException ex) when (ex.Code is 605 or 607)
                    {
                        last = ex;
                    }
                }

                if (last is not null) throw new InvalidOperationException("Your version of OBS doesn't have this filter.");
            }
        }
        else
        {
            foreach (var filter in matching.Where(f => f.Enabled))
            {
                await _obs.RequestAsync("SetSourceFilterEnabled", new JsonObject { ["sourceName"] = inputName, ["filterName"] = filter.Name, ["filterEnabled"] = false }, cancellationToken).ConfigureAwait(false);
            }
        }

        var updated = await ReadFiltersAsync(inputName, cancellationToken).ConfigureAwait(false);
        PatchProbe(inputName, p => p.Filters = updated);
    }

    private async Task<List<FilterInfo>> ReadFiltersAsync(string inputName, CancellationToken cancellationToken)
    {
        var response = await _obs.RequestAsync("GetSourceFilterList", new JsonObject { ["sourceName"] = inputName }, cancellationToken).ConfigureAwait(false);
        return ParseFilters(response);
    }

    public async Task<bool?> ToggleMicMuteAsync(CancellationToken cancellationToken = default)
    {
        if (!_obs.IsConnected) return null;
        if (State.MainMic is null) await ProbeCoreAsync(cancellationToken).ConfigureAwait(false);
        var mic = State.MainMic;
        if (mic is null) return null;
        var response = await _obs.RequestAsync("ToggleInputMute", new JsonObject { ["inputName"] = mic.Name }, cancellationToken).ConfigureAwait(false);
        var muted = ObsSources.ReadBool(response, "inputMuted") ?? !mic.Muted;
        PatchProbe(mic.Name, p => p.Muted = muted);
        return muted;
    }

    private void OnConnected(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            _generation++;
            _probes.Clear();
            _global.Clear();
            _globalMic = null;
            _globalLoaded = false;
        }

        SetState(new ObsAudioState(true, true, []));
        QueueProbe();
    }

    private void OnDisconnected(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            _generation++;
            _probes.Clear();
            _global.Clear();
            _globalMic = null;
            _globalLoaded = false;
            _levels = new Dictionary<string, ObsAudioLevel>(StringComparer.Ordinal);
        }

        SetState(ObsAudioState.Disconnected);
        RaiseLevels(force: true);
    }

    private void OnStudioChanged(object? sender, EventArgs e) => QueueProbe();

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_obs.IsConnected) Rebuild();
    }

    private void OnObsEvent(object? sender, ObsEvent e)
    {
        try
        {
            HandleEvent(e);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't apply the OBS audio event {EventType}.", e.EventType);
        }
    }

    private void HandleEvent(ObsEvent e)
    {
        var data = e.EventData;
        switch (e.EventType)
        {
            case "InputVolumeMeters":
                OnLevels(data);
                break;
            case "InputMuteStateChanged":
                if (ObsSources.ReadString(data, "inputName") is { } mutedInput && ObsSources.ReadBool(data, "inputMuted") is { } muted) PatchProbe(mutedInput, p => p.Muted = muted);
                break;
            case "InputVolumeChanged":
                if (ObsSources.ReadString(data, "inputName") is { } volumeInput)
                {
                    var db = ObsSources.ReadDouble(data, "inputVolumeMul") is { } mul ? ObsAudioMath.MulToDb(mul) : ObsSources.ReadDouble(data, "inputVolumeDb") ?? 0;
                    PatchProbe(volumeInput, p => p.VolumeDb = db);
                }

                break;
            case "InputAudioMonitorTypeChanged":
                if (ObsSources.ReadString(data, "inputName") is { } monitorInput && ObsSources.ReadString(data, "monitorType") is { } type) PatchProbe(monitorInput, p => p.MonitorType = type);
                break;
            case "SourceFilterCreated":
                if (ObsSources.ReadString(data, "sourceName") is { } created && ObsSources.ReadString(data, "filterName") is { } createdName)
                {
                    var kind = ObsSources.ReadString(data, "filterKind") ?? string.Empty;
                    PatchFilters(created, list => list.Add(new FilterInfo(createdName, kind, true)));
                }

                break;
            case "SourceFilterRemoved":
                if (ObsSources.ReadString(data, "sourceName") is { } removed && ObsSources.ReadString(data, "filterName") is { } removedName)
                {
                    PatchFilters(removed, list => list.RemoveAll(f => f.Name == removedName));
                }

                break;
            case "SourceFilterEnableStateChanged":
                if (ObsSources.ReadString(data, "sourceName") is { } toggled && ObsSources.ReadString(data, "filterName") is { } toggledName && ObsSources.ReadBool(data, "filterEnabled") is { } filterEnabled)
                {
                    PatchFilters(toggled, list =>
                    {
                        var at = list.FindIndex(f => f.Name == toggledName);
                        if (at >= 0) list[at] = list[at] with { Enabled = filterEnabled };
                    });
                }

                break;
            case "SourceFilterNameChanged":
                if (ObsSources.ReadString(data, "sourceName") is { } renamedSource && ObsSources.ReadString(data, "oldFilterName") is { } oldFilter && ObsSources.ReadString(data, "filterName") is { } newFilter)
                {
                    PatchFilters(renamedSource, list =>
                    {
                        var at = list.FindIndex(f => f.Name == oldFilter);
                        if (at >= 0) list[at] = list[at] with { Name = newFilter };
                    });
                }

                break;
            case "InputNameChanged":
                if (ObsSources.ReadString(data, "oldInputName") is { } oldName && ObsSources.ReadString(data, "inputName") is { } newName)
                {
                    lock (_gate)
                    {
                        if (_probes.Remove(oldName, out var probe)) _probes[newName] = probe;
                        if (_global.Remove(oldName)) _global.Add(newName);
                        if (_globalMic == oldName) _globalMic = newName;
                    }

                    if (string.Equals(_settings.Current.Obs.MicInputName, oldName, StringComparison.Ordinal))
                    {
                        _settings.Update(s => s.Obs.MicInputName = newName);
                    }
                }

                break;
            case "InputRemoved":
                if (ObsSources.ReadString(data, "inputName") is { } gone)
                {
                    lock (_gate) _probes.Remove(gone);
                }

                break;
        }
    }

    private void OnLevels(JsonElement data)
    {
        // Levels are passed on at most every LevelsInterval, so a message in between would be replaced before anyone saw it.
        if (!LevelsDue()) return;
        if (!data.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array) return;
        var levels = new Dictionary<string, ObsAudioLevel>(StringComparer.Ordinal);
        foreach (var input in inputs.EnumerateArray())
        {
            var name = ObsSources.ReadString(input, "inputName");
            if (name is null || !input.TryGetProperty("inputLevelsMul", out var channels) || channels.ValueKind != JsonValueKind.Array) continue;
            levels[name] = ParseLevel(channels);
        }

        lock (_gate)
        {
            if (_levelWatchers == 0) return;
            _levels = levels;
        }

        RaiseLevels(force: false);
    }

    private bool LevelsDue()
    {
        var now = _time.GetTimestamp();
        lock (_gate)
        {
            return _levelWatchers > 0 && (_lastLevelsRaised == 0 || _time.GetElapsedTime(_lastLevelsRaised, now) >= LevelsInterval);
        }
    }

    /// <summary>The loudest channel: [magnitude, peak, input peak] multipliers per channel, as dB.</summary>
    internal static ObsAudioLevel ParseLevel(JsonElement channels)
    {
        double peak = 0, inputPeak = 0;
        foreach (var channel in channels.EnumerateArray())
        {
            if (channel.ValueKind != JsonValueKind.Array) continue;
            var index = 0;
            foreach (var value in channel.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var v) && double.IsFinite(v))
                {
                    if (index == 1) peak = Math.Max(peak, Math.Abs(v));
                    else if (index == 2) inputPeak = Math.Max(inputPeak, Math.Abs(v));
                }

                index++;
            }
        }

        return new ObsAudioLevel(ObsAudioMath.MulToDb(peak), ObsAudioMath.MulToDb(inputPeak));
    }

    private void RaiseLevels(bool force)
    {
        var now = _time.GetTimestamp();
        lock (_gate)
        {
            if (!force && _lastLevelsRaised != 0 && _time.GetElapsedTime(_lastLevelsRaised, now) < LevelsInterval) return;
            _lastLevelsRaised = now;
        }

        try
        {
            LevelsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A level meter listener failed.");
        }
    }

    private void QueueProbe()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _probeQueued = true;
            if (_probeRunning) return;
            _probeRunning = true;
        }

        _ = Task.Run(ProbeLoopAsync);
    }

    private async Task ProbeLoopAsync()
    {
        var token = _lifetime.Token;
        while (true)
        {
            try
            {
                await Task.Delay(ProbeDebounce, token).ConfigureAwait(false);
                lock (_gate)
                {
                    if (!_probeQueued || _disposed)
                    {
                        _probeRunning = false;
                        return;
                    }

                    _probeQueued = false;
                }

                await ProbeCoreAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                lock (_gate) _probeRunning = false;
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Couldn't read audio from OBS.");
            }
        }
    }

    /// <summary>Reads volume, mute and headphones for sources not seen yet on this connection, then rebuilds the mixer.</summary>
    private async Task ProbeCoreAsync(CancellationToken cancellationToken)
    {
        if (!_obs.IsConnected) return;
        var studio = _studio.State;
        int generation;
        bool loadGlobal;
        lock (_gate)
        {
            generation = _generation;
            loadGlobal = !_globalLoaded;
        }

        if (!studio.Connected || (studio.Loading && studio.Scenes.Count == 0))
        {
            Rebuild();
            return;
        }

        if (loadGlobal)
        {
            try
            {
                var special = await _obs.RequestAsync("GetSpecialInputs", null, cancellationToken).ConfigureAwait(false);
                lock (_gate)
                {
                    if (generation != _generation) return;
                    foreach (var key in new[] { "desktop1", "desktop2", "mic1", "mic2", "mic3", "mic4" })
                    {
                        if (ObsSources.ReadString(special, key) is { Length: > 0 } name) _global.Add(name);
                    }

                    _globalMic = ObsSources.ReadString(special, "mic1");
                    _globalLoaded = true;
                }
            }
            catch (ObsRequestException)
            {
                lock (_gate) _globalLoaded = true;
            }
        }

        string[] toProbe;
        lock (_gate)
        {
            toProbe = Candidates(studio, _global).Where(n => !_probes.ContainsKey(n)).ToArray();
        }

        if (toProbe.Length > 0)
        {
            var requests = new List<ObsBatchRequest>(toProbe.Length * 4);
            foreach (var name in toProbe)
            {
                requests.Add(new("GetInputVolume", new JsonObject { ["inputName"] = name }));
                requests.Add(new("GetInputMute", new JsonObject { ["inputName"] = name }));
                requests.Add(new("GetInputAudioMonitorType", new JsonObject { ["inputName"] = name }));
                requests.Add(new("GetSourceFilterList", new JsonObject { ["sourceName"] = name }));
            }

            var results = await _obs.RequestBatchAsync(requests, false, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (generation != _generation) return;
                for (var i = 0; i < toProbe.Length; i++)
                {
                    var at = i * 4;
                    if (at + 3 >= results.Count) break;
                    var volume = results[at];
                    if (!volume.Success)
                    {
                        // 604: this source has no audio. Anything else: try again next time.
                        if (volume.Code == ObsRequestException.InvalidResourceState) _probes[toProbe[i]] = new Probe { HasAudio = false };
                        continue;
                    }

                    _probes[toProbe[i]] = new Probe
                    {
                        HasAudio = true,
                        VolumeDb = ObsSources.ReadDouble(volume.ResponseData, "inputVolumeMul") is { } mul ? ObsAudioMath.MulToDb(mul) : ObsSources.ReadDouble(volume.ResponseData, "inputVolumeDb") ?? 0,
                        Muted = results[at + 1].Success && ObsSources.ReadBool(results[at + 1].ResponseData, "inputMuted") == true,
                        MonitorType = (results[at + 2].Success ? ObsSources.ReadString(results[at + 2].ResponseData, "monitorType") : null) ?? ObsAudioMath.MonitorNone,
                        Filters = results[at + 3].Success ? ParseFilters(results[at + 3].ResponseData) : null,
                    };
                }
            }
        }

        Rebuild();
    }

    /// <summary>Sources that can be in the mixer: anything audio-only, the global audio from OBS's settings, and everything in the scene viewers see.</summary>
    internal static IReadOnlyCollection<string> Candidates(ObsStudioState studio, IReadOnlySet<string> global)
    {
        // The wizard's hidden helpers aren't hers yet (and a helper mic must never become "the mic" the hotkey mutes).
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in studio.Inputs)
        {
            if (studio.IsDraft(input.Name)) continue;
            if (ObsSources.IsAudioOnly(input.SourceKind) || global.Contains(input.Name)) result.Add(input.Name);
        }

        var inputs = new HashSet<string>(studio.Inputs.Select(i => i.Name), StringComparer.Ordinal);
        foreach (var name in ReachableFrom(studio, studio.ProgramScene, enabledOnly: false))
        {
            if (inputs.Contains(name) && !studio.IsDraft(name)) result.Add(name);
        }

        return result;
    }

    /// <summary>Every source in a scene, including inside scenes nested in it (OBS doesn't list what's inside groups here).</summary>
    internal static IReadOnlyList<string> ReachableFrom(ObsStudioState studio, string? sceneName, bool enabledOnly)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        if (sceneName is not null) queue.Enqueue(sceneName);
        while (queue.Count > 0)
        {
            var name = queue.Dequeue();
            if (!visited.Add(name)) continue;
            var scene = studio.FindScene(name);
            if (scene is null) continue;
            foreach (var item in scene.Items)
            {
                if (enabledOnly && !item.Enabled) continue;
                if (item.Kind == ObsSourceKind.Scene) queue.Enqueue(item.SourceName);
                else if (seen.Add(item.SourceName)) result.Add(item.SourceName);
            }
        }

        return result;
    }

    private void Rebuild()
    {
        var studio = _studio.State;
        ObsAudioState next;
        lock (_gate)
        {
            if (!_obs.IsConnected)
            {
                next = ObsAudioState.Disconnected;
            }
            else
            {
                var probes = _probes.Where(p => p.Value.HasAudio).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                next = BuildState(studio, probes, _global, _globalMic, _settings.Current.Obs.MicInputName, loading: studio.Loading && studio.Scenes.Count == 0);
            }
        }

        SetState(next);
    }

    internal static ObsAudioState BuildState(ObsStudioState studio, IReadOnlyDictionary<string, Probe> probes, IReadOnlySet<string> global, string? globalMic, string? preferredMic, bool loading)
    {
        var candidates = Candidates(studio, global);
        var heard = new HashSet<string>(ReachableFrom(studio, studio.ProgramScene, enabledOnly: true), StringComparer.Ordinal);
        var programOrder = ReachableFrom(studio, studio.ProgramScene, enabledOnly: false).Select((name, index) => (name, index)).ToDictionary(x => x.name, x => x.index, StringComparer.Ordinal);
        var channels = new List<ObsAudioChannel>();
        foreach (var name in candidates)
        {
            if (!probes.TryGetValue(name, out var probe)) continue;
            var kind = studio.FindInput(name)?.SourceKind ?? ObsSourceKind.Other;
            var isGlobal = global.Contains(name);
            bool? suppression = null, gate = null;
            if (kind == ObsSourceKind.Microphone && probe.Filters is { } filters)
            {
                suppression = filters.Any(f => f.Enabled && ObsSources.Unversioned(f.Kind) == "noise_suppress_filter");
                gate = filters.Any(f => f.Enabled && ObsSources.Unversioned(f.Kind) == "noise_gate_filter");
            }

            channels.Add(new ObsAudioChannel(name, kind, probe.VolumeDb, probe.Muted, probe.MonitorType, false, isGlobal, isGlobal || heard.Contains(name), suppression, gate));
        }

        var main = PickMainMic(channels, globalMic, preferredMic);
        var ordered = channels
            .Select(c => c.Name == main ? c with { IsMainMic = true } : c)
            .OrderBy(c => c.IsMainMic ? 0 : c.Kind switch { ObsSourceKind.Microphone => 1, ObsSourceKind.DesktopAudio => 2, ObsSourceKind.AppAudio => 3, _ => 4 })
            .ThenBy(c => programOrder.TryGetValue(c.Name, out var at) ? at : int.MaxValue)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        return new ObsAudioState(true, loading, ordered);
    }

    /// <summary>The mic the mute button and hotkey control: her choice, else OBS's "Mic/Aux", else the first mic (one viewers can hear first).</summary>
    internal static string? PickMainMic(IReadOnlyList<ObsAudioChannel> channels, string? globalMic, string? preferredMic)
    {
        var mics = channels.Where(c => c.Kind == ObsSourceKind.Microphone).ToList();
        if (preferredMic is not null && mics.Any(m => m.Name == preferredMic)) return preferredMic;
        if (globalMic is not null && mics.Any(m => m.Name == globalMic)) return globalMic;
        return mics.OrderByDescending(m => m.Heard).ThenBy(m => m.Name, StringComparer.Ordinal).FirstOrDefault()?.Name;
    }

    internal static List<FilterInfo> ParseFilters(JsonElement response)
    {
        var result = new List<FilterInfo>();
        if (!response.TryGetProperty("filters", out var filters) || filters.ValueKind != JsonValueKind.Array) return result;
        foreach (var filter in filters.EnumerateArray())
        {
            var name = ObsSources.ReadString(filter, "filterName");
            if (name is null) continue;
            result.Add(new FilterInfo(name, ObsSources.ReadString(filter, "filterKind") ?? string.Empty, ObsSources.ReadBool(filter, "filterEnabled") ?? true));
        }

        return result;
    }

    private void PatchProbe(string inputName, Action<Probe> change)
    {
        lock (_gate)
        {
            if (!_probes.TryGetValue(inputName, out var probe) || !probe.HasAudio) return;
            change(probe);
        }

        Rebuild();
    }

    private void PatchFilters(string sourceName, Action<List<FilterInfo>> change)
    {
        lock (_gate)
        {
            if (!_probes.TryGetValue(sourceName, out var probe) || !probe.HasAudio || probe.Filters is null) return;
            var copy = new List<FilterInfo>(probe.Filters);
            change(copy);
            probe.Filters = copy;
        }

        Rebuild();
    }

    private void SetState(ObsAudioState next)
    {
        lock (_gate)
        {
            if (StateEquals(_state, next)) return;
            _state = next;
        }

        try
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "A mixer listener failed.");
        }
    }

    private static bool StateEquals(ObsAudioState a, ObsAudioState b) =>
        a.Connected == b.Connected && a.Loading == b.Loading && a.Channels.SequenceEqual(b.Channels);

    private void RequireConnected()
    {
        if (!_obs.IsConnected) throw new ObsException("OBS isn't connected.");
    }

    public void Dispose()
    {
        IDisposable? lease;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            lease = _levelLease;
            _levelLease = null;
        }

        lease?.Dispose();
        _obs.Connected -= OnConnected;
        _obs.Disconnected -= OnDisconnected;
        _obs.EventReceived -= OnObsEvent;
        _studio.StateChanged -= OnStudioChanged;
        _settings.Changed -= OnSettingsChanged;
        if (_visibility is not null) _visibility.Changed -= OnVisibilityChanged;
        _lifetime.Cancel();
    }

    internal sealed record FilterInfo(string Name, string Kind, bool Enabled);

    internal sealed class Probe
    {
        public bool HasAudio { get; set; }
        public double VolumeDb { get; set; }
        public bool Muted { get; set; }
        public string MonitorType { get; set; } = ObsAudioMath.MonitorNone;
        public List<FilterInfo>? Filters { get; set; }
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) release();
        }
    }
}
