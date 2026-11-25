using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Engine;
using StreamStudio.Core.History;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Presentation.Studio;

/// <summary>Everything a source's settings window shows: the form as loaded, as edited, the device lists and what is going on.</summary>
public sealed record SourceSettingsState(
    ObsStudioState Studio,
    bool IsOpen,
    string? InputName,
    ObsSourceKind Kind,
    string? SceneName,
    bool Loading,
    string? LoadError,
    JsonElement Current,
    ObsSourceForm? Before,
    ObsSourceForm? Form,
    string Url,
    string? PrivateUrlLabel,
    string? PrivateUrlError,
    bool ChangingPrivateLink,
    string? PictureMediaId,
    IReadOnlyList<ObsListItem> RawDevices,
    IReadOnlyList<ObsListItem> Devices,
    IReadOnlyList<ObsListItem> Sizes,
    IReadOnlyDictionary<string, string> CameraUsers,
    IReadOnlyList<ObsListItem> AudioDevices,
    IReadOnlyList<ObsListItem> FrameRates,
    IReadOnlyList<ObsListItem> VideoFormats,
    bool DShowListsLoading,
    bool DevicesLoading,
    bool DevicesLoaded,
    string? DeviceError,
    string? AutoPicked,
    bool Saving,
    bool Opening,
    string? Error,
    string? SavedNote,
    string? ObsMessage,
    int LoadVersion)
{
    public static SourceSettingsState Initial { get; } = new(
        ObsStudioState.Disconnected(""), false, null, ObsSourceKind.Other, null, false, null, default, null, null, "", null, null, false,
        null, [], [], [], new Dictionary<string, string>(), [], [], [], false, false, false, null, null, false, false, null, null, null, 0);

    public string DialogTitle => SourceSettingsWords.Title(InputName);

    public ObsInputInfo? Input => Studio.FindInput(InputName);

    public int Uses => InputName is null ? 0 : Studio.UsageCount(InputName);

    /// <summary>Whether Stream Studio has a form for this source (else: Open in OBS).</summary>
    public bool HasForm => ObsSources.HasFriendlySettings(Kind) && ObsSources.HasFriendlyForm(Input?.Kind);

    public ObsNewSourceType? DeviceType => ObsSources.DevicePropertyNames(Kind).Count > 0 ? ObsSources.TypeFor(Kind) : null;

    public bool DeviceChanged => Form is { } form && Before is { } before && !string.Equals(form.Device, before.Device, StringComparison.Ordinal);

    public bool ReadsFromFile => ObsSources.ReadBool(Current, "read_from_file") == true;

    public string FileTextNote => SourceSettingsWords.FileTextNote(ObsSources.ReadString(Current, "file"));

    public bool PrivateLinkHidden => !string.IsNullOrWhiteSpace(PrivateUrlLabel) || !string.IsNullOrWhiteSpace(PrivateUrlError);

    public string PrivateLinkText => !string.IsNullOrWhiteSpace(PrivateUrlError) ? PrivateUrlError! : SourceSettingsWords.PrivateLink(PrivateUrlLabel);

    /// <summary>How the saved choice is listed when OBS can't see it now (an unplugged camera, a closed window).</summary>
    public string MissingDeviceText
    {
        get
        {
            var device = Form?.Device ?? "";
            var saved = RawDevices.FirstOrDefault(d => string.Equals(d.Value, device, StringComparison.Ordinal));
            var known = saved is not null && saved.Name.Length > 0 && !string.Equals(saved.Name, saved.Value, StringComparison.Ordinal) ? saved.Name : null;
            return SourceSettingsWords.MissingDevice(Kind, device, known);
        }
    }

    /// <summary>"Already uses this camera": another source shows the camera picked here.</summary>
    public string? CameraUser =>
        Kind == ObsSourceKind.Camera && Form is { Device.Length: > 0 } form && CameraUsers.TryGetValue(form.Device, out var user)
        && !string.Equals(user, InputName, StringComparison.Ordinal) && Studio.FindInput(user) is not null
            ? user
            : null;

    public bool UrlEdited => Before is { } before
        && (!PrivateLinkHidden || ChangingPrivateLink)
        && !string.Equals(Url.Trim(), before.Url, StringComparison.Ordinal);

    /// <summary>The form as it would be saved (a typed web address made ready for OBS).</summary>
    public ObsSourceForm? Pending =>
        Form is not { } form ? null
        : Kind == ObsSourceKind.WebPage && UrlEdited ? form with { Url = ObsSources.WebAddress(Url) ?? Url.Trim() }
        : Kind == ObsSourceKind.WebPage && Before is { } before ? form with { Url = before.Url }
        : form;

    public bool HasChanges =>
        Before is { } before && Pending is { } pending && (PictureMediaId is not null || ObsSources.FormChanges(before, pending, Current).Count > 0);

    /// <summary>Why it can't be saved yet, in plain words, or null when it can.</summary>
    public string? BlockedReason
    {
        get
        {
            if (!Studio.Connected)
            {
                return SourceSettingsWords.ConnectFirst;
            }

            if (Input is null)
            {
                return SourceSettingsWords.GoneFromObs;
            }

            if (Form is not { } form)
            {
                return null;
            }

            if (DeviceType is { } type && form.Device.Length == 0)
            {
                switch (type)
                {
                    case ObsNewSourceType.Camera: return SourceSettingsWords.PickCamera;
                    case ObsNewSourceType.Screen: return SourceSettingsWords.PickScreen;
                    case ObsNewSourceType.Window: return SourceSettingsWords.PickWindow;
                    case ObsNewSourceType.AppAudio: return SourceSettingsWords.PickApp;
                }
            }

            return Kind switch
            {
                ObsSourceKind.Picture when PictureMediaId is null && form.FilePath.Length == 0 => SourceSettingsWords.PickPicture,
                ObsSourceKind.Text when !ReadsFromFile && string.IsNullOrWhiteSpace(form.Text?.Text) => SourceSettingsWords.TypeText,
                ObsSourceKind.WebPage when UrlEdited && Url.Trim().Length == 0 => SourceSettingsWords.TypeAddress,
                ObsSourceKind.WebPage when UrlEdited && ObsSources.WebAddress(Url) is null => SourceSettingsWords.NotAnAddress,
                _ => null,
            };
        }
    }

    public bool CanSave => HasForm && !Saving && !Loading && Form is not null && BlockedReason is null && HasChanges;

    public string? StatusText =>
        Saving ? SourceSettingsWords.Saving
        : SavedNote is not null ? SavedNote
        : Form is not null && !Loading ? BlockedReason
        : null;
}

