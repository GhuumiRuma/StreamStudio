using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Relay;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;
using StreamStudio.Core.Tools;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>The camera's own choices on the second step (sound, size, frame rate, colour), and the lists they pick from.</summary>
public sealed record AddSourceCamera(
    IReadOnlyList<ObsListItem> AudioDevices,
    IReadOnlyList<ObsListItem> Resolutions,
    IReadOnlyList<ObsListItem> FrameRates,
    IReadOnlyList<ObsListItem> VideoFormats,
    bool ListsLoading,
    bool UseCustomAudio,
    bool SettingsTouched,
    string AudioDevice,
    string Resolution,
    long FrameInterval,
    int VideoFormat,
    int Buffering,
    bool KeepRunning,
    bool Flip,
    string ColorSpace,
    string ColorRange,
    IReadOnlyDictionary<string, string> Users)
{
    public static AddSourceCamera Initial { get; } = new(
        [], [], [], [], false, false, false, "", "",
        ObsDShowSettings.FpsMatchStream, ObsDShowSettings.VideoFormatAny, ObsDShowSettings.BufferingAuto,
        false, false, "default", "default", new Dictionary<string, string>());
}

/// <summary>Everything the "Add a source" window shows: step one's choices, or step two's form for the chosen kind.</summary>
public sealed record AddSourceState(
    ObsStudioState Studio,
    string SceneName,
    IReadOnlyList<SourceTypeChoice>? Choices,
    ObsNewSourceType? Type,
    string Name,
    bool NameTouched,
    ObsSourceDraft? Draft,
    IReadOnlyList<ObsListItem> Devices,
    bool DevicesLoading,
    string? DeviceError,
    string Device,
    bool DeviceTouched,
    AddSourceCamera Camera,
    string? PictureMediaId,
    string? FilePath,
    bool Loop,
    ObsTextStyle Text,
    string Url,
    int Width,
    int Height,
    string Placement,
    bool EveryScene,
    bool Saving,
    string? Error,
    bool GettingGameFiles,
    string? GameFilesProblem,
    int LoadVersion)
{
    public static AddSourceState Initial { get; } = new(
        ObsStudioState.Disconnected(""), "", null, null, "", false, null, [], false, null, "", false, AddSourceCamera.Initial,
        null, null, true, ObsSources.DefaultTextStyle, "", 0, 0, "", false, false, null, false, null, 0);

    public string Title => AddSourceWords.Title(Type, SceneName);

    public string? NameIssue => ObsSources.NameProblem(Name, ObsSources.AllNames(Studio), Draft?.InputName);

    public string? ShownNameIssue => NameTouched ? NameIssue : null;

    /// <summary>The camera this one would clash with: another source already showing the chosen camera.</summary>
    public string? CameraUser =>
        Type == ObsNewSourceType.Camera && Device.Length > 0 && Camera.Users.TryGetValue(Device, out var user)
        && !string.Equals(user, Draft?.InputName, StringComparison.Ordinal) && Studio.FindInput(user) is not null
            ? user
            : null;

    public static bool HasPlacement(ObsNewSourceType type) => type != ObsNewSourceType.Overlay && !ObsSources.IsAudioOnly(ObsSources.KindFor(type));

    public ObsLayoutPreset? PlacementFor(ObsNewSourceType type) =>
        HasPlacement(type) && Enum.TryParse<ObsLayoutPreset>(Placement, out var preset) ? preset : null;

    public string? UnavailableReason(SourceTypeChoice choice)
    {
        if (!choice.Available)
        {
            return choice.UnavailableReason;
        }

        return choice.Type == ObsNewSourceType.Overlay && Studio.FindScene(SceneName)?.Contains(Studio.OverlaySourceName) == true
            ? AddSourceWords.AlreadyInScene
            : null;
    }

    /// <summary>Why "Add it" can't be pressed yet, in plain words, or null when it can.</summary>
    public string? MissingReason
    {
        get
        {
            if (Type is not { } type)
            {
                return null;
            }

            if (!Studio.Connected)
            {
                return AddSourceWords.NotConnected;
            }

            if (Studio.FindScene(SceneName) is null)
            {
                return AddSourceWords.SceneGone;
            }

            if (type != ObsNewSourceType.Overlay && NameIssue is { } nameIssue)
            {
                return nameIssue;
            }

            if (ObsSources.NeedsDevicePicker(type))
            {
                if (DevicesLoading)
                {
                    return AddSourceWords.GettingList;
                }

                if (Device.Length == 0)
                {
                    switch (type)
                    {
                        case ObsNewSourceType.Camera: return AddSourceWords.PickCamera;
                        case ObsNewSourceType.Screen: return AddSourceWords.PickScreen;
                        case ObsNewSourceType.Window: return AddSourceWords.PickWindow;
                        case ObsNewSourceType.AppAudio: return AddSourceWords.PickApp;
                    }
                }
            }

            return type switch
            {
                ObsNewSourceType.Picture when PictureMediaId is null && FilePath is null => AddSourceWords.PickPicture,
                ObsNewSourceType.Video when FilePath is null => AddSourceWords.ChooseVideo,
                ObsNewSourceType.Text when string.IsNullOrWhiteSpace(Text.Text) => AddSourceWords.TypeText,
                ObsNewSourceType.WebPage when ObsSources.WebAddress(Url) is null => AddSourceWords.TypeAddress,
                ObsNewSourceType.Overlay when Studio.FindScene(SceneName)?.Contains(Studio.OverlaySourceName) == true => AddSourceWords.AlreadyInScene,
                _ => null,
            };
        }
    }
}

