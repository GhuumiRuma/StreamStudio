namespace StreamStudio.Core.Presentation;

/// <summary>
/// Reads what a form field sends when it changes: its text, whether a tick box is ticked, a number or one of a list's
/// choices. Numbers are read the way this PC writes them. A value that can't be read gives the fallback, so a
/// half-typed number changes nothing.
/// </summary>
public static class FormValues
{
    /// <summary>The field's text; <paramref name="fallback"/> when it sent none, and "" when that's null too.</summary>
    public static string Text(object? value, string? fallback = null) => value?.ToString() ?? fallback ?? string.Empty;

    public static bool Checked(object? value) => value is true;

    public static double Number(object? value, double fallback) => double.TryParse(value?.ToString(), out var number) ? number : fallback;

    /// <summary>The number, but never below <paramref name="min"/>.</summary>
    public static double Number(object? value, double fallback, double min) => double.TryParse(value?.ToString(), out var number) ? Math.Max(min, number) : fallback;

    /// <summary>The number, kept between <paramref name="min"/> and <paramref name="max"/>.</summary>
    public static double Number(object? value, double fallback, double min, double max) => double.TryParse(value?.ToString(), out var number) ? Math.Clamp(number, min, max) : fallback;

    public static int Int(object? value, int fallback) => int.TryParse(value?.ToString(), out var number) ? number : fallback;

    public static int? IntOrNull(object? value) => int.TryParse(value?.ToString(), out var number) ? number : null;

    /// <summary>A whole number above zero, or null (nothing, or 0, means "off").</summary>
    public static int? PositiveOrNull(object? value) => int.TryParse(value?.ToString(), out var number) && number > 0 ? number : null;

    public static T Choice<T>(object? value, T fallback)
        where T : struct, Enum => Enum.TryParse<T>(value?.ToString(), out var choice) ? choice : fallback;

    /// <summary>Null for an empty or blank field, otherwise its text as it was typed.</summary>
    public static string? EmptyToNull(object? value) => value?.ToString() is { } text && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>Null for an empty or blank field, otherwise its text without spaces at either end.</summary>
    public static string? TrimToNull(object? value) => EmptyToNull(value)?.Trim();
}
