using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Logging;

public interface ILogFlushService
{
    /// <summary>Waits until every line logged before this call is in the log file. False if that took longer than <paramref name="timeout"/>.</summary>
    Task<bool> FlushAsync(TimeSpan timeout);
}

/// <summary>Sets how many days of log files are kept.</summary>
public interface ILogRetention
{
    void Apply(int keepDays);

    /// <summary>Whether debug lines are written too (the Settings switch Write extra detail); information and above always are.</summary>
    bool Detailed { get; set; }
}

internal sealed class MaskedFileLoggerProvider : ILoggerProvider, ISupportExternalScope, ILogFlushService, ILogRetention
{
    private const long MaxBytes = 10L * 1024 * 1024;
    private const int MaxLinesPerFlush = 256;
    private const int WriterBufferChars = 16 * 1024;
    private readonly ISecretMasker _masker;
    private readonly LogHistory _history;
    private readonly Channel<LogEntry> _channel;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _writer;
    private readonly object _enqueueGate = new();
    private volatile bool _detailed;
    private long _enqueued;
    private long _written;
    private IExternalScopeProvider _scopeProvider = new LoggerExternalScopeProvider();
    private readonly string _logsDir;
    /// <summary>The longest Settings choice: nothing younger is deleted at start, before the chosen number of days is known.</summary>
    public const int DefaultKeepDays = 30;

