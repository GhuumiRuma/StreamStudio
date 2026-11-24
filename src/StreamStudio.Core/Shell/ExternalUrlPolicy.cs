namespace StreamStudio.Core.Shell;

public static class ExternalUrlPolicy
{
    public static Uri? ParseAllowed(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        return uri.Scheme is "http" or "https" or "mailto" ? uri : null;
    }
}
