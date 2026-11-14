namespace StreamStudio.Core.Recording;

public static class ClipPhrase
{
    public static bool Matches(string? text, float confidence) =>
        float.IsFinite(confidence) && confidence >= .7f
        && string.Equals(text?.Trim(), "clip that", StringComparison.OrdinalIgnoreCase);
}
