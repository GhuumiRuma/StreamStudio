using System.Globalization;
using System.Text.RegularExpressions;
using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Presentation.Widgets;

public sealed record GoalTemplate(string Name, GoalKind Kind, double Target, string Title, string? Currency, string? Unit, GoalStyle Style, string Color);

public static partial class GoalPresentation
{
    public static IReadOnlyList<GoalTemplate> Templates { get; } =
    [
        new("Follower goal", GoalKind.Followers, 100, "Follower goal", null, "followers", GoalStyle.Bar, "#22C55E"),
        new("Sub goal", GoalKind.Subscribers, 50, "Sub goal", null, "subs", GoalStyle.Ring, "#8B5CF6"),
        new("Tip goal", GoalKind.Tips, 100, "Tip goal", "USD", null, GoalStyle.Bar, "#F59E0B"),
        new("Custom goal", GoalKind.Custom, 100, "Custom goal", null, "push-ups", GoalStyle.Text, "#06B6D4"),
    ];

    public static Goal Create(GoalTemplate template, IEnumerable<LayoutBox>? occupied = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        var width = template.Style == GoalStyle.Ring ? 220 : 560;
        var height = template.Style == GoalStyle.Ring ? 220 : 110;
        return new Goal
        {
            Id = StudioIds.New(),
            Title = template.Title,
            Kind = template.Kind,
            Source = GoalSource.Manual,
            Target = template.Target,
            Currency = template.Currency,
            Unit = template.Unit,
            Style = template.Style,
            Color = template.Color,
            Visible = true,
            CelebrateWhenReached = true,
            Box = LayoutBox.FreeSpotInSafeZone(width, height, 40, occupied ?? []),
        };
    }

    public static double Percent(Goal goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        return goal.Target <= 0 ? 100 : Math.Max(0, goal.Current / goal.Target * 100);
    }

    public static string ProgressText(Goal goal, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(goal);
        culture ??= CultureInfo.CurrentCulture;
        var current = FormatAmount(goal.Current, goal, culture);
        var target = FormatAmount(goal.Target, goal, culture);
        var unit = Unit(goal);
        return string.IsNullOrWhiteSpace(unit) ? $"{current} / {target}" : $"{current} / {target} {unit}";
    }

    public static string PercentText(Goal goal) => $"{Percent(goal):0}%";

    public static string Unit(Goal goal) => goal.Kind switch
    {
        GoalKind.Followers => "followers",
        GoalKind.Subscribers => "subs",
        GoalKind.Tips => string.Empty,
        _ => string.IsNullOrWhiteSpace(goal.Unit) ? "items" : goal.Unit.Trim(),
    };

    public static string FormatAmount(double value, Goal goal, CultureInfo culture)
    {
        if (goal.Kind != GoalKind.Tips)
        {
            return value % 1 == 0 ? value.ToString("0", culture) : value.ToString("0.##", culture);
        }

        try
        {
            var regionCulture = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
                .FirstOrDefault(c => string.Equals(new RegionInfo(c.Name).ISOCurrencySymbol, goal.Currency ?? "USD", StringComparison.OrdinalIgnoreCase));
            return value.ToString("C0", regionCulture ?? culture);
        }
        catch (ArgumentException)
        {
            return $"{(goal.Currency ?? "USD").ToUpperInvariant()} {value:0}";
        }
    }
}

/// <param name="SceneIntroSeconds">When set, the text shows only for this many seconds after its scene goes live.</param>
public sealed record TextTemplate(string Name, TextKind Kind, string Text, string? Subtitle, double TickerSpeed, int? SceneIntroSeconds = null);

public static class TextWidgetTemplates
{
    /// <summary>The word a text can hold to show the name of the scene that is on screen, such as "Now in {scene}".</summary>
    public const string SceneNameWord = "{scene}";

    public static IReadOnlyList<TextTemplate> All { get; } =
    [
        new("Follow me", TextKind.Banner, "Follow me @yourname", null, 120),
        new("Be right back", TextKind.Banner, "Be right back", null, 120),
        new("Now playing", TextKind.LowerThird, "Now playing", "Artist - Song", 120),
        new("Welcome ticker", TextKind.Ticker, "Welcome, new followers! Thanks for being here 💜", null, 110),
        new("Like and subscribe", TextKind.Ticker, "Enjoying the stream? Like and subscribe! 💜", null, 110),
        new("Scene title", TextKind.Banner, SceneNameWord, null, 120, SceneIntroSeconds: 5),
        new("Social media bar", TextKind.Socials, "", null, 90),
    ];

