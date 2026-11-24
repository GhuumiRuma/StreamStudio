using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Shell;

public static class RunKeyCommand
{
    public const string ValueName = "StreamStudio";

    public static string Format(string exePath) => $"\"{exePath}\" --minimized";

    // Velopack installs a small launcher next to current\ that always starts the newest version. It is
    // named after the package title ("Stream Studio.exe"); the exe name is a fallback if the title changes.
    private static readonly string[] VelopackStubNames = ["Stream Studio.exe", "StreamStudio.exe"];

    public static string ResolveLaunchExe(string processPath)
    {
        if (InstallRootFor(processPath) is { } root)
        {
            foreach (var name in VelopackStubNames)
            {
                var stub = Path.Combine(root, name);
                if (File.Exists(stub)) return stub;
            }
        }
        return processPath;
    }

    /// <summary>The Velopack install folder (the parent of current\), or null when not running from an install.</summary>
    public static string? InstallRootFor(string processPath)
    {
        var current = new FileInfo(processPath).Directory;
        return current?.Name.Equals("current", StringComparison.OrdinalIgnoreCase) == true && current.Parent is not null
            ? current.Parent.FullName
            : null;
    }

    /// <summary>True when a Run-key command starts an exe inside <paramref name="installRoot"/>.</summary>
    public static bool PointsInto(string? command, string installRoot)
    {
        if (string.IsNullOrWhiteSpace(command) || string.IsNullOrWhiteSpace(installRoot)) return false;
        var text = command.Trim();
        string exe;
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end <= 1) return false;
            exe = text[1..end];
        }
        else
        {
            var space = text.IndexOf(' ');
            exe = space < 0 ? text : text[..space];
        }
        return PathGuard.IsUnder(exe, installRoot);
    }
}
