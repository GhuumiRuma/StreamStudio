using System.Text.RegularExpressions;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>The Client ID of her own app on Twitch's developer site. It's public, not a password.</summary>
public static partial class TwitchClientId
{
    /// <summary>The Client ID as Twitch writes it (lowercase letters and digits), or null when it can't be one.</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        return Pattern().IsMatch(value) ? value : null;
    }

    [GeneratedRegex("^[a-z0-9]{20,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>The addresses the Connect Twitch page shows or opens.</summary>
public static class TwitchLinks
{
    /// <summary>Where she turns on two-step login, which Twitch needs before she can register an app.</summary>
    public const string Security = "https://www.twitch.tv/settings/security";

    /// <summary>The developer console's "Register Your Application" form.</summary>
    public const string RegisterApp = "https://dev.twitch.tv/console/apps/create";

    /// <summary>The OAuth Redirect URL the form needs. This sign-in never uses it.</summary>
    public const string RedirectUrl = "http://localhost";

    /// <summary>
    /// The address where she approves the sign-in, only when it's an https address on twitch.tv or www.twitch.tv
    /// (so the app never opens anything else in her browser), or null.
    /// </summary>
    public static string? SafeActivateUri(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        var host = uri.IdnHost;
        return string.Equals(host, "twitch.tv", StringComparison.OrdinalIgnoreCase) || string.Equals(host, "www.twitch.tv", StringComparison.OrdinalIgnoreCase)
            ? uri.AbsoluteUri
            : null;
    }
}

/// <summary>Her Twitch user ID and login name, as Twitch gives them.</summary>
internal static partial class TwitchNames
{
    public static string? UserId(string? text)
    {
        var value = text?.Trim();
        return !string.IsNullOrEmpty(value) && value.Length <= 20 && value.All(char.IsAsciiDigit) ? value : null;
    }

    public static string? Login(string? text)
    {
        var value = text?.Trim().ToLowerInvariant();
        return value is not null && LoginPattern().IsMatch(value) ? value : null;
    }

    [GeneratedRegex("^[a-z0-9_]{1,25}$", RegexOptions.CultureInvariant)]
    private static partial Regex LoginPattern();
}

/// <summary>Where her Twitch sign-in is kept in secrets.dat (encrypted for her Windows account, and masked in logs).</summary>
internal static class TwitchSecretNames
{
    public const string AccessToken = "twitch-access-token";
    public const string RefreshToken = "twitch-refresh-token";
}
