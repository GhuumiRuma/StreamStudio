using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>The permissions to ask Twitch for besides the stream title's: the ones her alerts need (0.12.0).</summary>
public interface ITwitchScopeNeeds
{
    IReadOnlyList<string> Needed { get; }
}

/// <summary>
/// Her Twitch sign-in for the viewer count and stream title (0.11.0), and alerts (0.12.0), with Stream Studio's own
/// Client ID (or the Client ID of an app she registered herself) and Twitch's Device Code Grant Flow: no client secret,
/// no web server, no port. Nothing is sent to Twitch until she connects, and nothing after she disconnects.
/// </summary>
public interface ITwitchAccount
{
    TwitchAccountStatus Status { get; }

    /// <summary>The permissions she approved, once Twitch has said (null until then, and while she isn't connected).</summary>
    IReadOnlySet<string>? Scopes { get; }

    /// <summary>Raised on any thread when <see cref="Status"/> or <see cref="Scopes"/> changes.</summary>
    event EventHandler? Changed;

    /// <summary>
    /// Starts connecting with this Client ID (or the saved one, then Stream Studio's own, when it's blank): Twitch gives a
    /// code, she approves it in her browser, and the app checks every few seconds until she has. Starting again starts
    /// over. While she's connected, it connects again with the Client ID she's connected with to approve the permissions
    /// her alerts need; her sign-in keeps working until the new one is approved.
    /// </summary>
    void StartConnect(string? clientId = null);

    /// <summary>Stops waiting for her to approve the code.</summary>
    void CancelConnect();

    /// <summary>
    /// Deletes her sign-in here, then takes it back on Twitch's side (the last request sent). The Client ID stays saved.
    /// True when Twitch confirmed it, or it was already gone.
    /// </summary>
    Task<bool> DisconnectAsync(CancellationToken cancellationToken = default);
}
