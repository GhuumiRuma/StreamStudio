using System.Globalization;

namespace StreamStudio.Core.Presentation;

/// <summary>A length of time as a clock: "0:07", "12:04" or "1:02:03".</summary>
public static class DurationText
{
    public static string Clock(TimeSpan time)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;
        return time.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes}:{time.Seconds:00}");
    }

    public static string Clock(double seconds) => Clock(TimeSpan.FromSeconds(double.IsFinite(seconds) ? seconds : 0));
}
