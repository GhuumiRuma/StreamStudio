using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Camera;

/// <summary>
/// The camera window: her camera, or everything viewers see, in a window of its own that another app (TikTok
/// LIVE Studio) can capture. Only one app can use a camera at a time, so Stream Studio keeps the camera and the other
/// app shows the window instead.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when it opens or closes, what it shows changes, her
/// cameras change, or its picture starts or stops.
/// </summary>
public interface ICameraWindow : INotifyChanged
{
    /// <summary>The window is showing.</summary>
    bool IsOpen { get; }

    /// <summary>Her cameras and capture cards, by name, in the engine's order.</summary>
    IReadOnlyList<string> Cameras { get; }

    /// <summary>What the window shows, or will show when it opens.</summary>
    FrameFeedChoice Showing { get; }

    /// <summary>Whether the window's picture is coming from the built-in engine.</summary>
    FrameFeedStatus Status { get; }

    /// <summary>Pops it out. Nothing happens if it's already open.</summary>
    void Open();

    /// <summary>Closes it. It stays closed the next time Stream Studio starts.</summary>
    void Close();

    /// <summary>Opens it when it's closed, and closes it when it's open.</summary>
    void Toggle();

    /// <summary>Shows this camera from now on, and next time too.</summary>
    void ShowCamera(string name);

    /// <summary>Shows everything viewers see from now on, and next time too. Her camera stays picked for when she goes back.</summary>
    void ShowWholePicture();

    /// <summary>
    /// Makes the window's picture <paramref name="width"/> screen pixels wide (its height follows the picture's shape,
    /// and it stays on its screen) and brings it to the front. Nothing happens while it's closed.
    /// </summary>
    void ResizePicture(int width);

    /// <summary>Brings the window in front of the others. Nothing happens while it's closed.</summary>
    void BringToFront();
}

/// <summary>The window itself, drawn by the app. It takes its picture straight from <see cref="IEngineFrameFeed"/>.</summary>
public interface ICameraWindowHost
{
    /// <summary>
    /// Shows or hides the window. It can be called on any thread and returns straight away; the window catches up on
    /// its own thread, always to the latest call.
    /// </summary>
    void Apply(bool open);

    /// <summary>Resizes the open window (see <see cref="ICameraWindow.ResizePicture"/>). Returns straight away.</summary>
    void ResizePicture(int width);

    /// <summary>Brings the open window to the front. Returns straight away.</summary>
    void BringToFront();

    /// <summary>She closed it with its own close button.</summary>
    event EventHandler? CloseRequested;

    /// <summary>
    /// The window went away without being asked to (Windows closed it, say). It isn't remembered as closed, so it comes
    /// back next time, the same as after Stream Studio quits.
    /// </summary>
    event EventHandler? ClosedUnexpectedly;
}

/// <summary>Which of her sources the camera window can show, and which one it shows.</summary>
public static class CameraWindowChoice
{
    /// <summary>Her cameras and capture cards, in the engine's order, without the "Add a source" wizard's hidden helpers.</summary>
    public static IReadOnlyList<string> Cameras(ObsStudioState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Inputs
            .Where(i => i.SourceKind == ObsSourceKind.Camera && !state.IsDraft(i.Name))
            .Select(i => i.Name)
            .ToArray();
    }

    /// <summary>
    /// What the window shows: everything viewers see when she picked that, otherwise the camera she picked, or her first
    /// camera when she hasn't picked one. When the one she picked is gone and she has exactly one camera, that one (she
    /// swapped cameras). With none or more than one, it stays on the one that's gone: the engine says it's missing, so
    /// the page asks her to pick, and it comes back by itself if that camera does.
    /// </summary>
    /// <param name="camera">The camera she picked, or null.</param>
    public static FrameFeedChoice Pick(string? camera, bool wholePicture, IReadOnlyList<string> cameras)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        if (wholePicture)
        {
            return FrameFeedChoice.Picture;
        }

        if (string.IsNullOrEmpty(camera))
        {
            return cameras.Count > 0 ? FrameFeedChoice.Source(cameras[0]) : FrameFeedChoice.Nothing;
        }

        return cameras.Count == 1 && !cameras.Contains(camera, StringComparer.Ordinal)
            ? FrameFeedChoice.Source(cameras[0])
            : FrameFeedChoice.Source(camera);
    }
}

