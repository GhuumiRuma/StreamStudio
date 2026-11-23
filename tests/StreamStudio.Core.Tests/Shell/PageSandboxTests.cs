using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

public sealed class PageSandboxTests
{
    [Fact]
    public void TheHeaderIsOneSandboxPolicyThatLeavesOutEveryWayToOpenAWindowOrLeaveThePage()
    {
        var tokens = PageSandbox.HeaderValue.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("sandbox", tokens[0]);
        Assert.Equal(["allow-forms", "allow-same-origin", "allow-scripts"], tokens.Skip(1).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(';', PageSandbox.HeaderValue);
        Assert.DoesNotContain(',', PageSandbox.HeaderValue);
        Assert.True(PageSandbox.BlocksNewWindows(PageSandbox.HeaderValue));
    }

    [Theory]
    [InlineData("sandbox")]
    [InlineData("sandbox allow-scripts allow-same-origin allow-forms")]
    [InlineData("SANDBOX Allow-Scripts")]
    [InlineData("default-src 'self'; sandbox allow-forms; img-src *")]
    [InlineData("  sandbox\tallow-modals  ")]
    [InlineData("sandbox allow-popups-to-escape-sandbox")]
    [InlineData("script-src 'none', sandbox allow-scripts")]
    [InlineData("sandbox allow-popups, sandbox allow-scripts")]
    public void BlocksNewWindowsWhenTheSandboxDoesNotAllowPopups(string policy) => Assert.True(PageSandbox.BlocksNewWindows(policy));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("default-src 'self'")]
    [InlineData("sandboxed allow-scripts")]
    [InlineData("script-src 'self' sandbox")]
    [InlineData("sandbox allow-scripts allow-popups")]
    [InlineData("sandbox ALLOW-POPUPS")]
    [InlineData("img-src *; sandbox allow-popups allow-forms; font-src *")]
    public void DoesNotBlockNewWindowsWithoutASandboxOrWhenItAllowsPopups(string? policy) => Assert.False(PageSandbox.BlocksNewWindows(policy));
}
