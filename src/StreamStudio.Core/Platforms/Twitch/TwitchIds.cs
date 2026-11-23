using System.Text.RegularExpressions;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>The Client ID of an app on Twitch's developer site: Stream Studio's own, or one she registered herself. It's public, not a password.</summary>
public static partial class TwitchClientId
{
    /// <summary>
    /// The Client ID of the "Stream Studio" app registered on Twitch's developer site (Client Type: Public). Everyone who
    /// uses Stream Studio connects Twitch through this one app, so nobody has to register their own. It isn't a secret
    /// (Twitch puts it in the address people approve a sign-in at), and there is no Client Secret anywhere in this code:
    /// the sign-in is Twitch's Device Code Grant Flow, which a Public app needs none for.
    /// A fork or differently named build of Stream Studio must replace this with the Client ID of its own Twitch app:
    /// Twitch doesn't allow one Client ID to be shared between different apps. Blank means "register your own app".
    /// </summary>
    public static string BuiltIn { get; } = "nkwzj0ptwi9ptdjo9jlmnk53e0m2qv";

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
    /// Stream Studio's privacy notice (PRIVACY.md in its GitHub project, on the default branch). Twitch asks every app to keep
    /// a public one. A fork points this at its own copy.
    /// </summary>
    public const string PrivacyNotice = "https://github.com/GhuumiRuma/StreamStudio/blob/HEAD/PRIVACY.md";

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