/// <summary>
/// What the camera window does, apart from drawing it: it opens and closes, remembers whether it was open and what it
/// shows for next time, and tells the engine what to draw into it. Where it is and how big are remembered by the window.
/// </summary>
public sealed class CameraWindowController : ICameraWindow, IDisposable
{
    private const string InputNameChanged = "InputNameChanged";

    private readonly ISettingsService _settings;
    private readonly IObsStudio _studio;
    private readonly IObsConnection _obs;
    private readonly IEngineFrameFeed _feed;
    private readonly ICameraWindowHost _host;
    private readonly ILogger<CameraWindowController> _logger;

    // Taken in this order when nested: remember, then choice, then the window.
    private readonly object _rememberGate = new();
    private readonly object _choiceGate = new();
    private readonly object _gate = new();
    private bool _open;
    private bool _stopped;
    private bool _disposed;
    private IReadOnlyList<string> _cameras = [];
    private FrameFeedChoice _showing = FrameFeedChoice.Nothing;

    public CameraWindowController(
        ISettingsService settings,
        IObsStudio studio,
        IObsConnection obs,
        IEngineFrameFeed feed,
        ICameraWindowHost host,
        ILogger<CameraWindowController> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(logger);
        _settings = settings;
        _studio = studio;
        _obs = obs;
        _feed = feed;
        _host = host;
        _logger = logger;
        host.CloseRequested += OnCloseRequested;
        host.ClosedUnexpectedly += OnClosedUnexpectedly;
        studio.StateChanged += OnChoiceMayHaveChanged;
        settings.Changed += OnChoiceMayHaveChanged;
        obs.EventReceived += OnObsEvent;
        feed.Changed += OnFeedChanged;
        UpdateChoice();
    }

    public bool IsOpen { get { lock (_gate) return _open; } }

    public IReadOnlyList<string> Cameras { get { lock (_gate) return _cameras; } }

    public FrameFeedChoice Showing { get { lock (_gate) return _showing; } }

    public FrameFeedStatus Status => _feed.Status;

    public event EventHandler? Changed;

    public void Open() => Change(open => open ? null : true);

    public void Close() => Change(open => open ? false : null);

    public void Toggle() => Change(open => !open);

    public void ShowCamera(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (RememberChoice(
                w => !w.WholePicture && string.Equals(w.Camera, name, StringComparison.Ordinal),
                w =>
                {
                    w.Camera = name;
                    w.WholePicture = false;
                }))
        {
            _logger.LogInformation("The camera window shows one camera now.");
        }

        UpdateChoice();
    }

    public void ShowWholePicture()
    {
        if (RememberChoice(w => w.WholePicture, w => w.WholePicture = true))
        {
            _logger.LogInformation("The camera window shows everything viewers see now.");
        }

        UpdateChoice();
    }

    public void ResizePicture(int width)
    {
        if (width < 2)
        {
            return;
        }

        lock (_gate)
        {
            if (!_stopped && _open)
            {
                _host.ResizePicture(width);
            }
        }
    }

    public void BringToFront()
    {
        lock (_gate)
        {
            if (!_stopped && _open)
            {
                _host.BringToFront();
            }
        }
    }

    /// <summary>
    /// At start: when the window was open as Stream Studio last closed, it opens again where she left it. Not when she
    /// has since switched to OBS, which can't draw it.
    /// </summary>
    public void RestoreAtStart()
    {
        var settings = _settings.Current;
        if (settings.CameraWindow.Open && settings.UsesBuiltInEngine())
        {
            Change(open => open ? null : true, remember: false);
        }
    }

    /// <summary>
    /// Stream Studio is quitting: the window goes with it straight away. It's still remembered as open, so it comes back
    /// next time.
    /// </summary>
    public void CloseForQuit()
    {
        bool wasOpen;
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            wasOpen = _open;
            _open = false;
            if (wasOpen)
            {
                _host.Apply(false);
            }
        }