/// <summary>
/// A source's settings window's logic: loading the form from the engine, the device lists, the edits and saving them as
/// one undoable change. The window only draws it. <see cref="Changed"/> can arrive on any thread.
/// </summary>
public sealed class SourceSettingsModel : IDisposable
{
    private readonly IObsStudio _obs;
    private readonly IObsProcess _process;
    private readonly IMediaLibrary _media;
    private readonly AppPaths _paths;
    private readonly EngineChanges _changes;
    private readonly ISettingsService _settings;
    private readonly ILogger<SourceSettingsModel> _logger;
    private readonly object _lock = new();
    private SourceSettingsState _state = SourceSettingsState.Initial;
    private bool _subscribed;
    private bool _disposed;

    public SourceSettingsModel(
        IObsStudio obs,
        IObsProcess process,
        IMediaLibrary media,
        AppPaths paths,
        EngineChanges changes,
        ISettingsService settings,
        ILogger<SourceSettingsModel> logger)
    {
        _obs = obs;
        _process = process;
        _media = media;
        _paths = paths;
        _changes = changes;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>Raised after the state changed, on any thread.</summary>
    public event EventHandler? Changed;

    public SourceSettingsState State
    {
        get
        {
            lock (_lock) return _state;
        }
    }

    private bool BuiltIn => _settings.Current.UsesBuiltInEngine();

    // ---------- Opening and leaving ----------

    /// <summary>The source, its kind and the scene it was opened from; may change while the window is open.</summary>
    public void SetContext(string? inputName, ObsSourceKind kind, string? sceneName) =>
        Update(s => s.InputName == inputName && s.Kind == kind && s.SceneName == sceneName ? s : s with { InputName = inputName, Kind = kind, SceneName = sceneName });

    public async Task OpenedAsync()
    {
        Subscribe();
        Update(s => Reset(s) with { IsOpen = true, Studio = _obs.State });
        await LoadAsync();
    }

    public void Closed()
    {
        Unsubscribe();
        Update(s => Reset(s) with { IsOpen = false });
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _state = _state with { LoadVersion = _state.LoadVersion + 1 };
        }

        Unsubscribe();
    }

