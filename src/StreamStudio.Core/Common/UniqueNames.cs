using System.Globalization;

namespace StreamStudio.Core.Common;

/// <summary>
/// Names that don't clash with ones already taken: the name itself when it's free, otherwise the name numbered from 2
/// ("Camera 2", "Camera 3" and so on) until one is. Each caller says what counts as taken, so it chooses whether case
/// matters.
/// </summary>
internal static class UniqueNames
{
    /// <summary>
    /// <paramref name="name"/> when <paramref name="isTaken"/> says it's free, otherwise the first of
    /// <paramref name="numbered"/>(2), (3) and so on that is.
    /// </summary>
    public static string Find(string name, Func<string, bool> isTaken, Func<int, string> numbered)
    {
        ArgumentNullException.ThrowIfNull(isTaken);
        ArgumentNullException.ThrowIfNull(numbered);
        if (!isTaken(name)) return name;
        for (var number = 2; ; number++)
        {
            var candidate = numbered(number);
            if (!isTaken(candidate)) return candidate;
        }
    }

    /// <summary>Like <see cref="Find(string, Func{string, bool}, Func{int, string})"/>, trying numbers below <paramref name="below"/> only. Null when they're all taken.</summary>
    public static string? Find(string name, Func<string, bool> isTaken, Func<int, string> numbered, int below)
    {
        ArgumentNullException.ThrowIfNull(isTaken);
        ArgumentNullException.ThrowIfNull(numbered);
        if (!isTaken(name)) return name;
        for (var number = 2; number < below; number++)
        {
            var candidate = numbered(number);
            if (!isTaken(candidate)) return candidate;
        }

        return null;
    }

    /// <summary>"Camera 2": the number after a space, written the same in every language.</summary>
    public static string Spaced(string name, int number) => name + " " + number.ToString(CultureInfo.InvariantCulture);

    /// <summary>"Camera (2)": the number in brackets, written the same in every language.</summary>
    public static string Bracketed(string name, int number) => name + " (" + number.ToString(CultureInfo.InvariantCulture) + ")";
}