    /// <param name="scene">The scene the viewer is working on. The new text then belongs to that scene only; null makes it show in every scene.</param>
    public static TextItem Create(TextTemplate template, IEnumerable<LayoutBox>? occupied = null, string? scene = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        var width = template.Kind == TextKind.Socials ? 600 : 560;
        var height = template.Kind switch { TextKind.LowerThird => 120, TextKind.Socials => 84, _ => 100 };
        var preferredY = template.Kind switch { TextKind.LowerThird => 820, TextKind.Ticker => 930, TextKind.Socials => 980, _ => 60 };
        return new TextItem
        {
            Id = StudioIds.New(),
            Name = template.Name,
            Kind = template.Kind,
            Text = template.Text,
            Subtitle = template.Subtitle,
            TickerSpeed = template.TickerSpeed,
            SceneIntroSeconds = template.SceneIntroSeconds,
            Scenes = scene is null ? null : [scene],
            Visible = true,
            Animation = template.Kind == TextKind.Ticker ? ShowAnimation.None : template.Kind == TextKind.Socials ? ShowAnimation.Fade : ShowAnimation.Slide,
            Style = template.Kind == TextKind.Socials ? new TextStyle { FontSize = 40 } : new TextStyle(),
            Box = LayoutBox.FreeSpotInSafeZone(width, height, preferredY, occupied ?? []),
        };
    }
}

public static partial class TimerPresentation
{
    public static StreamTimer Create(TimerKind kind, DateTimeOffset now, IEnumerable<LayoutBox>? occupied = null)
    {
        var timer = new StreamTimer
        {
            Id = StudioIds.New(),
            Kind = kind,
            Name = kind switch { TimerKind.CountdownTo => "Countdown to time", TimerKind.Stopwatch => "Stopwatch", TimerKind.StreamUptime => "Stream uptime", _ => "Countdown" },
            Label = kind == TimerKind.StreamUptime ? "Live for" : "Timer",
            Visible = true,
            Box = LayoutBox.FreeSpotInSafeZone(420, 140, 60, occupied ?? []),
        };
        if (kind == TimerKind.CountdownTo) timer.TargetTime = now.AddMinutes(10);
        return timer;
    }

    public static bool TryParseDuration(string? text, out long milliseconds)
    {
        milliseconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 3) return false;
        if (parts.Any(p => p.Length == 0 || !int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _))) return false;
        var numbers = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        var span = numbers.Length switch
        {
            1 => TimeSpan.FromMinutes(numbers[0]),
            2 when numbers[1] < 60 => new TimeSpan(0, numbers[0], numbers[1]),
            3 when numbers[1] < 60 && numbers[2] < 60 => new TimeSpan(numbers[0], numbers[1], numbers[2]),
            _ => TimeSpan.Zero,
        };
        if (span <= TimeSpan.Zero) return false;
        milliseconds = (long)span.TotalMilliseconds;
        return true;
    }

    public static string Display(StreamTimer timer, DateTimeOffset now, DateTimeOffset? liveSince)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (timer.Kind == TimerKind.StreamUptime && liveSince is null) return "Starts when you go live";
        var roundUp = timer.Kind is TimerKind.Countdown or TimerKind.CountdownTo;
        return TimerMath.Format(TimerMath.DisplayMs(timer, now, liveSince), roundUp);
    }

    public static string StateText(StreamTimer timer, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(timer);
        if (TimerMath.IsDone(timer, now)) return "Done";
        return timer.State switch
        {
            TimerRunState.Running => "Running",
            TimerRunState.Paused => "Paused",
            _ => "Stopped",
        };
    }

    public static bool IsPastTarget(DateTimeOffset targetUtc, DateTimeOffset nowUtc) => targetUtc <= nowUtc;

    public static IReadOnlyList<string> ScreenNamesUsingTimer(StudioState state, string timerId)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Screens
            .Where(screen => string.Equals(screen.TimerId, timerId, StringComparison.Ordinal))
            .Select(screen => string.IsNullOrWhiteSpace(screen.Name) ? screen.Title : screen.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
    }
}

public static partial class TwitchChannelNames
{
    public static bool TryNormalize(string? input, out string channel, out string? problem)
    {
        channel = string.Empty;
        problem = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            problem = "Add a Twitch channel name.";
            return false;
        }

        var value = input.Trim().TrimStart('@').Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Host.Contains("twitch.tv", StringComparison.OrdinalIgnoreCase))
        {
            value = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        }

        value = value.Trim().TrimStart('@').ToLowerInvariant();
        if (value.Length is < 4 or > 25)
        {
            problem = "Twitch names are 4 to 25 characters.";
            return false;
        }

        if (!TwitchLoginRegex().IsMatch(value))
        {
            problem = "Use only letters, numbers, and underscores.";
            return false;
        }

        channel = value;
        return true;
    }

    [GeneratedRegex("^[a-z0-9_]{4,25}$", RegexOptions.CultureInvariant)]
    private static partial Regex TwitchLoginRegex();
}
