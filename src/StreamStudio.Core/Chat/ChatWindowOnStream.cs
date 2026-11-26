using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Logging;
using StreamStudio.Engine.Contracts.Json;

namespace StreamStudio.Core.Chat;

/// <summary>
/// Whether viewers can see the chat window. Game capture and window capture never show other windows, and Windows
/// keeps the chat window out of screen captures when it can. When it can't, a scene that shows the whole screen the
/// window is on (display capture) shows the window too, and the places that pop it out say so.
/// <see cref="INotifyChanged.Changed"/> is raised on any thread when <see cref="ViewersCanSee"/> changes.
/// </summary>
public interface IChatWindowOnStream : INotifyChanged
{
    /// <summary>The open chat window shows on stream, as far as Stream Studio can tell. False while it's closed.</summary>
    bool ViewersCanSee { get; }

    /// <summary>Looks again, in case a display capture was set to another screen since the last look.</summary>
    void Recheck();
}

/// <summary>
/// Looks at the scenes whenever the chat window opens, moves to another screen or closes, and whenever the scenes
/// change. Only the engine Stream Studio is connected to is looked at.
/// </summary>
public sealed class ChatWindowOnStream : IChatWindowOnStream, IDisposable
{
    /// <summary>Where OBS 32's display capture saves its screen: the screen's device path, or its short name.</summary>
    internal const string MonitorSetting = "monitor_id";

    /// <summary>What a display capture saves when no screen was picked. It shows nothing.</summary>
    internal const string NoScreen = "DUMMY";

    /// <summary>The longest a look at one display capture's settings may take; after that, it counts as showing the window.</summary>
    internal static TimeSpan LookTimeout { get; set; } = TimeSpan.FromSeconds(5);

    private readonly IChatWindow _window;
    private readonly IObsStudio _studio;
    private readonly ILogger<ChatWindowOnStream> _logger;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private string? _lookedAt;
    private long _generation;
    private bool _viewersCanSee;
    private bool _disposed;

