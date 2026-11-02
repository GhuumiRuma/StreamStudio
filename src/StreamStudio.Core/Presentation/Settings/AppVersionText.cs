namespace StreamStudio.Core.Presentation.Settings;

public static class AppVersionText
{
    /// <summary>Turns an informational version such as "0.1.0+2c588a79…" into "0.1.0 (2c588a7)".</summary>
    public static string Short(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return "unknown";
        }

        var text = informationalVersion.Trim();
        var plus = text.IndexOf('+', StringComparison.Ordinal);
        if (plus < 0)
        {
            return text;
        }

        var version = text[..plus];
        var build = text[(plus + 1)..];
        if (build.Length == 0)
        {
            return version;
        }

        return $"{version} ({(build.Length > 7 ? build[..7] : build)})";
    }
}
