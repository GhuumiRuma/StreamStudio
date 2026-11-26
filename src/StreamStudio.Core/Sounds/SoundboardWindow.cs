using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Sounds;

/// <summary>
/// The pop-out soundboard (0.10.0): her sound buttons in a small window that stays on top of a game. Clicking a sound
/// plays it the same way the Soundboard page does, without taking the keyboard from the game.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when it opens or closes.
/// </summary>
public interface ISoundboardWindow : INotifyChanged
{
    /// <summary>The window is showing.</summary>
    bool IsOpen { get; }

    /// <summary>Pops it out. Nothing happens if it's already open.</summary>
    void Open();

    /// <summary>Closes it. It stays closed the next time Stream Studio starts.</summary>
    void Close();

    /// <summary>Opens it when it's closed, and closes it when it's open.</summary>
    void Toggle();
}

/// <summary>The window itself, drawn by the app.</summary>
public interface ISoundboardWindowHost
{
    /// <summary>
    /// Shows or hides the window. It can be called on any thread and returns straight away; the window catches up on
    /// its own thread, always to the latest call.
    /// </summary>
    void Apply(bool open);

    /// <summary>She closed it with its own close button.</summary>
    event EventHandler? CloseRequested;

    /// <summary>
    /// The window went away without being asked to (Windows closed it, say). It isn't remembered as closed, so it comes
    /// back next time, the same as after Stream Studio quits.
    /// </summary>
    event EventHandler? ClosedUnexpectedly;
}

/// <summary>
/// What the pop-out soundboard does, apart from drawing it: it opens and closes, and remembers whether it was open for
/// next time. Where it is and which board it shows are remembered by the window.
/// </summary>
public sealed class SoundboardWindowController : ISoundboardWindow, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly ISoundboardWindowHost _host;
    private readonly ILogger<SoundboardWindowController> _logger;
    private readonly object _gate = new();
    private readonly object _rememberGate = new();
    private bool _open;
    private bool _stopped;

    public SoundboardWindowController(ISettingsService settings, ISoundboardWindowHost host, ILogger<SoundboardWindowController> logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(logger);
        _settings = settings;
        _host = host;
        _logger = logger;
        host.CloseRequested += OnCloseRequested;
        host.ClosedUnexpectedly += OnClosedUnexpectedly;
    }

    public bool IsOpen { get { lock (_gate) return _open; } }

    public event EventHandler? Changed;

    public void Open() => Change(open => open ? null : true);

    public void Close() => Change(open => open ? false : null);

    public void Toggle() => Change(open => !open);

    /// <summary>At start: when the window was open as Stream Studio last closed, it opens again where she left it.</summary>
    public void RestoreAtStart()
    {
        if (_settings.Current.SoundboardWindow.Open)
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
            if (_stopped) return;
            _stopped = true;
            wasOpen = _open;
            _open = false;
            if (wasOpen) _host.Apply(false);
        }

        if (wasOpen)
        {
            _logger.LogInformation("Soundboard window closed because Stream Studio is quitting. It opens again next time.");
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
            if (_stopped || next(_open) is not { } target || target == _open) return;
            _open = target;
            open = target;
            _host.Apply(open);
        }

        if (remember) Remember();
        _logger.LogInformation("Soundboard window {Change}.", open ? "opened" : "closed");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Saves whether it's open. One save at a time, each with the latest state, so an older one never wins.</summary>
    private void Remember()
    {
        try
        {
            lock (_rememberGate)
            {
                bool open;
                lock (_gate)
                {
                    if (_stopped) return;
                    open = _open;
                }

                if (_settings.Current.SoundboardWindow.Open == open) return;
                _settings.Update(s => s.SoundboardWindow.Open = open);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't remember whether the soundboard window is open");
        }
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void OnClosedUnexpectedly(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_stopped || !_open) return;
            _open = false;
            _host.Apply(false);
        }

        _logger.LogInformation("Soundboard window was closed by Windows. It opens again next time Stream Studio starts.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _host.CloseRequested -= OnCloseRequested;
        _host.ClosedUnexpectedly -= OnClosedUnexpectedly;
        lock (_gate) _stopped = true;
    }
}
