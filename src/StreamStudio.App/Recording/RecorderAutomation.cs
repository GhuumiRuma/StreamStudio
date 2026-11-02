using System.Windows;
using System.Windows.Automation.Peers;

namespace StreamStudio.App.Recording;

internal static class RecorderAutomation
{
    /// <summary>Tells a screen reader that a line it may be reading out has changed. Nothing happens when none is listening.</summary>
    public static void Announce(UIElement element)
    {
        if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
        {
            return;
        }

        UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
