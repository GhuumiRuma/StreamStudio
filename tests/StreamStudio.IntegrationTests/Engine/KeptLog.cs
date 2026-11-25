using Microsoft.Extensions.Logging;
using StreamStudio.Core.History;

namespace StreamStudio.IntegrationTests.Engine;

/// <summary>Keeps warnings and errors (with their exceptions) so a failed undo step can say why.</summary>
internal sealed class KeptLog<T> : ILogger<T>
{
    private readonly List<string> _lines = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        var line = $"{logLevel}: {formatter(state, exception)}";
        if (exception is not null) line += Environment.NewLine + exception;
        lock (_lines) _lines.Add(line);
    }

    public string Describe(string step, HistoryResult result)
    {
        string[] kept;
        lock (_lines) kept = [.. _lines];
        return $"{step}: Done={result.Done} Failed={result.Failed} AlreadyDone={result.AlreadyDone} Blocked={result.Blocked} " +
               $"Description={result.Description} Notes={result.NoteText} StoppedAt={result.StoppedAt}" +
               (kept.Length == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, kept));
    }
}
