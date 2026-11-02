using StreamStudio.Engine.Contracts.Secrets;

namespace StreamStudio.Engine.Contracts.Sources;

/// <summary>Web pages in her scenes that TikTok's own picture treats differently from the normal picture.</summary>
public static class WebPageSources
{
    /// <summary>True for Stream Studio's own overlay page on this PC (http://127.0.0.1:port/overlay), whatever its token.</summary>
    public static bool IsOverlayPage(string? url, bool isLocalFile, int port) =>
        !isLocalFile && port > 0 && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Port == port
        && string.Equals(uri.AbsolutePath.TrimEnd('/'), "/overlay", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for a chat box page from another site (a Streamlabs chat box), which stays off TikTok's picture.</summary>
    public static bool IsChatBoxPage(string? url, bool isLocalFile) => !isLocalFile && WebAddressSecrets.IsStreamlabsChatBox(url);
}