    private static SourceSettingsState Reset(SourceSettingsState s) => SourceSettingsState.Initial with
    {
        InputName = s.InputName,
        Kind = s.Kind,
        SceneName = s.SceneName,
        Studio = s.Studio,
        IsOpen = s.IsOpen,
        LoadVersion = s.LoadVersion + 1,
    };

    private void Subscribe()
    {
        lock (_lock)
        {
            if (_subscribed || _disposed)
            {
                return;
            }

            _subscribed = true;
        }

        _obs.StateChanged += OnStudioChanged;
    }

    private void Unsubscribe()
    {
        lock (_lock)
        {
            if (!_subscribed)
            {
                return;
            }

            _subscribed = false;
        }

        _obs.StateChanged -= OnStudioChanged;
    }

    private void OnStudioChanged(object? sender, EventArgs e) => _ = OnStudioChangedAsync();

    private async Task OnStudioChangedAsync()
    {
        var load = false;
        Update(s =>
        {
            if (!s.IsOpen)
            {
                return s;
            }

            var now = _obs.State;
            var reconnected = !s.Studio.Connected && now.Connected;
            var next = s with { Studio = now };

            // Opened before OBS was connected, or OBS dropped while loading: load now.
            load = now.Connected && next.Form is null && !next.Loading && !next.Saving && (next.LoadError is null || reconnected);
            return next;
        });

        if (load && !_disposed)
        {
            await LoadAsync();
        }
    }

    // ---------- Loading ----------

    public async Task LoadAsync()
    {
        string? name = null;
        var version = 0;
        Update(s =>
        {
            if (!s.IsOpen || _disposed || s.InputName is not { } inputName || !s.HasForm || !s.Studio.Connected)
            {
                return s;
            }

            name = inputName;
            version = s.LoadVersion + 1;
            return s with { LoadVersion = version, Loading = true, LoadError = null };
        });

        if (name is null)
        {
            return;
        }

        JsonElement current;
        try
        {
            current = await _obs.GetInputSettingsAsync(name);
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "A source's settings could not be read.");
            var message = SourceSettingsWords.CouldntGetSettings + Describe(ex);
            Update(s => s.LoadVersion == version && !_disposed ? s with { Loading = false, LoadError = message } : s);
            return;
        }

        var hasDevices = false;
        Update(s =>
        {
            if (s.LoadVersion != version || _disposed)
            {
                return s;
            }

            var before = ObsSources.ReadForm(s.Kind, current);
            var next = s with
            {
                Current = current,
                Before = before,
                Form = before,
                PrivateUrlLabel = ObsSources.ReadString(current, "ss_url_label"),
                PrivateUrlError = ObsSources.ReadString(current, "ss_url_error"),
                ChangingPrivateLink = false,
                PictureMediaId = null,
                AutoPicked = null,
                Loading = false,
            };
            hasDevices = next.DeviceType is not null;
            return next with { Url = next.PrivateLinkHidden ? string.Empty : before.Url };
        });

