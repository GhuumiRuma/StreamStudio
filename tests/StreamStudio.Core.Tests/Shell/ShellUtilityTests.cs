using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

public sealed class ShellUtilityTests
{
    [Fact]
    public void SingleInstanceNamesAreStableCaseInsensitiveAndRootSpecific()
    {
        var a = SingleInstanceNames.ForRoamingRoot("C:\\Data\\StreamStudio");
        var b = SingleInstanceNames.ForRoamingRoot("c:\\data\\streamstudio\\");
        var c = SingleInstanceNames.ForRoamingRoot("C:\\Data\\Other");
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.StartsWith("Local\\StreamStudio-", a);
        Assert.EndsWith("-show", SingleInstanceNames.ShowEventForMutex(a));
    }

    [Fact]
    public void WindowPlacementCentersOffScreenWindows()
    {
        var placement = WindowPlacementMath.Clamp(new WindowPlacement { Left = -5000, Top = -5000, Width = 1000, Height = 700, Maximized = true }, [new ScreenBounds(0, 0, 1920, 1080)]);
        Assert.Equal(460, placement.Left);
        Assert.Equal(190, placement.Top);
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void WindowPlacementKeepsVisibleWindowAndMaximizedState()
    {
        var placement = WindowPlacementMath.Clamp(new WindowPlacement { Left = 2000, Top = 100, Width = 1000, Height = 700, Maximized = true }, [new ScreenBounds(0, 0, 1920, 1080), new ScreenBounds(1920, 0, 1920, 1080)]);
        Assert.Equal(2000, placement.Left);
        Assert.True(placement.Maximized);
    }

    [Fact]
    public void RunKeyCommandQuotesAndUsesMinimized()
    {
        Assert.Equal("\"C:\\Program Files\\Stream Studio\\StreamStudio.exe\" --minimized", RunKeyCommand.Format("C:\\Program Files\\Stream Studio\\StreamStudio.exe"));
    }

    [Theory]
    [InlineData("Stream Studio.exe")]
    [InlineData("StreamStudio.exe")]
    public void RunKeyCommandFindsVelopackStub(string stubName)
    {
        var dir = Path.Combine(Environment.CurrentDirectory, "shell-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "current"));
        var stub = Path.Combine(dir, stubName);
        File.WriteAllText(stub, "stub");
        try
        {
            Assert.Equal(stub, RunKeyCommand.ResolveLaunchExe(Path.Combine(dir, "current", "StreamStudio.exe")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RunKeyCommandKeepsProcessPathWithoutVelopackLayout()
    {
        var dir = Path.Combine(Environment.CurrentDirectory, "shell-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "current"));
        try
        {
            var exe = Path.Combine(dir, "current", "StreamStudio.exe");
            Assert.Equal(exe, RunKeyCommand.ResolveLaunchExe(exe));
            var portable = Path.Combine(dir, "StreamStudio.exe");
            Assert.Equal(portable, RunKeyCommand.ResolveLaunchExe(portable));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void InstallRootIsTheParentOfCurrent()
    {
        Assert.Equal("C:\\Users\\a\\AppData\\Local\\StreamStudio", RunKeyCommand.InstallRootFor("C:\\Users\\a\\AppData\\Local\\StreamStudio\\current\\StreamStudio.exe"));
        Assert.Null(RunKeyCommand.InstallRootFor("C:\\Portable\\StreamStudio.exe"));
    }

    [Theory]
    [InlineData("\"C:\\Users\\a\\AppData\\Local\\StreamStudio\\Stream Studio.exe\" --minimized", true)]
    [InlineData("\"C:\\Users\\a\\AppData\\Local\\StreamStudio\\current\\StreamStudio.exe\" --minimized", true)]
    [InlineData("C:\\Users\\a\\AppData\\Local\\StreamStudio\\current\\StreamStudio.exe --minimized", true)]
    [InlineData("\"c:\\users\\a\\appdata\\local\\streamstudio\\stream studio.exe\"", true)]
    [InlineData("\"C:\\Portable\\StreamStudio.exe\" --minimized", false)]
    [InlineData("\"C:\\Users\\a\\AppData\\Local\\StreamStudioOld\\StreamStudio.exe\" --minimized", false)]
    [InlineData("\"C:\\Users\\a\\AppData\\Local\\StreamStudio", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void RunKeyCommandPointsIntoOnlyMatchesTheInstallFolder(string? command, bool expected)
    {
        Assert.Equal(expected, RunKeyCommand.PointsInto(command, "C:\\Users\\a\\AppData\\Local\\StreamStudio\\"));
    }

    [Fact]
    public void WebViewRuntimeDecisionTreatsVersionAsAvailableAndErrorsAsMissing()
    {
        Assert.True(WebViewRuntimeAvailability.IsAvailable(() => "120.0.0.0"));
        Assert.False(WebViewRuntimeAvailability.IsAvailable(() => ""));
        Assert.False(WebViewRuntimeAvailability.IsAvailable(() => throw new InvalidOperationException("missing")));
    }

    [Fact]
    public void WebViewDevToolsPortIsLimitedToTestCopies()
    {
        Assert.DoesNotContain("--remote-debugging-port", WebViewBrowserArguments.Build(false, "9222"));
        Assert.Contains("--remote-debugging-port=9222", WebViewBrowserArguments.Build(true, "9222"));
        Assert.DoesNotContain("--remote-debugging-port", WebViewBrowserArguments.Build(true, "1024"));
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("http://example.com", true)]
    [InlineData("mailto:hello@example.com", true)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("ms-settings:privacy", false)]
    [InlineData("not a URL", false)]
    public void ExternalUrlsUseTheShellAllowlist(string url, bool allowed)
    {
        Assert.Equal(allowed, ExternalUrlPolicy.ParseAllowed(url) is not null);
    }
}
