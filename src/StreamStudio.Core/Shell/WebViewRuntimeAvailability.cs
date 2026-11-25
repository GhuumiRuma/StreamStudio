namespace StreamStudio.Core.Shell;

public static class WebViewRuntimeAvailability
{
    public static bool IsAvailable(Func<string?> getVersionString)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(getVersionString());
        }
        catch
        {
            return false;
        }
    }
}
