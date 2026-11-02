namespace StreamStudio.IntegrationTests;

public class ScaffoldTests
{
    [Fact]
    public void IntegrationTestsAreOptIn()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("STREAMSTUDIO_INTEGRATION") == "1", "Set STREAMSTUDIO_INTEGRATION=1 to run end-to-end tests.");
    }
}
