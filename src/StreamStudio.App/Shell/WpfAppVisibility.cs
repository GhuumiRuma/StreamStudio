using StreamStudio.Core.Obs;

namespace StreamStudio.App.Shell;

/// <summary>
/// Whether anyone can see Stream Studio's window. The live OBS picture, scene thumbnails and level meters stop asking
/// OBS for anything while the window is minimized or hidden in the tray, so they never cost the stream anything.
/// </summary>
internal sealed class WpfAppVisibility : IAppVisibility
{
    private volatile bool _visible = true;

    public bool IsVisible => _visible;

    public event EventHandler? Changed;

    public void Update(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
