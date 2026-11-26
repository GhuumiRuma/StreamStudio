using Microsoft.Extensions.Logging;
using StreamStudio.Core.Common;
using StreamStudio.Core.Tests.Engine;

namespace StreamStudio.Core.Tests.Common;

public sealed class SafeEventsTests
{
    private event EventHandler? Changed;

    private event EventHandler<string>? Named;

    [Fact]
    public void Raise_writes_a_listener_that_throws_to_the_log_and_skips_the_ones_after_it()
    {
        var log = new CaptureLogger();
        var heard = new List<string>();
        Changed += (sender, _) => heard.Add(sender == this ? "first" : "wrong sender");
        Changed += (_, _) => throw new InvalidOperationException("The page broke.");
        Changed += (_, _) => heard.Add("after");

        SafeEvents.Raise(Changed, this, log, LogLevel.Debug, "Something that shows this couldn't update.");

        Assert.Equal(["first"], heard);
        var line = Assert.Single(log.Messages);
        Assert.StartsWith("Debug: Something that shows this couldn't update.", line, StringComparison.Ordinal);
        Assert.Contains("The page broke.", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Raise_passes_the_event_data_and_gives_a_failure_to_the_callback()
    {
        var log = new CaptureLogger();
        Named += (_, name) => throw new InvalidOperationException(name);

        SafeEvents.Raise(Named, this, "camera", log, LogLevel.Warning, "A listener failed.");
        var failures = new List<Exception>();
        Changed += (_, _) => throw new InvalidOperationException("The page broke.");
        SafeEvents.Raise(Changed, this, failures.Add);

        Assert.StartsWith("Warning: A listener failed.", Assert.Single(log.Messages), StringComparison.Ordinal);
        Assert.Contains("camera", log.AllText, StringComparison.Ordinal);
        Assert.Equal("The page broke.", Assert.Single(failures).Message);
    }

    [Fact]
    public void RaiseEach_calls_every_listener_and_reports_each_one_that_throws()
    {
        var failures = new List<string>();
        var heard = new List<string>();
        Changed += (_, _) => throw new InvalidOperationException("one");
        Changed += (_, _) => heard.Add("between");
        Changed += (_, _) => throw new InvalidOperationException("two");

        SafeEvents.RaiseEach(Changed, this, ex => failures.Add(ex.Message));

        Assert.Equal(["between"], heard);
        Assert.Equal(["one", "two"], failures);
    }

    [Fact]
    public void Nothing_happens_without_listeners()
    {
        var log = new CaptureLogger();

        SafeEvents.Raise(Changed, this, log, LogLevel.Debug, "Never written.");
        SafeEvents.Raise(Named, this, "x", log, LogLevel.Debug, "Never written.");
        SafeEvents.Raise(Changed, this, _ => Assert.Fail("No listener can fail."));
        SafeEvents.RaiseEach(Changed, this, _ => Assert.Fail("No listener can fail."));

        Assert.Empty(log.Messages);
    }
}
