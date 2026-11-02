using StreamStudio.Engine.Hosting;

namespace StreamStudio.Engine.Tests;

public sealed class EngineArgumentsTests
{
    [Fact]
    public void TryParse_accepts_required_engine_arguments()
    {
        var ok = EngineArguments.TryParse([
            "--ss-pipe=pipe-name",
            "--ss-parent=123",
            "--ss-data=C:\\Data",
            "--ss-logs=C:\\Logs",
            "--ss-verbose",
        ], out var args, out var error);

        Assert.True(ok, error);
        Assert.Equal("pipe-name", args.PipeName);
        Assert.Equal(123, args.ParentProcessId);
        Assert.Equal("C:\\Data", args.DataDirectory);
        Assert.Equal("C:\\Logs", args.LogsDirectory);
        Assert.True(args.Verbose);
    }

    [Fact]
    public void TryParse_trims_quotes_around_values()
    {
        var ok = EngineArguments.TryParse([
            "--ss-pipe=\"pipe-name\"",
            "--ss-parent=123",
            "--ss-data=\"C:\\Data With Spaces\"",
            "--ss-logs=\"C:\\Logs With Spaces\"",
        ], out var args, out var error);

        Assert.True(ok, error);
        Assert.Equal("pipe-name", args.PipeName);
        Assert.Equal("C:\\Data With Spaces", args.DataDirectory);
        Assert.Equal("C:\\Logs With Spaces", args.LogsDirectory);
    }

    [Fact]
    public void TryParse_accepts_spike_without_pipe_or_parent_when_data_and_logs_are_present()
    {
        var ok = EngineArguments.TryParse([
            "--ss-spike=C:\\probe.json",
            "--ss-data=C:\\Data",
            "--ss-logs=C:\\Logs",
        ], out var args, out var error);

        Assert.True(ok, error);
        Assert.Equal("C:\\probe.json", args.SpikeConfigFile);
    }

    [Fact]
    public void TryParse_accepts_test_window_without_data_or_logs()
    {
        var ok = EngineArguments.TryParse([
            "--ss-testwindow=Capture Me",
            "--ss-testwindow-at=-10,20",
        ], out var args, out var error);

        Assert.True(ok, error);
        Assert.Equal("Capture Me", args.TestWindowTitle);
        Assert.Equal((-10, 20), args.TestWindowAt);
    }

    [Theory]
    [InlineData("--ss-parent=0", "process id")]
    [InlineData("--ss-parent=abc", "process id")]
    [InlineData("--ss-testwindow-at=1", "point")]
    [InlineData("--ss-testwindow-at=1,two", "point")]
    [InlineData("--unknown", "Unknown")]
    public void TryParse_rejects_bad_switches(string argument, string message)
    {
        var ok = EngineArguments.TryParse([
            "--ss-pipe=pipe",
            "--ss-parent=123",
            "--ss-data=C:\\Data",
            "--ss-logs=C:\\Logs",
            argument,
        ], out _, out var error);

        Assert.False(ok);
        Assert.Contains(message, error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(new[] { "--ss-pipe=pipe", "--ss-parent=123" }, "--ss-data")]
    [InlineData(new[] { "--ss-data=C:\\Data", "--ss-logs=C:\\Logs", "--ss-parent=123" }, "--ss-pipe")]
    [InlineData(new[] { "--ss-data=C:\\Data", "--ss-logs=C:\\Logs", "--ss-pipe=pipe" }, "--ss-parent")]
    public void TryParse_requires_engine_argument_combinations(string[] arguments, string message)
    {
        var ok = EngineArguments.TryParse(arguments, out _, out var error);

        Assert.False(ok);
        Assert.Contains(message, error, StringComparison.Ordinal);
    }
}
