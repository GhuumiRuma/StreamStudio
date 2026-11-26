using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Hotkeys;
using StreamStudio.Core.Presentation.Sounds;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Sounds;

/// <summary>
/// What the open pop-out soundboard shows and does. It works out what to show again only when something it shows
/// changed (her sounds, or whether her keys are on), and says so only when the result is different, so the window only
/// redraws then. While she's testing her keys, the window calls <see cref="Refresh"/> once a second for the countdown.
/// </summary>
public sealed class SoundboardWindowModel : IDisposable, INotifyChanged
{
    private readonly IStudioStateProvider _studio;
    private readonly IStudioEvents _events;
    private readonly ISettingsService _settings;
    private readonly ISoundKeys _keys;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private SoundboardWindowView _view;
    private string? _boardId;
    private bool _disposed;

    public SoundboardWindowModel(IStudioStateProvider studio, IStudioEvents events, ISettingsService settings, ISoundKeys keys, TimeProvider time, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _studio = studio;
        _events = events;
        _settings = settings;
        _keys = keys;
        _time = time;
        _logger = logger;
        _boardId = settings.Current.SoundboardWindow.BoardId;
        _view = Build();
        studio.Changed += OnStudioChanged;
        keys.Changed += OnKeysChanged;
    }

    public SoundboardWindowView View { get { lock (_gate) return _view; } }

    /// <summary><see cref="View"/> changed. Raised on any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// She clicked a sound: it plays exactly as on the Soundboard page, where "On stream" or "Only me" says. A sound
    /// that's been deleted meanwhile doesn't play.
    /// </summary>
    public bool Play(string soundId)
    {
        if (string.IsNullOrEmpty(soundId) || !_studio.Current.Soundboards.Any(b => b.Sounds.Any(s => s.Id == soundId))) return false;
        _events.PlaySound(soundId);
        return true;
    }

    public void StopAll() => _events.StopAllSounds();

    /// <summary>She picked another board: it shows now, and next time the window opens.</summary>
    public void SelectBoard(string boardId)
    {
        if (string.IsNullOrEmpty(boardId) || !_studio.Current.Soundboards.Any(b => b.Id == boardId)) return;
        lock (_gate)
        {
            if (_disposed) return;
            _boardId = boardId;
        }

        Refresh();
        try
        {
            if (_settings.Current.SoundboardWindow.BoardId != boardId)
            {
                _settings.Update(s => s.SoundboardWindow.BoardId = boardId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Couldn't remember which board the soundboard window shows");
        }
    }

    /// <summary>Starts her key test, or stops it when it's on.</summary>
    public void ToggleTest()
    {
        if (_keys.State.Testing)
        {
            _keys.StopTest();
        }
        else
        {
            _keys.StartTest();
        }
    }

    /// <summary>Works out what to show again, and raises <see cref="Changed"/> when it's different. Returns whether it was.</summary>
    public bool Refresh()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            var view = Build();
            if (view.Equals(_view)) return false;
            _view = view;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private SoundboardWindowView Build() => SoundboardWindowPresenter.View(_studio.Current, _boardId, _keys.State, _time.GetUtcNow());

    private void OnStudioChanged(object? sender, StudioChangedEventArgs e)
    {
        if (e.Area is StudioAreas.Soundboards or StudioAreas.All) Refresh();
    }

    private void OnKeysChanged(object? sender, EventArgs e) => Refresh();

    public void Dispose()
    {
        _studio.Changed -= OnStudioChanged;
        _keys.Changed -= OnKeysChanged;
        lock (_gate) _disposed = true;
    }
}
