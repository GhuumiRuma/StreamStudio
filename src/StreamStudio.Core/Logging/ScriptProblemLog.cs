using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace StreamStudio.Core.Logging;

/// <summary>
/// Writes the script problems a page reports (the app's own page or the overlay in a browser) to the log. Only the kind,
/// the file's name, the position and a short message with its links removed are kept, and a page that repeats a problem
/// in a loop is capped, so it can't fill the log.
/// </summary>
public sealed partial class ScriptProblemLog(ILogger logger, TimeProvider? time = null)
{
    public const int MaxPerMinute = 20;
    private const int MaxMessage = 200;
    private const int MaxName = 60;
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private DateTimeOffset _windowStart;
    private int _inWindow;

    /// <summary>Logs one report written as <c>{"kind","message","file","line","column"}</c>. False when it isn't one, or the cap was reached.</summary>
    public bool TryLog(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!TakeTurn())
            {
                return false;
            }

            AppEvents.PageScriptProblem(
                logger,
                Clean(Text(root, "kind"), 20),
                FileName(Text(root, "file")),
                Number(root, "line"),
                Number(root, "column"),
                Clean(Text(root, "message"), MaxMessage));
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private bool TakeTurn()
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (now - _windowStart >= TimeSpan.FromMinutes(1))
            {
                _windowStart = now;
                _inWindow = 0;
            }

            return ++_inWindow <= MaxPerMinute;
        }
    }

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static int Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? Math.Clamp(n, 0, 10_000_000) : 0;

    private static string FileName(string file)
    {
        var cut = file.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            file = file[..cut];
        }

        var name = file[(file.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.Length == 0 ? "unknown" : Clean(name, MaxName);
    }

    private static string Clean(string text, int max)
    {
        text = Links().Replace(text, "(link)");
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length <= max ? text : text[..max];
    }

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9+.\-]*://\S+")]
    private static partial Regex Links();
}
