using System.Globalization;

namespace StreamStudio.Core.Presentation;

/// <summary>
/// Reads what a form field sends when it changes: its text, whether a tick box is ticked, a number or one of a list's
/// choices. Numbers are read the way the page sends them, with a "." before the decimals whatever the PC's language
/// (number and range fields always send them so). A value that can't be read gives the fallback, so a half-typed
/// number changes nothing.
/// </summary>
public static class FormValues
{
    /// <summary>The field's text; <paramref name="fallback"/> when it sent none, and "" when that's null too.</summary>
    public static string Text(object? value, string? fallback = null) => value?.ToString() ?? fallback ?? string.Empty;

    public static bool Checked(object? value) => value is true;

    public static double Number(object? value, double fallback) => TryNumber(value, out var number) ? number : fallback;

    /// <summary>The number, but never below <paramref name="min"/>.</summary>
    public static double Number(object? value, double fallback, double min) => TryNumber(value, out var number) ? Math.Max(min, number) : fallback;

    /// <summary>The number, kept between <paramref name="min"/> and <paramref name="max"/>.</summary>
    public static double Number(object? value, double fallback, double min, double max) => TryNumber(value, out var number) ? Math.Clamp(number, min, max) : fallback;

    public static int Int(object? value, int fallback) => TryInt(value, out var number) ? number : fallback;

    public static int? IntOrNull(object? value) => TryInt(value, out var number) ? number : null;

    /// <summary>A whole number above zero, or null (nothing, or 0, means "off").</summary>
    public static int? PositiveOrNull(object? value) => TryInt(value, out var number) && number > 0 ? number : null;

    public static T Choice<T>(object? value, T fallback)
        where T : struct, Enum => Enum.TryParse<T>(value?.ToString(), out var choice) ? choice : fallback;

    /// <summary>Null for an empty or blank field, otherwise its text as it was typed.</summary>
    public static string? EmptyToNull(object? value) => value?.ToString() is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>Null for an empty or blank field, otherwise its text without spaces at either end.</summary>
    public static string? TrimToNull(object? value) => EmptyToNull(value)?.Trim();

    // The same number styles double.TryParse and int.TryParse use by default, but never the PC's language.
    private static bool TryNumber(object? value, out double number) =>
        double.TryParse(Invariant(value), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out number);

    private static bool TryInt(object? value, out int number) =>
        int.TryParse(Invariant(value), NumberStyles.Integer, CultureInfo.InvariantCulture, out number);

    private static string? Invariant(object? value) => value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value?.ToString();
}
