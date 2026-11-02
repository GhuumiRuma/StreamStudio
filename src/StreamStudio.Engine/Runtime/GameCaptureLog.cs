using System.Text.RegularExpressions;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// Reads win-capture's game capture log lines (game-capture.c: "[game-capture: '&lt;source&gt;'] ...") to tell when a
/// game won't let itself be captured, which is usually anti-cheat, and when capture starts working again.
/// </summary>
internal static partial class GameCaptureLog
{
    /// <summary>The source issue kind the app shows a friendly fallback for (window or whole-screen capture).</summary>
    public const string BlockedKind = "game-blocked";

    /// <summary>The source and whether the line means capture is working (true) or the game blocked it (false); null for other lines.</summary>
    public static (string Source, bool Capturing)? Read(string message)
    {
        var match = Line().Match(message);
        return match.Success ? (match.Groups["source"].Value, match.Groups["ok"].Success) : null;
    }

    // "Cannot capture ... due to being blacklisted" is left out: in "any full-screen game" mode it's normal for
    // full-screen browsers, Explorer and launchers, which game capture deliberately ignores.
    [GeneratedRegex(@"^\[game-capture: '(?<source>.{1,256})'\] (?:(?<ok>shared texture capture successful|memory capture successful)|inject process failed: -?\d+|could not open process: .*|hook_direct: could not open process: .*|hook_direct: inject failed: -?\d+)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Line();
}
