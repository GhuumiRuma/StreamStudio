using StreamStudio.Core.Platforms.Twitch;

namespace StreamStudio.Core.Settings;

/// <summary>
/// Her Twitch connection for the viewer count, stream title and alerts (0.11.0): the Client ID she connects with (Stream
/// Studio's own Twitch app, or the app she registered herself), and who she connected as. A Client ID isn't a password.
/// The sign-in itself (the tokens) is kept in secrets.dat, never here.
/// </summary>
public sealed class TwitchAccountSettings
{
    /// <summary>
    /// The Client ID she connected with, saved once Twitch has accepted it. Null until then, and until she connects Stream
    /// Studio uses its own built-in one; an app of her own that she pasted stays here until she goes back.
    /// </summary>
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
