using Microsoft.Win32;

namespace StreamStudio.Core.Logging;

/// <summary>The names of the PC's graphics cards, for the context of a problem report (never anything about what's on screen).</summary>
public static class GraphicsCards
{
    private const string DisplayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11cd-bfc1-08002be10318}";

    /// <summary>Reads the names from the driver list; empty when it can't be read. Call it off the UI thread.</summary>
    public static IReadOnlyList<string> Read()
    {
        var names = new List<string>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(DisplayClass);
            if (root is null)
            {
                return names;
            }

            foreach (var sub in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(sub);
                if (key?.GetValue("DriverDesc") is string name && !string.IsNullOrWhiteSpace(name) && !names.Contains(name))
                {
                    names.Add(name.Trim());
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // The report simply has no graphics card line.
        }

        return names;
    }
}
