using StreamStudio.Core.Tests.Engine;
using Microsoft.Extensions.Time.Testing;
using StreamStudio.Core.Logging;

namespace StreamStudio.Core.Tests.Logging;

public sealed class ScriptProblemLogTests
{
    [Fact]
    public void KeepsOnlyTheFileNamePositionAndAShortMessageWithoutLinks()
    {
        var logger = new CaptureLogger();
        var log = new ScriptProblemLog(logger);

        var ok = log.TryLog("""{"kind":"error","message":"Failed to load https://example.test/a?token=abc123 now","file":"https://example.test/js/app.js?key=secret#x","line":12,"column":3}""");

        Assert.True(ok);
        var text = logger.AllText;
        Assert.Contains("app.js", text, StringComparison.Ordinal);
        Assert.DoesNotContain("example.test", text, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    [Fact]
    public void CutsALongMessage()
    {
        var logger = new CaptureLogger();
        var log = new ScriptProblemLog(logger);

        log.TryLog("{\"kind\":\"error\",\"message\":\"" + new string('x', 5000) + "\",\"file\":\"a.js\"}");

        Assert.True(logger.AllText.Length < 600);
    }

    [Fact]
    public void RefusesWhatIsNotAReport()
    {
        var log = new ScriptProblemLog(new CaptureLogger());

        Assert.False(log.TryLog("not json"));
        Assert.False(log.TryLog("[1,2]"));
    }

    [Fact]
    public void CapsAPageThatRepeatsAProblemInALoop()
    {
        var time = new FakeTimeProvider();
        var log = new ScriptProblemLog(new CaptureLogger(), time);
        var logged = 0;

        for (var i = 0; i < ScriptProblemLog.MaxPerMinute + 10; i++)
        {
            if (log.TryLog("{\"kind\":\"error\",\"message\":\"m\",\"file\":\"a.js\"}")) logged++;
        }

        Assert.Equal(ScriptProblemLog.MaxPerMinute, logged);
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.True(log.TryLog("{\"kind\":\"error\",\"message\":\"m\",\"file\":\"a.js\"}"));
    }
}
