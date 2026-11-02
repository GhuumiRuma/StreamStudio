using System.Globalization;
using System.Text.RegularExpressions;

namespace StreamStudio.Core.Presentation.Widgets;

public static partial class WidgetStyle
{
    public static string ColorFromCss(string? css, string fallback = "#000000")
    {
        if (string.IsNullOrWhiteSpace(css) || string.Equals(css, "transparent", StringComparison.OrdinalIgnoreCase)) return fallback;
        var value = css.Trim();
        if (HexRegex().IsMatch(value)) return value;
        var match = RgbaRegex().Match(value);
        if (!match.Success) return fallback;
        return $"#{int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture):X2}{int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture):X2}{int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture):X2}";
    }

    public static double OpacityFromCss(string? css, double fallback = 0.55)
    {
        if (string.IsNullOrWhiteSpace(css) || string.Equals(css, "transparent", StringComparison.OrdinalIgnoreCase)) return 0;
        var match = RgbaRegex().Match(css.Trim());
        return match.Success && double.TryParse(match.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? Math.Clamp(value, 0, 1) : fallback;
    }

    public static string Background(string color, double opacity, bool none = false)
    {
        if (none || opacity <= 0) return "transparent";
        color = ColorFromCss(color);
        var r = Convert.ToInt32(color.Substring(1, 2), 16);
        var g = Convert.ToInt32(color.Substring(3, 2), 16);
        var b = Convert.ToInt32(color.Substring(5, 2), 16);
        return $"rgba({r},{g},{b},{Math.Clamp(opacity, 0, 1).ToString("0.##", CultureInfo.InvariantCulture)})";
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant)] private static partial Regex HexRegex();
    [GeneratedRegex("^rgba?\\(\\s*(\\d{1,3})\\s*,\\s*(\\d{1,3})\\s*,\\s*(\\d{1,3})(?:\\s*,\\s*([0-9.]+))?\\s*\\)$", RegexOptions.CultureInvariant)] private static partial Regex RgbaRegex();
}
