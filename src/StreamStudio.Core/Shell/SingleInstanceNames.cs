using System.Security.Cryptography;
using System.Text;

namespace StreamStudio.Core.Shell;

public static class SingleInstanceNames
{
    public static string ForRoamingRoot(string roamingRoot)
    {
        var normalized = Path.GetFullPath(roamingRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant()[..16];
        return "Local\\StreamStudio-" + hash;
    }

    public static string ShowEventForMutex(string mutexName) => mutexName + "-show";

    /// <summary>Set by the running copy right after it has shown its window for a second copy.</summary>
    public static string ShownEventForMutex(string mutexName) => mutexName + "-shown";

    /// <summary>Set (and kept set) by the running copy once it has started quitting.</summary>
    public static string ClosingEventForMutex(string mutexName) => mutexName + "-closing";

    /// <summary>Asks the running copy to quit without any questions because an update is being installed.</summary>
    public static string QuitEventForMutex(string mutexName) => mutexName + "-quit";

    /// <summary>Asks the running copy to quit without any questions because Stream Studio is being uninstalled.</summary>
    public static string UninstallEventForMutex(string mutexName) => mutexName + "-uninstall";

    /// <summary>
    /// Test copies only (STREAMSTUDIO_DATA_ROOT set): does what the tray icon's Quit does, for end-to-end tests that
    /// run where there's no taskbar to click.
    /// </summary>
    public static string TrayQuitTestEventForMutex(string mutexName) => mutexName + "-test-tray-quit";
}
