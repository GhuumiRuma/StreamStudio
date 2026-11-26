namespace StreamStudio.Core.Shell;

/// <summary>The Magic Mirror: its own window, where makeup is tried on a camera and adjusted.</summary>
public interface IMagicMirrorWindow
{
    /// <summary>Shows the window (bringing it forward if it's already open).</summary>
    void Open();

    /// <summary>Closes the window. Does nothing when it isn't open.</summary>
    void Close();
}
