using StreamStudio.Core.Presentation.Settings;

namespace StreamStudio.Core.Tests.Presentation.Settings;

public sealed class AppVersionTextTests
{
    [Theory]
    [InlineData("0.1.0+2c588a79a9ba03ecd283b5510792093effa352ea", "0.1.0 (2c588a7)")]
    [InlineData("1.2.3-beta.1+abc", "1.2.3-beta.1 (abc)")]
    [InlineData("0.1.0", "0.1.0")]
    [InlineData("0.1.0+", "0.1.0")]
    [InlineData("  0.1.0+2c588a79  ", "0.1.0 (2c588a7)")]
    [InlineData(null, "unknown")]
    [InlineData("", "unknown")]
    public void ShortVersionKeepsTheVersionAndAShortCommit(string? informational, string expected)
    {
        Assert.Equal(expected, AppVersionText.Short(informational));
    }
}
