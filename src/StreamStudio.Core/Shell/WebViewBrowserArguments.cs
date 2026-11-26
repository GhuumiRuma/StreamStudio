namespace StreamStudio.Core.Shell;

public static class WebViewBrowserArguments
{
    public static string Build(bool isTestCopy, string? devToolsPort)
    {
        var args = "--autoplay-policy=no-user-gesture-required";
        if (!isTestCopy) return args;

        if (int.TryParse(devToolsPort, out var port) && port is > 1024 and < 65536)
            args += $" --remote-debugging-port={port}";
        return args + " --disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows";
    }
}