    public MaskedFileLoggerProvider(ISecretMasker masker, AppPaths paths, ILogHistory history)
    {
        _masker = masker;
        _history = (LogHistory)history;
        Directory.CreateDirectory(paths.LogsDir);
        _logsDir = paths.LogsDir;
        DeleteOldLogs(paths.LogsDir, DefaultKeepDays);
        _channel = Channel.CreateBounded<LogEntry>(
            new BoundedChannelOptions(4096)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest,
            },
            dropped => MarkWritten(dropped.Sequence));
        _writer = Task.Run(() => WriteLoopAsync(paths.LogsDir, _stop.Token));
    }

    public bool Detailed
    {
        get => _detailed;
        set => _detailed = value;
    }

    /// <summary>Deletes the app's and the engine's log files older than <paramref name="keepDays"/> days (Settings → Problems and logs).</summary>
    public void Apply(int keepDays) => DeleteOldLogs(_logsDir, Math.Max(1, keepDays));

    public ILogger CreateLogger(string categoryName) => new MaskedFileLogger(categoryName, this);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopeProvider = scopeProvider;

    public async Task<bool> FlushAsync(TimeSpan timeout)
    {
        long target;
        lock (_enqueueGate)
        {
            target = _enqueued;
        }

        var deadline = TimeProvider.System.GetTimestamp() + (long)(timeout.TotalSeconds * TimeProvider.System.TimestampFrequency);
        while (Volatile.Read(ref _written) < target)
        {
            if (_writer.IsCompleted || TimeProvider.System.GetTimestamp() >= deadline)
            {
                return false;
            }

            await Task.Delay(10).ConfigureAwait(false);
        }

        return true;
    }

    private int _disposed;

    public void Dispose()
    {
        // The container disposes one provider once per registration; only the first call may stop the writer.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        if (!_writer.Wait(TimeSpan.FromMilliseconds(500)))
        {
            _stop.Cancel();
        }

        try { _writer.Wait(TimeSpan.FromMilliseconds(500)); } catch (AggregateException) { }
        _stop.Dispose();
    }

    private void Enqueue(LogLevel level, string category, EventId eventId, string message, Exception? exception)
    {
        if (level == LogLevel.None)
        {
            return;
        }

        var timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        var id = eventId.Id == 0 ? "" : $"[{eventId.Id}]";
        var line = $"{timestamp} {Level(level)} {category}{id}: {_masker.Mask(message)}";
        if (exception is not null)
        {
            line += Environment.NewLine + _masker.Mask(exception.ToString());
        }

        _history.Add(line);
#if DEBUG
        System.Diagnostics.Debug.WriteLine(line);
#endif
        lock (_enqueueGate)
        {
            if (_channel.Writer.TryWrite(new LogEntry(_enqueued + 1, line)))
            {
                _enqueued++;
            }
        }
    }

    private void MarkWritten(long sequence)
    {
        var seen = Volatile.Read(ref _written);
        while (sequence > seen)
        {
            var previous = Interlocked.CompareExchange(ref _written, sequence, seen);
            if (previous == seen)
            {
                return;
            }

            seen = previous;
        }
    }

    private async Task WriteLoopAsync(string logDirectory, CancellationToken cancellationToken)
    {
        await using var file = new LogFile(logDirectory);
        try
        {
            var reader = _channel.Reader;
            while (await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                // Lines that arrive together are written together and flushed once, then count as written.
                var last = 0L;
                for (var count = 0; count < MaxLinesPerFlush && reader.TryRead(out var entry); count++)
                {
                    await file.WriteLineAsync(entry.Line, cancellationToken).ConfigureAwait(false);
                    last = entry.Sequence;
                }

                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                MarkWritten(last);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static string GetLogFile(string logDirectory, DateTime today)
    {
        var date = today.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var basePath = Path.Combine(logDirectory, $"streamstudio-{date}.log");
        if (!File.Exists(basePath) || new FileInfo(basePath).Length < MaxBytes)
        {
            return basePath;
        }

        for (var i = 1; ; i++)
        {
            var path = Path.Combine(logDirectory, $"streamstudio-{date}-{i}.log");
            if (!File.Exists(path) || new FileInfo(path).Length < MaxBytes)
            {
                return path;
            }
        }
    }

    private static void DeleteOldLogs(string logDirectory, int keepDays)
    {
        var cutoff = DateTimeOffset.Now.AddDays(-keepDays);
        foreach (var file in Directory.EnumerateFiles(logDirectory, "*.log").Where(f => Path.GetFileName(f).StartsWith("streamstudio-", StringComparison.Ordinal) || Path.GetFileName(f).StartsWith("engine-", StringComparison.Ordinal)))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff.UtcDateTime)
                {
                    File.Delete(file);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string Level(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "INF",
    };

    private readonly record struct LogEntry(long Sequence, string Line);

    /// <summary>
    /// Today's log file. It keeps count of its size instead of asking the disk before every line, and moves on to the
    /// next file (by the same rules as before) at midnight or once the file reaches <see cref="MaxBytes"/>.
    /// </summary>
    private sealed class LogFile(string directory) : IAsyncDisposable
    {
        private static readonly int NewLineBytes = Encoding.UTF8.GetByteCount(Environment.NewLine);
        private StreamWriter? _writer;
        private DateTime _date;
        private long _bytes;

        public async ValueTask WriteLineAsync(string line, CancellationToken cancellationToken)
        {
            var today = DateTime.Now.Date;
            if (_writer is null || today != _date || _bytes >= MaxBytes)
            {
                await OpenAsync(today).ConfigureAwait(false);
            }

            await _writer!.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            _bytes += Encoding.UTF8.GetByteCount(line) + NewLineBytes;
        }

        public async ValueTask FlushAsync(CancellationToken cancellationToken)
        {
            if (_writer is null)
            {
                return;
            }

            await _writer.FlushAsync(cancellationToken).ConfigureAwait(false);

            // The file's real size, including anything another copy of the app added.
            _bytes = _writer.BaseStream.Length;
        }

        public async ValueTask DisposeAsync()
        {
            if (_writer is not null)
            {
                await _writer.DisposeAsync().ConfigureAwait(false);
                _writer = null;
            }
        }

        private async ValueTask OpenAsync(DateTime today)
        {
            // Everything written so far is on disk first, so the sizes the choice is based on are right.
            await DisposeAsync().ConfigureAwait(false);
            var path = GetLogFile(directory, today);
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, bufferSize: 0);
            _writer = new StreamWriter(stream, Encoding.UTF8, WriterBufferChars);
            _date = today;
            _bytes = stream.Length;
        }
    }

    private sealed class MaskedFileLogger(string category, MaskedFileLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => provider._scopeProvider.Push(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && (logLevel >= LogLevel.Information || provider.Detailed);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            provider.Enqueue(logLevel, category, eventId, formatter(state, exception), exception);
        }
    }
}
