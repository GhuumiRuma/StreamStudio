using System.Text.RegularExpressions;

namespace StreamStudio.Engine.Runtime;

internal static partial class DShowDeviceBusyLog
{
    private static readonly string[] BusyHints =
    [
        "0x800705AA", // ERROR_NO_SYSTEM_RESOURCES from DirectShow when another app owns the device.
        "0x8007001F", // libdshowcapture logs this as "device already in use" from Run().
        "device already in use",
    ];

    public static bool IsBusyLine(string message) => BusyHints.Any(h => message.Contains(h, StringComparison.OrdinalIgnoreCase));

    public static string? SourceName(string message)
    {
        var match = SourcePrefix().Match(message);
        return match.Success ? match.Groups["source"].Value : null;
    }

    [GeneratedRegex("^(?<source>[^:]{1,160}): .*(0x800705AA|0x8007001F|device already in use)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SourcePrefix();
}
