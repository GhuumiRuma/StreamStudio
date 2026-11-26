using StreamStudio.Core.Obs;

namespace StreamStudio.App.Shell;

/// <summary>
/// Whether anyone can see Stream Studio's window. The live OBS picture, scene thumbnails and level meters stop asking
/// OBS for anything while the window is minimized or hidden in the tray, so they never cost the stream anything.
/// </summary>
internal sealed class WpfAppVisibility : IAppVisibility
{
    private readonly object _gate = new();
    private readonly Dictionary<string, bool> _windows = new(StringComparer.Ordinal);
    private volatile bool _visible = true;

    public bool IsVisible => _visible;

    public event EventHandler? Changed;

    /// <summary>The main window.</summary>
    public void Update(bool visible) => Update(MainWindowKey, visible);

    /// <summary>Says whether one of the app's windows can be seen. The app counts as visible while any of them can.</summary>
    public void Update(string window, bool visible)
    {
        lock (_gate)
        {
            _windows[window] = visible;
            var any = _windows.Values.Any(shown => shown);
            if (_visible == any) return;
            _visible = any;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private const string MainWindowKey = "main";
}