/// <summary>
/// The "Add a source" window's logic: the two steps, the device lists (with the hidden helper source they need), the
/// camera's extra choices and adding. The window only draws it. <see cref="Changed"/> can arrive on any thread.
/// </summary>
public sealed class AddSourceModel : IDisposable
{
    private readonly IObsStudio _obs;
    private readonly IObsAudio _audio;
    private readonly IMediaLibrary _media;
    private readonly AppPaths _paths;
    private readonly EngineChanges _changes;
    private readonly IEngineSupervisor _supervisor;
    private readonly IToolsManager _tools;
    private readonly IRelayEngine _relay;
    private readonly IObsController _controller;
    private readonly ISettingsService _settings;
    private readonly ILogger<AddSourceModel> _logger;
    private readonly object _lock = new();
    private AddSourceState _state = AddSourceState.Initial;
    private bool _subscribed;
    private bool _focusStep;
    private bool _disposed;

    public AddSourceModel(
        IObsStudio obs,
        IObsAudio audio,
        IMediaLibrary media,
        AppPaths paths,
        EngineChanges changes,
        IEngineSupervisor supervisor,
        IToolsManager tools,
        IRelayEngine relay,
        IObsController controller,
        ISettingsService settings,
        ILogger<AddSourceModel> logger)
    {
        _obs = obs;
        _audio = audio;
        _media = media;
        _paths = paths;
        _changes = changes;
        _supervisor = supervisor;
        _tools = tools;
        _relay = relay;
        _controller = controller;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>Raised after the state changed, on any thread.</summary>
    public event EventHandler? Changed;

    public AddSourceState State
    {
        get
        {
            lock (_lock) return _state;
        }
    }

    /// <summary>How game capture is set up in the built-in engine; null in own-OBS mode or before the engine has started.</summary>
    public EngineGameCaptureInfo? GameCapture => BuiltIn ? _supervisor.Current?.Info.GameCapture : null;

    public bool StreamIsLive => _relay.Status.Phase == RelayPhase.Live || _controller.Status.Streaming;

    private bool BuiltIn => _settings.Current.UsesBuiltInEngine();

    /// <summary>The window asks once after it moved focus to the step: true when the step should take focus next.</summary>
    public bool TakeFocusRequest()
    {
        lock (_lock)
        {
            var wanted = _focusStep;
            _focusStep = false;
            return wanted;
        }
    }

    public ObsAudioChannel? GlobalChannel(ObsNewSourceType type)
    {
        var kind = ObsSources.KindFor(type);
        return _audio.State.Channels.FirstOrDefault(c => c.IsGlobal && c.Kind == kind);
    }

    // ---------- Opening and leaving ----------

    public async Task OpenedAsync(string sceneName)
    {
        Update(s => s with { SceneName = sceneName, Studio = _obs.State });
        if (!_subscribed)
        {
            _obs.StateChanged += OnStudioChanged;
            _subscribed = true;
        }

        await ClearStepAsync();
        Update(s => s with { Choices = null });
        SetFocusRequest();
        IReadOnlyCollection<string>? kinds = null;
        try
        {
            kinds = await _obs.GetInputKindsAsync();
        }
        catch (Exception ex)
        {
            // Offer everything; adding says so if OBS can't.
            _logger.LogInformation(ex, "The list of what can be added could not be read.");
        }

        var choices = StudioPresenter.SourceTypes(kinds, BuiltIn);
        Update(s => s with { Choices = choices });
    }

    /// <summary>The window closed: stop listening and drop the hidden helper source.</summary>
    public async Task ClosedAsync()
    {
        Unsubscribe();
        await ClearStepAsync();
    }

    public async Task BackAsync()
    {
        if (State.Saving)
        {
            return;
        }

        await ClearStepAsync();
        SetFocusRequest();
    }

    /// <summary>Back to step 1, removing the hidden helper source the device list needed (if any).</summary>
    public async Task ClearStepAsync()
    {
        ObsSourceDraft? draft = null;
        Update(s =>
        {
            draft = s.Draft;
            return s with
            {
                LoadVersion = s.LoadVersion + 1,
                Draft = null,
                Type = null,
                Name = "",
                NameTouched = false,
                Devices = [],
                DevicesLoading = false,
                DeviceError = null,
                Device = "",
                DeviceTouched = false,
                Camera = AddSourceCamera.Initial,
                PictureMediaId = null,
                FilePath = null,
                Loop = true,
                Text = ObsSources.DefaultTextStyle,
                Url = "",
                Placement = "",
                EveryScene = false,
                Error = null,
                GameFilesProblem = null,
            };
        });
        if (draft is not null)
        {
            await CancelQuietlyAsync(draft);
        }
    }

    public void Dispose()
    {
        ObsSourceDraft? draft;
        lock (_lock)
        {
            _disposed = true;
            draft = _state.Draft;
            _state = _state with { Draft = null };
        }

        Unsubscribe();
        if (draft is not null)
        {
            _ = CancelQuietlyAsync(draft);
        }
    }

    // ---------- Step 1: what to add ----------

    public async Task PickAsync(ObsNewSourceType type, string? reason)
    {
        if (reason is not null || State.Saving)
        {
            return;
        }

        await ClearStepAsync();
        SetFocusRequest();
        Update(s =>
        {
            var all = ObsSources.AllNames(s.Studio);
            return s with
            {
                Type = type,
                Name = type == ObsNewSourceType.Overlay ? s.Studio.OverlaySourceName : ObsSources.UniqueName(ObsSources.DefaultName(type), all),
                Placement = ObsSources.DefaultPlacement(type)?.ToString() ?? "",
                EveryScene = ObsSources.DefaultAddToAllScenes(type),
                Width = s.Studio.Video?.BaseWidth is > 0 and var width ? width : 1920,
                Height = s.Studio.Video?.BaseHeight is > 0 and var height ? height : 1080,
            };
        });
        if (!ObsSources.NeedsDevicePicker(type))
        {
            return;
        }

        if (type == ObsNewSourceType.Camera)
        {
            await Task.WhenAll(LoadDevicesAsync(), LoadCameraUsersAsync());
            await LoadDShowListsAsync();
        }
        else
        {
            await LoadDevicesAsync();
        }
    }

    // ---------- Step 2: set it up ----------

    public void SetName(string? name) => Update(s => s with { Name = name ?? "", NameTouched = true, Error = null });

    public void SetDevice(string value)
    {
        Update(s => WithCameraDefaults(s with { Device = value, DeviceTouched = true }) with { Error = null });
        _ = LoadDShowListsAsync();
    }

    public async Task LoadDevicesAsync()
    {
        var start = State;
        if (start.Type is not { } type || !ObsSources.NeedsDevicePicker(type))
        {
            return;
        }

        var version = Update(s => s with { LoadVersion = s.LoadVersion + 1, DevicesLoading = true, DeviceError = null }).LoadVersion;
        IReadOnlyList<ObsListItem> items = [];
        ObsSourceDraft? created = null;
        string? error = null;
        try
        {
            if (start.Draft is { } draft)
            {
                items = await _obs.ListDeviceChoicesAsync(type, draft.InputName);
            }
            else
            {
                (items, created) = await _obs.GetDeviceChoicesAsync(type, start.SceneName);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The list of devices could not be read.");
            error = AddSourceWords.CouldntGetList + Describe(ex);
        }

        // Back, another type or closing meanwhile: the hidden helper source isn't needed any more.
        var stale = false;
        Update(s =>
        {
            if (s.LoadVersion != version || s.Type != type || _disposed)
            {
                stale = true;
                return s;
            }

            if (created is not null)
            {
                s = s with { Draft = created, Name = s.NameTouched ? s.Name : created.InputName };
            }

            s = s with { Devices = ObsSources.PickableChoices(items), DevicesLoading = false, DeviceError = error };
            return WithCameraDefaults(WithDefaultDevice(s, type));
        });
        if (stale && created is not null)
        {
            await CancelQuietlyAsync(created);
        }
    }

    public async Task LoadDShowListsAsync()
    {
        var start = State;
        if (start.Type != ObsNewSourceType.Camera || start.Draft is not { } draft || _disposed)
        {
            return;
        }

        Update(s => s with { Camera = s.Camera with { ListsLoading = true } });
        try
        {
            var audio = _obs.GetListItemsAsync(draft.InputName, "audio_device_id");
            var sizes = _obs.GetListItemsAsync(draft.InputName, "resolution");
            var rates = _obs.GetListItemsAsync(draft.InputName, "frame_interval");
            var formats = _obs.GetListItemsAsync(draft.InputName, "video_format");
            await Task.WhenAll(audio, sizes, rates, formats);
            Update(s => s.Type != ObsNewSourceType.Camera || _disposed
                ? s
                : s with
                {
                    Camera = s.Camera with
                    {
                        AudioDevices = ObsSources.PickableChoices(audio.Result),
                        Resolutions = ObsSources.CameraSizes(sizes.Result),
                        FrameRates = ObsSources.PickableChoices(rates.Result).Where(i => i.Value != "-1" && i.Value != "0").ToArray(),
                        VideoFormats = ObsSources.PickableChoices(formats.Result).Where(i => i.Value != "0").ToArray(),
                    },
                });
        }
        catch (Exception ex)
        {
            // These are convenience choices; the camera can still be added with safe defaults.
            _logger.LogInformation(ex, "The camera's extra choices could not be read.");
        }
        finally
        {
            Update(s => s with { Camera = s.Camera with { ListsLoading = false } });
        }
    }

    public void SetCameraAudioMode(bool custom) => Update(s => s with { Camera = s.Camera with { UseCustomAudio = custom, SettingsTouched = true } });

    public void SetCameraAudioDevice(string? value) => Update(s => s with { Camera = s.Camera with { AudioDevice = value ?? "", SettingsTouched = true } });

    public void SetCameraResolution(string? value) => Update(s => s with { Camera = s.Camera with { Resolution = value ?? "" } });

    public void SetCameraFrameInterval(string? value)
    {
        if (long.TryParse(value, out var v)) Update(s => s with { Camera = s.Camera with { FrameInterval = v, SettingsTouched = true } });
    }

    public void SetCameraVideoFormat(string? value)
    {
        if (int.TryParse(value, out var v)) Update(s => s with { Camera = s.Camera with { VideoFormat = v, SettingsTouched = true } });
    }

    public void SetCameraBuffering(string? value)
    {
        if (int.TryParse(value, out var v)) Update(s => s with { Camera = s.Camera with { Buffering = v, SettingsTouched = true } });
    }

    public void SetCameraKeepRunning(bool value) => Update(s => s with { Camera = s.Camera with { KeepRunning = value, SettingsTouched = true } });

    public void SetCameraFlip(bool value) => Update(s => s with { Camera = s.Camera with { Flip = value, SettingsTouched = true } });

    public void SetCameraColorSpace(string? value) => Update(s => s with { Camera = s.Camera with { ColorSpace = value ?? "default", SettingsTouched = true } });

    public void SetCameraColorRange(string? value) => Update(s => s with { Camera = s.Camera with { ColorRange = value ?? "default", SettingsTouched = true } });

    /// <summary>Which camera each existing camera source shows, so the same camera isn't opened twice.</summary>
    private async Task LoadCameraUsersAsync()
    {
        IReadOnlyDictionary<string, string> users;
        try
        {
            users = await _obs.GetCameraUsersAsync();
        }
        catch (Exception ex)
        {
            // Not knowing only means no "already used" warning.
            _logger.LogInformation(ex, "Which cameras are in use could not be read.");
            return;
        }

        Update(s =>
        {
            if (s.Type != ObsNewSourceType.Camera || _disposed)
            {
                return s;
            }

            s = s with { Camera = s.Camera with { Users = users } };
            return s.DevicesLoading ? s : WithCameraDefaults(WithDefaultDevice(s, ObsNewSourceType.Camera));
        });
    }

    public void PicturePicked(string? mediaId, string? filePath, string name)
    {
        Update(s => s with { PictureMediaId = mediaId, FilePath = filePath, Error = null });
        SuggestName(name);
    }

    public void ClearError() => Update(s => s with { Error = null });

    public void FilePickerFailed() => Update(s => s with { Error = AddSourceWords.CouldntOpenPicker });

    public void VideoPicked(string path)
    {
        Update(s => s with { FilePath = path });
        SuggestName(Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>Names a picture or video after its file, unless a name was typed.</summary>
    private void SuggestName(string? baseName) => Update(s =>
    {
        if (s.NameTouched || s.Type is not { } type || string.IsNullOrWhiteSpace(baseName))
        {
            return s;
        }

        var all = ObsSources.AllNames(s.Studio);
        var trimmed = baseName.Trim();
        var name = ObsSources.UniqueName(trimmed.Length > 60 ? trimmed[..60] : trimmed, all);
        return s with { Name = string.IsNullOrWhiteSpace(name) ? ObsSources.UniqueName(ObsSources.DefaultName(type), all) : name };
    });

    public void SetLoop(bool value) => Update(s => s with { Loop = value });

    public void SetUrl(string? url) => Update(s => s with { Url = url ?? "", Error = null });

    public void SetText(ObsTextStyle text) => Update(s => s with { Text = text });

    public void SetWidth(string? value)
    {
        if (int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var v))
        {
            Update(s => s with { Width = Math.Clamp(v, 16, 7680) });
        }
    }

    public void SetHeight(string? value)
    {
        if (int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var v))
        {
            Update(s => s with { Height = Math.Clamp(v, 16, 4320) });
        }
    }

    public void SetPlacement(string? value) => Update(s => s with { Placement = value ?? "" });

    public void SetEveryScene(bool value) => Update(s => s with { EveryScene = value });

    // ---------- Adding ----------

    /// <summary>Adds the source; returns the new item's id, or null when it can't (the reason is in the state).</summary>
    public async Task<int?> SubmitAsync()
    {
        Update(s => s with { NameTouched = true });
        var start = State;
        if (start.Type is not { } type || start.Saving || start.MissingReason is not null)
        {
            return null;
        }

        Update(s => s with { Saving = true, Error = null });
        try
        {
            string? filePath = type switch
            {
                ObsNewSourceType.Picture when start.PictureMediaId is { } mediaId => await ObsPictureFiles.CopyFromMediaAsync(_media, _paths, mediaId, BuiltIn),
                ObsNewSourceType.Picture or ObsNewSourceType.Video => start.FilePath,
                _ => null,
            };
            var name = type == ObsNewSourceType.Overlay ? start.Studio.OverlaySourceName : start.Name.Trim();
            var source = new ObsNewSource(
                type,
                name,
                DeviceValue: ObsSources.NeedsDevicePicker(type) ? start.Device : null,
                FilePath: filePath,
                Url: type == ObsNewSourceType.WebPage ? ObsSources.WebAddress(start.Url) : null,
                Width: type == ObsNewSourceType.WebPage ? start.Width : 0,
                Height: type == ObsNewSourceType.WebPage ? start.Height : 0,
                Text: type == ObsNewSourceType.Text ? start.Text : null,
                Loop: start.Loop,
                Placement: start.PlacementFor(type),
                AddToAllScenes: start.EveryScene && type != ObsNewSourceType.Overlay && start.Studio.Scenes.Count > 1,
                CameraResolution: type == ObsNewSourceType.Camera ? start.Camera.Resolution : null,
                DShow: CameraDShowForAdd(start, type));

            var itemId = await _changes.AddSourceAsync(start.SceneName, source, start.Draft);
            Update(s => s with { Draft = null, LoadVersion = s.LoadVersion + 1, Saving = false });
            return itemId;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A source could not be added.");
            Update(s => s with { Error = AddSourceWords.CouldntAdd + Describe(ex) });
            return null;
        }
        finally
        {
            Update(s => s with { Saving = false });
        }
    }

    /// <summary>Adds an existing source to the scene instead; returns the new item's id, or null when it can't.</summary>
    public async Task<int?> UseExistingAsync(string sourceName)
    {
        if (State.Saving)
        {
            return null;
        }

        ObsSourceDraft? draft = null;
        var sceneName = Update(s =>
        {
            draft = s.Draft;
            return s with { Saving = true, Error = null, Draft = null, LoadVersion = s.LoadVersion + 1 };
        }).SceneName;
        try
        {
            if (draft is not null)
            {
                await CancelQuietlyAsync(draft);
            }

            var itemId = await _changes.AddExistingSourceAsync(sceneName, sourceName);
            Update(s => s with { Saving = false });
            return itemId;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "An existing source could not be added to the scene.");
            Update(s => s with { Error = AddSourceWords.CouldntAdd + Describe(ex) });
            return null;
        }
        finally
        {
            Update(s => s with { Saving = false });
        }
    }

    /// <summary>"Fix this camera instead": drops the hidden helper so the window can close or hand over to the camera fix.</summary>
    public async Task<bool> LeaveAsync()
    {
        if (State.Saving)
        {
            return false;
        }

        await ClearStepAsync();
        return true;
    }

    // ---------- Game capture's last download ----------

    /// <summary>Downloads game capture's files. False when they couldn't be got (the reason is in the state).</summary>
    public async Task<bool> GetGameCaptureFilesAsync()
    {
        var start = State;
        if (start.GettingGameFiles || start.Saving || StreamIsLive)
        {
            return false;
        }

        Update(s => s with { GettingGameFiles = true, GameFilesProblem = null });
        bool ready;
        try
        {
            ready = await _tools.EnsureGameCaptureFilesAsync(allowFullDownload: true);
        }
        catch (OperationCanceledException)
        {
            ready = false;
        }
        finally
        {
            Update(s => s with { GettingGameFiles = false });
        }

        if (!ready)
        {
            Update(s => s with { GameFilesProblem = AddSourceWords.CouldntDownloadGameCapture });
        }

        return ready;
    }

    /// <summary>The engine only picks the new files up when it starts; throws when it doesn't come back.</summary>
    public async Task RestartEngineForGameCaptureAsync()
    {
        await using (await _supervisor.PauseAsync("Turning on game capture…"))
        {
        }
    }

    // ---------- Helpers ----------

    private string Describe(Exception ex) => ObsErrors.Describe(ex, BuiltIn);

    private void SetFocusRequest()
    {
        lock (_lock) _focusStep = true;
    }

    private void OnStudioChanged(object? sender, EventArgs e) => Update(s => s with { Studio = _obs.State });

    private void Unsubscribe()
    {
        if (_subscribed)
        {
            _obs.StateChanged -= OnStudioChanged;
            _subscribed = false;
        }
    }

    private async Task CancelQuietlyAsync(ObsSourceDraft draft)
    {
        try
        {
            await _obs.CancelDraftAsync(draft);
        }
        catch (Exception ex)
        {
            // OBS closed meanwhile; the hidden helper goes with the next "Look again" or stays hidden.
            _logger.LogInformation(ex, "The hidden helper source could not be removed.");
        }
    }

    private ObsDShowSettings? CameraDShowForAdd(AddSourceState s, ObsNewSourceType type)
    {
        if (type != ObsNewSourceType.Camera || !BuiltIn)
        {
            return null;
        }

        var c = s.Camera;
        return c.SettingsTouched || CaptureDevices.LooksLikeCaptureCard(CaptureDevices.NameFromDeviceId(s.Device))
            ? new ObsDShowSettings(c.UseCustomAudio, c.AudioDevice, c.FrameInterval, c.VideoFormat, c.Buffering, c.KeepRunning, c.Flip, c.ColorSpace, c.ColorRange)
            : null;
    }

    private static AddSourceState WithDefaultDevice(AddSourceState s, ObsNewSourceType type)
    {
        var stillThere = s.Devices.Any(d => d.Enabled && string.Equals(d.Value, s.Device, StringComparison.Ordinal));
        if (s.DeviceTouched && stillThere)
        {
            return s;
        }

        var device = type switch
        {
            ObsNewSourceType.Microphone or ObsNewSourceType.DesktopAudio =>
                s.Devices.FirstOrDefault(d => d.Enabled && string.Equals(d.Value, "default", StringComparison.OrdinalIgnoreCase))?.Value
                ?? s.Devices.FirstOrDefault(d => d.Enabled)?.Value
                ?? "default",
            ObsNewSourceType.Window or ObsNewSourceType.AppAudio or ObsNewSourceType.Game => stillThere ? s.Device : "",
            ObsNewSourceType.Camera =>
                s.Devices.FirstOrDefault(d => d.Enabled && !s.Camera.Users.ContainsKey(d.Value))?.Value
                ?? s.Devices.FirstOrDefault(d => d.Enabled)?.Value
                ?? "",
            _ => s.Devices.FirstOrDefault(d => d.Enabled)?.Value ?? "",
        };
        return s with { Device = device };
    }

    private static AddSourceState WithCameraDefaults(AddSourceState s)
    {
        if (s.Type != ObsNewSourceType.Camera) return s;
        var isCaptureCard = CaptureDevices.LooksLikeCaptureCard(CaptureDevices.NameFromDeviceId(s.Device));
        var defaults = ObsDShowSettings.Defaults(isCaptureCard);
        return s with
        {
            Camera = s.Camera with
            {
                UseCustomAudio = defaults.UseCustomAudioDevice,
                AudioDevice = defaults.AudioDeviceId,
                FrameInterval = defaults.FrameInterval,
                VideoFormat = defaults.VideoFormat,
                Buffering = defaults.Buffering,
                KeepRunning = isCaptureCard,
                Flip = defaults.FlipVertically,
                ColorSpace = defaults.ColorSpace,
                ColorRange = defaults.ColorRange,
                SettingsTouched = false,
            },
        };
    }

    private AddSourceState Update(Func<AddSourceState, AddSourceState> change)
    {
        AddSourceState next;
        bool changed;
        lock (_lock)
        {
            next = change(_state);
            changed = !ReferenceEquals(next, _state);
            _state = next;
        }

        if (changed && !_disposed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return next;
    }
}