    public ChatWindowOnStream(IChatWindow window, IObsStudio studio, ILogger<ChatWindowOnStream> logger)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(logger);
        _window = window;
        _studio = studio;
        _logger = logger;
        window.Changed += OnChanged;
        studio.StateChanged += OnChanged;
        Look(force: true);
    }

    public bool ViewersCanSee { get { lock (_gate) return _viewersCanSee; } }

    public event EventHandler? Changed;

    public void Recheck() => Look(force: true);

    /// <summary>
    /// The display captures that may show a screen on stream, by name: those turned on in any scene, and those that
    /// might be inside a group (a group's insides aren't listed, so whether they show can't be told): any that isn't in
    /// a scene's list, and while any group is turned on, every one. Empty when nothing's connected.
    /// </summary>
    public static IReadOnlyList<string> ScreenCaptures(ObsStudioState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.Connected) return [];
        var captures = new SortedSet<string>(StringComparer.Ordinal);
        var inScenes = new HashSet<string>(StringComparer.Ordinal);
        var aGroupShows = false;
        foreach (var scene in state.Scenes)
        {
            foreach (var item in scene.Items)
            {
                inScenes.Add(item.SourceName);
                if ((item.IsGroup || item.Kind == ObsSourceKind.Group) && item.Enabled) aGroupShows = true;
                if (item.Kind == ObsSourceKind.Screen && item.Enabled && !state.IsDraft(item.SourceName)) captures.Add(item.SourceName);
            }
        }

        foreach (var input in state.Inputs)
        {
            if (input.SourceKind == ObsSourceKind.Screen && (aGroupShows || !inScenes.Contains(input.Name)) && !state.IsDraft(input.Name)) captures.Add(input.Name);
        }

        return captures.ToArray();
    }

    /// <summary>
    /// Whether a display capture set to <paramref name="monitorId"/> shows the screen Windows calls by
    /// <paramref name="screenIds"/>. OBS 32 matches its saved screen against each screen's device path, then its short
    /// name (like \\.\DISPLAY1). When either side isn't known, it counts as showing it.
    /// </summary>
    public static bool ShowsScreen(string? monitorId, IReadOnlyList<string> screenIds)
    {
        ArgumentNullException.ThrowIfNull(screenIds);
        if (string.IsNullOrWhiteSpace(monitorId)) return true;
        if (string.Equals(monitorId, NoScreen, StringComparison.Ordinal)) return false;
        return screenIds.Count == 0 || screenIds.Contains(monitorId, StringComparer.OrdinalIgnoreCase);
    }

    private void OnChanged(object? sender, EventArgs e) => Look(force: false);

    /// <summary>
    /// Works out the answer again when the window's screen or the scenes' display captures changed (or always, when
    /// <paramref name="force"/>d). Reading the captures' screens happens off the caller's thread; a newer look wins.
    /// </summary>
    private void Look(bool force)
    {
        while (true)
        {
            var (screen, captures, signature) = Snapshot();
            long generation;
            lock (_gate)
            {
                if (_disposed || (!force && string.Equals(signature, _lookedAt, StringComparison.Ordinal))) return;
                _lookedAt = signature;
                generation = ++_generation;
            }

            if (captures.Count == 0)
            {
                Settle(generation, false);
            }
            else
            {
                var screenIds = screen!.ScreenIds;
                Task.Run(() => LookAsync(generation, screenIds, captures)).FireAndLog(_logger, "LookAsync");
            }

            // The window and the scenes are read outside the lock (each has its own), so a look on another thread that
            // read them earlier can start after this one. If things moved on meanwhile, look again so the newest wins.
            if (string.Equals(Snapshot().Signature, signature, StringComparison.Ordinal)) return;
            force = false;
        }
    }

    /// <summary>What the answer depends on right now: the window's screen, and the display captures that may show it.</summary>
    private (ChatWindowScreen? Screen, IReadOnlyList<string> Captures, string Signature) Snapshot()
    {
        var screen = _window.Screen;
        IReadOnlyList<string> captures = screen is { KeptOut: false } ? ScreenCaptures(_studio.State) : [];
        var signature = screen is null ? "closed"
            : screen.KeptOut ? "kept out"
            : string.Join('\n', screen.ScreenIds) + "\n|\n" + string.Join('\n', captures);
        return (screen, captures, signature);
    }

    private async Task LookAsync(long generation, IReadOnlyList<string> screenIds, IReadOnlyList<string> captures)
    {
        var seen = false;
        foreach (var name in captures)
        {
            if (Stale(generation)) return;
            string? monitorId;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                timeout.CancelAfter(LookTimeout);
                var settings = await _studio.GetInputSettingsAsync(name, timeout.Token).ConfigureAwait(false);
                monitorId = JsonRead.Text(settings, MonitorSetting);
            }
            catch (ObsRequestException ex) when (ex.Code == ObsRequestException.ResourceNotFound)
            {
                // Removed meanwhile, so it shows nothing; the scenes changing brings another look.
                continue;
            }
            catch (ObsException)
            {
                // Not connected any more, so nothing shows through it; that change brings another look.
                continue;
            }
            catch (Exception ex) when (ex is ObjectDisposedException || (ex is OperationCanceledException && _lifetime.IsCancellationRequested))
            {
                return;
            }
            catch (Exception ex)
            {
                // A display capture might show and which screen it shows can't be told (OBS refused or took too long),
                // so it counts as this one.
                _logger.LogDebug(ex, "Couldn't read which screen a display capture shows");
                monitorId = null;
            }

            if (ShowsScreen(monitorId, screenIds))
            {
                seen = true;
                break;
            }
        }

        Settle(generation, seen);
    }

    private bool Stale(long generation)
    {
        lock (_gate) return _disposed || generation != _generation;
    }

    private void Settle(long generation, bool viewersCanSee)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation || _viewersCanSee == viewersCanSee) return;
            _viewersCanSee = viewersCanSee;
        }

        if (viewersCanSee)
        {
            _logger.LogInformation("Viewers can see the chat window: a scene shows the whole screen it's on, and Windows can't keep it out of screen captures.");
        }
        else
        {
            _logger.LogDebug("Viewers can't see the chat window.");
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
        }

        _window.Changed -= OnChanged;
        _studio.StateChanged -= OnChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
