using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Engine;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Camera;

/// <summary>
/// The camera window: her camera, or everything viewers see, in a window of its own that another app (TikTok
/// LIVE Studio) can capture. Only one app can use a camera at a time, so Stream Studio keeps the camera and the other
/// app shows the window instead.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when it opens or closes, what it shows changes, her
/// cameras change, or its picture starts or stops.
/// </summary>
public interface ICameraWindow : IPopOutWindow
{
    /// <summary>Her cameras and capture cards, by name, in the engine's order.</summary>
    IReadOnlyList<string> Cameras { get; }

    /// <summary>What the window shows, or will show when it opens.</summary>
    FrameFeedChoice Showing { get; }

    /// <summary>Whether the window's picture is coming from the built-in engine.</summary>
    FrameFeedStatus Status { get; }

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
public interface ICameraWindowHost : IPopOutWindowHost<bool>
{
    /// <summary>Resizes the open window (see <see cref="ICameraWindow.ResizePicture"/>). Returns straight away.</summary>
    void ResizePicture(int width);

    /// <summary>Brings the open window to the front. Returns straight away.</summary>
    void BringToFront();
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
public sealed class CameraWindowController : PopOutWindowController<bool>, ICameraWindow
{
    private const string InputNameChanged = "InputNameChanged";

    private readonly IObsStudio _studio;
    private readonly IObsConnection _obs;
    private readonly IEngineFrameFeed _feed;
    private readonly ICameraWindowHost _host;

    // Taken in this order when nested: remember (RememberGate), then choice, then the window (Gate).
    private readonly object _choiceGate = new();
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
        : base(settings, host, logger, "camera window", closed: false)
    {
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(feed);
        _studio = studio;
        _obs = obs;
        _feed = feed;
        _host = host;
        studio.StateChanged += OnChoiceMayHaveChanged;
        settings.Changed += OnChoiceMayHaveChanged;
        obs.EventReceived += OnObsEvent;
        feed.Changed += OnFeedChanged;
        UpdateChoice();
    }

    public IReadOnlyList<string> Cameras { get { lock (Gate) return _cameras; } }

    public FrameFeedChoice Showing { get { lock (Gate) return _showing; } }

    public FrameFeedStatus Status => _feed.Status;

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
            Logger.LogInformation("The camera window shows one camera now.");
        }

        UpdateChoice();
    }

    public void ShowWholePicture()
    {
        if (RememberChoice(w => w.WholePicture, w => w.WholePicture = true))
        {
            Logger.LogInformation("The camera window shows everything viewers see now.");
        }

        UpdateChoice();
    }

    public void ResizePicture(int width)
    {
        if (width < 2)
        {
            return;
        }

        lock (Gate)
        {
            if (IsShowing)
            {
                _host.ResizePicture(width);
            }
        }
    }

    public void BringToFront()
    {
        lock (Gate)
        {
            if (IsShowing)
            {
                _host.BringToFront();
            }
        }
    }

    protected override bool IsOpenIn(bool state) => state;

    protected override bool Opened(bool state) => true;

    protected override bool Closed(bool state) => false;

    protected override bool Saved(AppSettings settings) => settings.CameraWindow.Open;

    protected override void Save(AppSettings settings, bool state) => settings.CameraWindow.Open = state;

    /// <summary>Not when she has since switched to OBS, which can't draw it.</summary>
    protected override bool CanRestore(AppSettings settings) => settings.UsesBuiltInEngine();

    protected override void OnDisposing()
    {
        _studio.StateChanged -= OnChoiceMayHaveChanged;
        Settings.Changed -= OnChoiceMayHaveChanged;
        _obs.EventReceived -= OnObsEvent;
        _feed.Changed -= OnFeedChanged;
        lock (_choiceGate) _disposed = true;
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

            var saved = Settings.Current.CameraWindow;
            var cameras = CameraWindowChoice.Cameras(_studio.State);
            var showing = CameraWindowChoice.Pick(saved.Camera, saved.WholePicture, cameras);
            lock (Gate)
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
            RaiseChanged();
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
            lock (RememberGate)
            {
                if (nothingToDo(Settings.Current.CameraWindow))
                {
                    return false;
                }

                Settings.Update(s =>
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
            Logger.LogWarning(ex, "Couldn't remember what the camera window shows");
            return false;
        }
    }

    private void OnChoiceMayHaveChanged(object? sender, EventArgs e) => UpdateChoice();

    private void OnFeedChanged(object? sender, EventArgs e) => RaiseChanged();

    /// <summary>A camera she picked that's renamed (on the Studio page, say) is still the one it shows.</summary>
    private void OnObsEvent(object? sender, ObsEvent e)
    {
        if (!string.Equals(e.EventType, InputNameChanged, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            if (JsonRead.Text(e.EventData, "oldInputName") is not { Length: > 0 } oldName
                || JsonRead.Text(e.EventData, "inputName") is not { Length: > 0 } newName
                || string.Equals(oldName, newName, StringComparison.Ordinal))
            {
                return;
            }

            if (RememberChoice(w => !string.Equals(w.Camera, oldName, StringComparison.Ordinal), w => w.Camera = newName))
            {
                Logger.LogInformation("The camera window's camera was renamed. It keeps showing it.");
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Couldn't read a renamed source for the camera window.");
        }

        UpdateChoice();
    }
}
