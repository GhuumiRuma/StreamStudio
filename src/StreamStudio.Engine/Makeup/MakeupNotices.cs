using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Makeup;

/// <summary>
/// Picks the makeup problems the owner should hear about out of the engine log. An error line means the effect has
/// stopped or can't start, so her picture may be shown as it is; everything else is for the log only. The same notice
/// is only given once in a while, so a filter that keeps failing doesn't keep interrupting her.
/// </summary>
internal sealed class MakeupNotices(TimeProvider? time = null)
{
    public const string Category = "makeup";

    /// <summary>The line <see cref="FaceModels"/> writes when the face-finding files can't be used.</summary>
    public const string ModelsFailed = "The face models couldn't be loaded.";

    public const string ModelsNotice = "Makeup and touch-up couldn't start looking for faces, so your picture is shown without it. Installing Stream Studio again should fix this.";

    // The switch in Effects only turns the filter on and off. The filter and its face thread are kept, so one that has stopped
    // stays stopped until Stream Studio is opened again and makes new ones.
    public const string ProblemNotice = "Makeup and touch-up ran into a problem, so your picture may be shown without it. Quitting Stream Studio and opening it again may help.";

    // Errors the effect gets over by itself, or that she can't do anything about.
    private static readonly string[] Quiet =
    [
        "Looking for faces failed once",
        "Could not close the makeup filter",
    ];

    private static readonly TimeSpan Between = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _told = [];

    /// <summary>What to tell the owner about this log line, or null when it isn't worth a notice (or she was told lately).</summary>
    public string? For(EngineLogLevel level, string category, string message)
    {
        if (level != EngineLogLevel.Error || !string.Equals(category, Category, StringComparison.Ordinal))
        {
            return null;
        }

        if (Quiet.Any(prefix => message.StartsWith(prefix, StringComparison.Ordinal)))
        {
            return null;
        }

        var notice = message.StartsWith(ModelsFailed, StringComparison.Ordinal) ? ModelsNotice : ProblemNotice;
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_told.TryGetValue(notice, out var at) && now - at < Between)
            {
                return null;
            }

            _told[notice] = now;
        }

        return notice;
    }
}