        if (wasOpen)
        {
            _logger.LogInformation("Camera window closed because Stream Studio is quitting. It opens again next time.");
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Moves to the state <paramref name="next"/> picks, or stays put when it returns null. The window is told inside
    /// the lock, so it always ends up in the last state; it only queues the work when called off its thread.
    /// </summary>
    private void Change(Func<bool, bool?> next, bool remember = true)
    {
        bool open;
        lock (_gate)
        {
            if (_stopped || next(_open) is not { } target || target == _open)
            {
                return;
            }

            _open = target;
            open = target;
            _host.Apply(open);
        }

        if (remember)
        {
            RememberOpen();
        }

        _logger.LogInformation("Camera window {Change}.", open ? "opened" : "closed");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Works out what the window shows from her pick and her cameras right now, and tells the engine when either
    /// changed. Her cameras changing is passed on too, so a camera the engine said was missing is looked for again.
    /// </summary>
    private void UpdateChoice()
    {
        bool changed;
        lock (_choiceGate)
        {
            if (_disposed)
            {
                return;
            }

            var saved = _settings.Current.CameraWindow;
            var cameras = CameraWindowChoice.Cameras(_studio.State);
            var showing = CameraWindowChoice.Pick(saved.Camera, saved.WholePicture, cameras);
            lock (_gate)
            {
                changed = showing != _showing || !cameras.SequenceEqual(_cameras, StringComparer.Ordinal);
                if (changed)
                {
                    _cameras = cameras;
                    _showing = showing;
                }
            }

            if (changed)
            {
                _feed.SetChoice(showing);
            }
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Saves whether it's open. One save at a time, each with the latest state, so an older one never wins.</summary>
    private void RememberOpen()
    {
        try
        {
            lock (_rememberGate)
            {
                bool open;
                lock (_gate)
                {
                    if (_stopped)
                    {
                        return;
                    }

                    open = _open;
                }

                if (_settings.Current.CameraWindow.Open == open)
                {
                    return;
                }

                _settings.Update(s => s.CameraWindow.Open = open);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't remember whether the camera window is open");
        }
    }

    /// <summary>
    /// Saves a change to what it shows, unless <paramref name="nothingToDo"/> says it's already saved. True when it saved.
    /// The settings change brings the window along, even when the file couldn't be written.
    /// </summary>
    private bool RememberChoice(Func<CameraWindowSettings, bool> nothingToDo, Action<CameraWindowSettings> change)
    {
        try
        {
            lock (_rememberGate)
            {
                if (nothingToDo(_settings.Current.CameraWindow))
                {
                    return false;
                }

                _settings.Update(s =>
                {
                    if (!nothingToDo(s.CameraWindow))
                    {
                        change(s.CameraWindow);
                    }
                });
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't remember what the camera window shows");
            return false;
        }
    }

    private void OnChoiceMayHaveChanged(object? sender, EventArgs e) => UpdateChoice();

    private void OnFeedChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>A camera she picked that's renamed (on the Studio page, say) is still the one it shows.</summary>
    private void OnObsEvent(object? sender, ObsEvent e)
    {
        if (!string.Equals(e.EventType, InputNameChanged, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            if (ObsSources.ReadString(e.EventData, "oldInputName") is not { Length: > 0 } oldName
                || ObsSources.ReadString(e.EventData, "inputName") is not { Length: > 0 } newName
                || string.Equals(oldName, newName, StringComparison.Ordinal))
            {
                return;
            }

            if (RememberChoice(w => !string.Equals(w.Camera, oldName, StringComparison.Ordinal), w => w.Camera = newName))
            {
                _logger.LogInformation("The camera window's camera was renamed. It keeps showing it.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Couldn't read a renamed source for the camera window.");
        }

        UpdateChoice();
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void OnClosedUnexpectedly(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_stopped || !_open)
            {
                return;
            }

            _open = false;
            _host.Apply(false);
        }

        _logger.LogInformation("Camera window was closed by Windows. It opens again next time Stream Studio starts.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _host.CloseRequested -= OnCloseRequested;
        _host.ClosedUnexpectedly -= OnClosedUnexpectedly;
        _studio.StateChanged -= OnChoiceMayHaveChanged;
        _settings.Changed -= OnChoiceMayHaveChanged;
        _obs.EventReceived -= OnObsEvent;
        _feed.Changed -= OnFeedChanged;
        lock (_choiceGate) _disposed = true;
        lock (_gate) _stopped = true;
    }
}
