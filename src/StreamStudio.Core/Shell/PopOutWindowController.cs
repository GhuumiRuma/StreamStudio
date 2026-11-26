using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Shell;

/// <summary>
/// A window Stream Studio pops out: the chat window over a game, the soundboard or the camera window.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when it opens or closes, and for each window's own news.
/// </summary>
public interface IPopOutWindow : INotifyChanged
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

/// <summary>A pop-out window's window itself, drawn by the app.</summary>
/// <typeparam name="TState">What the window shows: whether it's open, and anything else it has (the chat window's lock).</typeparam>
public interface IPopOutWindowHost<TState>
{
    /// <summary>
    /// Makes the window match <paramref name="state"/>. It can be called on any thread and returns straight away; the
    /// window catches up on its own thread, always to the latest call. It's called inside the controller's lock, so it
    /// never calls back into the controller.
    /// </summary>
    void Apply(TState state);

    /// <summary>She closed it with its own close button.</summary>
    event EventHandler? CloseRequested;

    /// <summary>
    /// The window went away without being asked to (Windows closed it, say). It isn't remembered as closed, so it comes
    /// back next time, the same as after Stream Studio quits.
    /// </summary>
    event EventHandler? ClosedUnexpectedly;
}

/// <summary>A pop-out window that comes back when Stream Studio starts if it was open as Stream Studio quit.</summary>
public interface IRestorableWindow
{
    /// <summary>What the log calls it ("chat window").</summary>
    string Name { get; }

    /// <summary>At start: when it was open as Stream Studio last closed, it opens again where she left it.</summary>
    void RestoreAtStart();

    /// <summary>Stream Studio is quitting: it goes with it straight away, still remembered as open, so it comes back next time.</summary>
    void CloseForQuit();
}

