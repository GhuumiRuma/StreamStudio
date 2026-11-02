using StreamStudio.Core.Platforms.Twitch;

namespace StreamStudio.Core.Settings;

/// <summary>
/// Her Twitch connection for the viewer count and stream title (0.11.0): the Client ID of her own app registration on
/// Twitch's developer site, and who she connected as. A Client ID isn't a password. The sign-in itself (the tokens) is
/// kept in secrets.dat, never here.
/// </summary>
public sealed class TwitchAccountSettings
{
    /// <summary>Her app's Client ID, saved once Twitch has accepted it. Null until then.</summary>
    public string? ClientId { get; set; }

    /// <summary>Her Twitch user ID (digits), from Twitch, once she has connected.</summary>
    public string? UserId { get; set; }

    /// <summary>Her Twitch login name, from Twitch, once she has connected.</summary>
    public string? Login { get; set; }

    /// <summary>Drops anything a damaged or hand-edited file could hold that Twitch would never have given.</summary>
    internal static TwitchAccountSettings Normalize(TwitchAccountSettings? settings)
    {
        settings ??= new TwitchAccountSettings();
        settings.ClientId = TwitchClientId.Normalize(settings.ClientId);
        settings.UserId = TwitchNames.UserId(settings.UserId);
        settings.Login = settings.UserId is null ? null : TwitchNames.Login(settings.Login);
        return settings;
    }
}
