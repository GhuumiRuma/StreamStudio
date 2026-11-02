using System.Net;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Platforms.Twitch;

/// <summary>Where Twitch's API is, and the limits on talking to it.</summary>
internal sealed class TwitchApiOptions
{
    /// <summary>Points a test copy of the app at a stand-in Twitch API on this PC (see <see cref="ForEnvironment"/>).</summary>
    internal const string TestEndpointVariable = "STREAMSTUDIO_TEST_TWITCH_API_URL";

    /// <summary>Twitch's sign-in server (device code, tokens, validate, revoke).</summary>
    public Uri IdBase { get; set; } = new("https://id.twitch.tv/");

    /// <summary>Twitch's API server (Helix: streams and channels).</summary>
    public Uri ApiBase { get; set; } = new("https://api.twitch.tv/");

    /// <summary>The longest any one request may take, connecting included.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The biggest answer read from Twitch. Its answers here are a few hundred bytes.</summary>
    public int MaxResponseBytes { get; set; } = 64 * 1024;

    /// <summary>
    /// Twitch's servers, except in a test copy of the app (one with its own data root), where
    /// <see cref="TestEndpointVariable"/> can name an http:// stand-in at a loopback address that answers for both, so
    /// end-to-end tests never reach Twitch. Anything else in it is ignored.
    /// </summary>
    internal static TwitchApiOptions ForEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var options = new TwitchApiOptions();
        if (!string.IsNullOrWhiteSpace(environment(AppPaths.DataRootVariable))
            && Uri.TryCreate(environment(TestEndpointVariable), UriKind.Absolute, out var endpoint)
            && endpoint.Scheme == Uri.UriSchemeHttp
            && string.IsNullOrEmpty(endpoint.UserInfo)
            && IPAddress.TryParse(endpoint.Host, out var address)
            && IPAddress.IsLoopback(address))
        {
            var root = new Uri(endpoint.GetLeftPart(UriPartial.Authority) + "/");
            options.IdBase = root;
            options.ApiBase = root;
        }

        return options;
    }
}
