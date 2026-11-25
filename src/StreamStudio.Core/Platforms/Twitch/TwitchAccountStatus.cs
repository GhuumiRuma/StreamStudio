namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>Why connecting Twitch didn't work, so the Connect Twitch page can say what to do.</summary>
public enum TwitchConnectProblem
{
    None,

    /// <summary>What she pasted can't be a Client ID.</summary>
    ClientIdFormat,

    /// <summary>Twitch doesn't know that Client ID (for example, it's the Client Secret, or the app was deleted).</summary>
    ClientIdRefused,

    /// <summary>The app on Twitch is "Confidential"; this sign-in needs a "Public" one.</summary>
    ConfidentialApp,

    /// <summary>Twitch doesn't accept Stream Studio's own app (it doesn't know it, or it's "Confidential"): nothing she pasted.</summary>
    BuiltInRefused,

    /// <summary>She pressed Decline on Twitch.</summary>
    Denied,

    /// <summary>While connected, she approved the code on another Twitch account: nothing was switched.</summary>
    DifferentAccount,

    /// <summary>The code ran out before she approved it.</summary>
    Expired,

    NoInternet,

    /// <summary>Twitch is busy or having a problem.</summary>
    TwitchBusy,

    /// <summary>Twitch said no for another reason.</summary>
    TwitchSaidNo,
}

/// <summary>Her Twitch connection, for the Connect Twitch page. Never holds a token or the device code.</summary>
/// <param name="Login">Her Twitch name once she has connected (also kept while she needs to connect again).</param>
/// <param name="HasClientId">A Client ID is ready to connect with (Stream Studio's own, or the one she saved), so she doesn't need to register an app.</param>
/// <param name="UserCode">While connecting: the code Twitch shows her, to check it's the same one.</param>
/// <param name="ActivateUri">While connecting: where she approves it, only when it's an https address on twitch.tv.</param>
/// <param name="CodeExpiresAt">While connecting: when the code runs out.</param>
/// <param name="Problem">Why the last try didn't work, until she tries again.</param>
/// <param name="Approving">
/// She's connected and is connecting again to approve more permissions (0.12.0, for alerts). Her sign-in keeps working
/// until the new one is approved.
/// </param>
/// <param name="UsesBuiltInClientId">
/// The Client ID she connects with is Stream Studio's own (<see cref="TwitchClientId.BuiltIn"/>), not an app she registered
/// herself. Only ever true when a build has one.
/// </param>
public sealed record TwitchAccountStatus(
    ChannelConnection Connection,
    string? Login = null,
    bool HasClientId = false,
    string? UserCode = null,
    string? ActivateUri = null,
    DateTimeOffset? CodeExpiresAt = null,
    TwitchConnectProblem Problem = TwitchConnectProblem.None,
    bool Approving = false,
    bool UsesBuiltInClientId = false);