        if (hasDevices)
        {
            await LoadDevicesAsync(version);
        }
    }

    /// <summary>Looks the lists up again (the "Look again" button).</summary>
    public Task RefreshDevicesAsync()
    {
        var version = 0;
        Update(s =>
        {
            if (s.Form is null || s.Saving)
            {
                return s;
            }

            version = s.LoadVersion + 1;
            return s with { LoadVersion = version };
        });

        return version == 0 ? Task.CompletedTask : LoadDevicesAsync(version);
    }

    private async Task LoadDevicesAsync(int version)
    {
        string? name = null;
        ObsNewSourceType type = default;
        var kind = ObsSourceKind.Other;
        Update(s =>
        {
            if (s.InputName is not { } inputName || s.DeviceType is not { } deviceType)
            {
                return s;
            }

            name = inputName;
            type = deviceType;
            kind = s.Kind;
            return s with { DevicesLoading = true, DeviceError = null };
        });

        if (name is null)
        {
            return;
        }

        IReadOnlyList<ObsListItem> raw = [];
        IReadOnlyList<ObsListItem> sizes = [];
        IReadOnlyList<ObsListItem> audio = [];
        IReadOnlyList<ObsListItem> frameRates = [];
        IReadOnlyList<ObsListItem> videoFormats = [];
        IReadOnlyDictionary<string, string> users = new Dictionary<string, string>();
        string? error = null;
        try
        {
            raw = await _obs.ListDeviceChoicesAsync(type, name);
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "A device list could not be read.");
            error = SourceSettingsWords.CouldntGetList + Describe(ex);
        }

        if (kind == ObsSourceKind.Camera && error is null)
        {
            try
            {
                sizes = ObsSources.CameraSizes(await _obs.GetListItemsAsync(name, "resolution"));
            }
            catch (Exception)
            {
                // No sizes: the camera keeps picking its own.
            }

            Update(s => s with { DShowListsLoading = true });
            try { audio = ObsSources.PickableChoices(await _obs.GetListItemsAsync(name, "audio_device_id")); }
            catch (Exception) { audio = []; }
            try { frameRates = FriendlyList(await _obs.GetListItemsAsync(name, "frame_interval"), v => v == "-1" ? SourceSettingsWords.MatchTheStream : v == "0" ? SourceSettingsWords.Highest : null); }
            catch (Exception) { frameRates = []; }
            try { videoFormats = FriendlyList(await _obs.GetListItemsAsync(name, "video_format"), v => v == "0" ? SourceSettingsWords.Any : null); }
            catch (Exception) { videoFormats = []; }

            try
            {
                users = await _obs.GetCameraUsersAsync();
            }
            catch (Exception)
            {
                // Not knowing only means no "already used" warning.
            }
        }

        Update(s =>
        {
            if (s.LoadVersion != version || _disposed || !s.IsOpen)
            {
                return s;
            }

            var next = s with
            {
                RawDevices = raw,
                Devices = ObsSources.PickableChoices(raw),
                Sizes = sizes,
                CameraUsers = users,
                AudioDevices = audio,
                FrameRates = frameRates,
                VideoFormats = videoFormats,
                DShowListsLoading = false,
                DevicesLoading = false,
                DevicesLoaded = error is null,
                DeviceError = error,
            };
            return SuggestCameraIfLost(next, name);
        });
    }

    private static IReadOnlyList<ObsListItem> FriendlyList(IReadOnlyList<ObsListItem> items, Func<string, string?> rename) =>
        ObsSources.PickableChoices(items).Select(i => i with { Name = rename(i.Value) ?? i.Name }).ToArray();

    /// <summary>A camera source that lost its camera gets the only free camera picked for it (saved only when she presses Save).</summary>
    private static SourceSettingsState SuggestCameraIfLost(SourceSettingsState s, string inputName)
    {
        if (s.Kind != ObsSourceKind.Camera || s.Form is not { } form || s.Before is not { } before || s.DeviceChanged
            || !s.DevicesLoaded || before.Device.Length == 0 || !ObsSources.IsCameraMissing(before.Device, s.RawDevices))
        {
            return s;
        }

        if (ObsSources.SuggestCamera(s.RawDevices, s.CameraUsers, inputName) is not { } suggested)
        {
            return s;
        }

        return s with
        {
            Form = form with { Device = suggested },
            AutoPicked = s.Devices.FirstOrDefault(d => string.Equals(d.Value, suggested, StringComparison.Ordinal))?.Name
                ?? ObsStudioExtensions.CameraName(suggested)
                ?? SourceSettingsWords.YourCamera,
        };
    }

    // ---------- The form ----------

    private static SourceSettingsState Edit(SourceSettingsState s, ObsSourceForm form) => s with { Form = form, Error = null, SavedNote = null };

    private void EditForm(Func<ObsSourceForm, ObsSourceForm> change) =>
        Update(s => s.Form is { } form ? Edit(s, change(form)) : s);

    private void EditDShow(Func<ObsDShowSettings, ObsDShowSettings> change) =>
        Update(s => s.Form is { DShow: { } dshow } form ? Edit(s, form with { DShow = change(dshow) }) : s);

    public void SetDevice(string value) =>
        Update(s => s.Form is { } form ? Edit(s, form with { Device = value }) with { AutoPicked = null } : s);

    public void SetSize(string value) => EditForm(f => f with { Resolution = value });

    public void SetDShowAudioMode(bool custom) => EditDShow(d => d with { UseCustomAudioDevice = custom });

    public void SetDShowAudioDevice(string value) => EditDShow(d => d with { AudioDeviceId = value });

    public void SetDShowFrameRate(string value)
    {
        if (long.TryParse(value, out var parsed)) EditDShow(d => d with { FrameInterval = parsed });
    }

    public void SetDShowVideoFormat(string value)
    {
        if (int.TryParse(value, out var parsed)) EditDShow(d => d with { VideoFormat = parsed });
    }

    public void SetDShowBuffering(string? value)
    {
        if (int.TryParse(value, out var parsed)) EditDShow(d => d with { Buffering = parsed });
    }

    public void SetDShowKeepRunning(bool on) => EditDShow(d => d with { KeepRunningWhenHidden = on });

    public void SetDShowFlip(bool on) => EditDShow(d => d with { FlipVertically = on });

    public void SetDShowColorSpace(string? value) => EditDShow(d => d with { ColorSpace = value ?? "default" });

    public void SetDShowColorRange(string? value) => EditDShow(d => d with { ColorRange = value ?? "default" });

    public void PicturePicked(string? mediaId, string? filePath) =>
        Update(s => s.Form is { } form
            ? Edit(s with { PictureMediaId = mediaId }, mediaId is null && filePath is { Length: > 0 } file ? form with { FilePath = file } : form)
            : s);

    public void VideoFilePicked(string path) => EditForm(f => f with { FilePath = path });

    public void ClearError() => Update(s => s with { Error = null });

    public void FilePickerFailed() => Update(s => s with { Error = SourceSettingsWords.CouldntOpenPicker });

    public void SetLoop(bool on) => EditForm(f => f with { Loop = on });

    public void SetText(ObsTextStyle style) => EditForm(f => f with { Text = style });

    public void SetUrl(string? value) => Update(s => s with { Url = value ?? "", Error = null, SavedNote = null });

    public void ChangePrivateLink() => Update(s => s with { ChangingPrivateLink = true, Url = string.Empty, Error = null, SavedNote = null });

    public void SetWidth(string? value)
    {
        if (TryReadNumber(value, out var number)) EditForm(f => f with { Width = Math.Clamp(number, 16, 7680) });
    }

    public void SetHeight(string? value)
    {
        if (TryReadNumber(value, out var number)) EditForm(f => f with { Height = Math.Clamp(number, 16, 4320) });
    }

    private static bool TryReadNumber(string? text, out int value) =>
        int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value);

    // ---------- Saving ----------

    /// <summary>Saves what was changed as one undoable step. True when the window should close now.</summary>
    public async Task<bool> SaveAsync()
    {
        SourceSettingsState? start = null;
        Update(s =>
        {
            if (!s.CanSave || s.InputName is null || s.Before is null || s.Pending is null)
            {
                return s;
            }

            start = s;
            return s with { Saving = true, Error = null, SavedNote = null, ObsMessage = null };
        });

        if (start is not { InputName: { } name, Before: { } before, Pending: { } pending } begun)
        {
            return false;
        }

        var current = begun.Current;
        var cameraChanged = false;
        try
        {
            var after = pending;
            if (begun.Kind == ObsSourceKind.Picture && begun.PictureMediaId is { } mediaId)
            {
                after = after with { FilePath = await ObsPictureFiles.CopyFromMediaAsync(_media, _paths, mediaId, BuiltIn) };
            }

            var changes = ObsSources.FormChanges(before, after, current);
            cameraChanged = begun.Kind == ObsSourceKind.Camera && !string.Equals(before.Device, after.Device, StringComparison.Ordinal);
            if (changes.Count > 0)
            {
                var undo = ObsSources.UndoSettings(current, changes);
                await _changes.ChangeInputSettingsAsync(name, changes, undo, followUp: cameraChanged
                    ? _ => FallBackCameraSizeAsync(name, after.Resolution, current, undo)
                    : null);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "A source's settings could not be saved.");
            var message = SourceSettingsWords.CouldntSave + Describe(ex);
            Update(s => s with { Error = message, Saving = false });
            return false;
        }

        Update(s => s with { Saving = false });
        if (cameraChanged)
        {
            // Stay open: the new camera's sizes can only be listed once OBS uses it.
            await LoadAsync();
            Update(s => s with { SavedNote = s.Sizes.Count > 0 ? SourceSettingsWords.SavedPickSize : SourceSettingsWords.Saved });
            return false;
        }

        return true;
    }

    /// <summary>
    /// A custom size the new camera can't do makes OBS show nothing, so it goes back to the camera's own size.
    /// The undo puts the old size back too.
    /// </summary>
    private async Task<JsonObject?> FallBackCameraSizeAsync(string name, string resolution, JsonElement current, JsonObject undo)
    {
        IReadOnlyList<ObsListItem> sizes;
        try
        {
            sizes = await _obs.GetListItemsAsync(name, "resolution");
        }
        catch (Exception)
        {
            return null;
        }

        if (ObsSources.CameraSizeFallback(resolution, sizes) is not { } fallback)
        {
            return null;
        }

        foreach (var (key, value) in ObsSources.UndoSettings(current, fallback))
        {
            if (!undo.ContainsKey(key))
            {
                undo[key] = value?.DeepClone();
            }
        }

        await _obs.SetInputSettingsAsync(name, fallback);
        return fallback;
    }

    // ---------- OBS itself ----------

    /// <summary>Brings OBS forward and opens this source's settings there, or says where to find them if OBS can't.</summary>
    public async Task OpenInObsAsync()
    {
        string? name = null;
        Update(s =>
        {
            if (s.Opening || s.InputName is not { } inputName)
            {
                return s;
            }

            name = inputName;
            return s with { Opening = true, ObsMessage = null };
        });

        if (name is null)
        {
            return;
        }

        string message;
        try
        {
            var shown = await _process.ShowAsync();
            var opened = false;
            if (State.Studio.Connected)
            {
                try
                {
                    opened = await _obs.OpenSourcePropertiesAsync(name);
                }
                catch (Exception)
                {
                    // Say where to find it instead.
                }
            }

            message = opened
                ? SourceSettingsWords.OpenInObs
                : shown.Ok
                    ? SourceSettingsWords.ObsIsOpen + StudioPresenter.FindInObs(State.Studio, State.SceneName, name)
                    : shown.Message;
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "The program window could not be brought forward.");
            message = SourceSettingsWords.CouldntOpenObs + Describe(ex);
        }

        Update(s => s with { Opening = false, ObsMessage = message });
    }

    // ---------- Helpers ----------

    private string Describe(Exception ex) => ObsErrors.Describe(ex, BuiltIn);

    private SourceSettingsState Update(Func<SourceSettingsState, SourceSettingsState> change)
    {
        SourceSettingsState next;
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