/// <summary>
/// What a pop-out window does, apart from drawing it: it opens and closes, remembers for next time whether it was open,
/// opens again at start when it was, and closes with Stream Studio. Each change is made under <see cref="Gate"/> and
/// the window is told inside it, so the window always ends up in the last state; the change is saved, then
/// <see cref="Changed"/> is raised once the lock is let go.
/// </summary>
/// <typeparam name="TState">What it shows and remembers: whether it's open, and anything else it has (the chat window's lock).</typeparam>
public abstract class PopOutWindowController<TState> : IPopOutWindow, IRestorableWindow, IDisposable
    where TState : struct, IEquatable<TState>
{
    private readonly IPopOutWindowHost<TState> _host;
    private readonly ObservableState<TState> _state;
    private readonly string _title;
    private bool _stopped;

    /// <param name="name">What the log calls it ("chat window").</param>
    /// <param name="closed">How it starts: closed, and otherwise as she left it.</param>
    protected PopOutWindowController(ISettingsService settings, IPopOutWindowHost<TState> host, ILogger logger, string name, TState closed)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrEmpty(name);
        Settings = settings;
        Logger = logger;
        Name = name;
        _host = host;
        _title = string.Concat(name[..1].ToUpperInvariant(), name[1..]);
        _state = new ObservableState<TState>(closed, this, gate: Gate);
        host.CloseRequested += OnCloseRequested;
        host.ClosedUnexpectedly += OnClosedUnexpectedly;
    }

    public string Name { get; }

    public bool IsOpen => IsOpenIn(_state.Current);

    public event EventHandler? Changed
    {
        add => _state.Changed += value;
        remove => _state.Changed -= value;
    }

    /// <summary>The window's lock: its state changes under it, and the window is told inside it. Taken after <see cref="RememberGate"/>.</summary>
    protected object Gate { get; } = new();

    /// <summary>Held while the window's state is saved, so it's saved one change at a time, each with the latest state.</summary>
    protected object RememberGate { get; } = new();

    protected ISettingsService Settings { get; }

    protected ILogger Logger { get; }

    protected TState State => _state.Current;

    /// <summary>Open, and not stopped by quitting or <see cref="Dispose"/>. Read it inside <see cref="Gate"/> to act on it.</summary>
    protected bool IsShowing
    {
        get
        {
            lock (Gate) return !_stopped && IsOpenIn(_state.Current);
        }
    }

    public void Open() => Change(state => IsOpenIn(state) ? null : Opened(state));

    public void Close() => Change(state => IsOpenIn(state) ? Closed(state) : null);

    public void Toggle() => Change(state => IsOpenIn(state) ? Closed(state) : Opened(state));

    public void RestoreAtStart()
    {
        var settings = Settings.Current;
        var saved = Saved(settings);
        if (IsOpenIn(saved) && CanRestore(settings))
        {
            Change(state => IsOpenIn(state) ? null : saved, remember: false);
        }
    }

    public void CloseForQuit()
    {
        bool wasOpen;
        lock (Gate)
        {
            if (_stopped) return;
            _stopped = true;
            wasOpen = IsOpenIn(_state.Current);
            _state.UpdateQuietly(Closed);
            Release();
            if (wasOpen) _host.Apply(_state.Current);
        }

        if (wasOpen)
        {
            Logger.LogInformation("{Window} closed because Stream Studio is quitting. It opens again next time.", _title);
            _state.RaiseChanged();
        }
    }

    public void Dispose()
    {
        _host.CloseRequested -= OnCloseRequested;
        _host.ClosedUnexpectedly -= OnClosedUnexpectedly;
        OnDisposing();
        lock (Gate)
        {
            _stopped = true;
            Release();
        }
    }

    /// <summary>
    /// Moves to the state <paramref name="next"/> picks, or stays put when it returns null. The window is told inside the
    /// lock, so it always ends up in the last state; it only queues the work when called off its thread.
    /// </summary>
    protected void Change(Func<TState, TState?> next, bool remember = true)
    {
        TState from, to;
        lock (Gate)
        {
            from = _state.Current;
            if (_stopped || next(from) is not { } target || target.Equals(from)) return;
            if (IsOpenIn(target) && !IsOpenIn(from) && !TryHold()) return;
            if (!IsOpenIn(target)) Release();
            _state.UpdateQuietly(_ => target);
            to = target;
            _host.Apply(to);
        }

        if (remember) Remember();
        Logger.LogInformation("{Window} {Change}.", _title, Describe(from, to));
        _state.RaiseChanged();
    }

    /// <summary>Raises <see cref="Changed"/> for news of the window's own. Never while holding <see cref="Gate"/>.</summary>
    protected void RaiseChanged() => _state.RaiseChanged();

    protected abstract bool IsOpenIn(TState state);

    /// <summary>The state <see cref="Open"/> moves to from the closed <paramref name="state"/>.</summary>
    protected abstract TState Opened(TState state);

    /// <summary>The open <paramref name="state"/>, closed.</summary>
    protected abstract TState Closed(TState state);

    /// <summary>The state as <paramref name="settings"/> remember it.</summary>
    protected abstract TState Saved(AppSettings settings);

    /// <summary>Remembers <paramref name="state"/> in <paramref name="settings"/>.</summary>
    protected abstract void Save(AppSettings settings, TState state);

    /// <summary>Whether it may open again at start, when it was open as Stream Studio quit.</summary>
    protected virtual bool CanRestore(AppSettings settings) => true;

    /// <summary>The log's words for a change from <paramref name="from"/> to <paramref name="to"/>.</summary>
    protected virtual string Describe(TState from, TState to) => IsOpenIn(to) ? "opened" : "closed";

    /// <summary>Takes what it needs while it's open, inside the lock, as it opens. False keeps it closed.</summary>
    protected virtual bool TryHold() => true;

    /// <summary>Lets go of what <see cref="TryHold"/> took, inside the lock, as it closes or stops.</summary>
    protected virtual void Release()
    {
    }

    /// <summary>Saving its state failed. The window carries on as it is.</summary>
    protected virtual void RememberFailed(Exception exception) =>
        Logger.LogWarning(exception, "Couldn't remember whether the {Window} is open", Name);

    /// <summary>Stops listening to what the window listens to besides its own window, before it stops for good.</summary>
    protected virtual void OnDisposing()
    {
    }

    /// <summary>Saves its state. One save at a time, each with the latest state, so an older one never wins.</summary>
    private void Remember()
    {
        try
        {
            lock (RememberGate)
            {
                TState state;
                lock (Gate)
                {
                    if (_stopped) return;
                    state = _state.Current;
                }

                if (Saved(Settings.Current).Equals(state)) return;
                Settings.Update(s => Save(s, state));
            }
        }
        catch (Exception ex)
        {
            RememberFailed(ex);
        }
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    private void OnClosedUnexpectedly(object? sender, EventArgs e)
    {
        lock (Gate)
        {
            if (_stopped || !IsOpenIn(_state.Current)) return;
            _state.UpdateQuietly(Closed);
            Release();
            _host.Apply(_state.Current);
        }

        Logger.LogInformation("{Window} was closed by Windows. It opens again next time Stream Studio starts.", _title);
        _state.RaiseChanged();
    }
}
