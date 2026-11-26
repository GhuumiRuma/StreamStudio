using System.Globalization;
using System.Text;

namespace StreamStudio.Engine.Runtime;

internal enum EngineLogLevel
{
    Debug,
    Info,
    Warning,
    Error,
    Critical,
}

/// <summary>
/// The engine's log file (<c>engine-YYYYMMDD.log</c> in Stream Studio's log folder), written the same way as the
/// app's own logs: one masked line per entry, a new file each day or every 10 MB, files kept for up to 30 days (the app trims them to the number of days chosen in Settings). libobs
/// writes here too. Thread-safe and never throws: logging must not be able to take the engine down.
/// </summary>
internal sealed class EngineLog : IDisposable
{
    internal const string FilePrefix = "engine";
    internal const long MaxFileBytes = 10L * 1024 * 1024;
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private static EngineLog s_current = new(null, verbose: false);

    private readonly object _gate = new();
    private readonly string? _directory;
    private StreamWriter? _writer;
    private DateOnly _day;
    private long _bytes;
    private bool _disposed;

    private EngineLog(string? directory, bool verbose)
    {
        _directory = directory;
        Verbose = verbose;
    }

    /// <summary>The process-wide log (native callbacks have no other way to reach it). Writes nowhere until <see cref="Open"/>.</summary>
    public static EngineLog Current => Volatile.Read(ref s_current);

    public LogMasker Masker { get; } = new();

    /// <summary>When false, libobs debug lines are dropped.</summary>
    public bool Verbose { get; }

    public string? CurrentFile { get; private set; }

    public event Action<EngineLogLevel, string, string>? EntryWritten;

    public static EngineLog Open(string directory, bool verbose)
    {
        var log = new EngineLog(directory, verbose);
        try
        {
            Directory.CreateDirectory(directory);
            DeleteOldFiles(directory, DateTime.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        Volatile.Write(ref s_current, log);
        return log;
    }

    public void Debug(string category, string message) => Write(EngineLogLevel.Debug, category, message);

    public void Info(string category, string message) => Write(EngineLogLevel.Info, category, message);

    public void Warn(string category, string message) => Write(EngineLogLevel.Warning, category, message);

    public void Error(string category, string message) => Write(EngineLogLevel.Error, category, message);

    public void Error(string category, string message, Exception exception) => Write(EngineLogLevel.Error, category, $"{message} {exception}");

    public void Write(EngineLogLevel level, string category, string message)
    {
        if (_directory is null)
        {
            return;
        }

        try
        {
            var now = DateTime.Now;
            var text = Masker.Mask(message).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Replace("\n", "\n    ", StringComparison.Ordinal);
            var line = string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss.fff} {LevelText(level)} {category}: {text}");
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                var writer = GetWriter(now);
                if (writer is null)
                {
                    return;
                }

                writer.WriteLine(line);
                _bytes += Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
                EntryWritten?.Invoke(level, category, text);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
        }
    }

    public void Flush()
    {
        lock (_gate)
        {
            try
            {
                _writer?.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            try
            {
                _writer?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }

            _writer = null;
        }
    }

    internal static string LevelText(EngineLogLevel level) => level switch
    {
        EngineLogLevel.Debug => "DBG",
        EngineLogLevel.Info => "INF",
        EngineLogLevel.Warning => "WRN",
        EngineLogLevel.Error => "ERR",
        _ => "CRT",
    };

    /// <summary>Picks today's file, or the first numbered continuation still under the size limit.</summary>
    internal static string GetLogFile(string directory, DateTime now)
    {
        var stem = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"{FilePrefix}-{now:yyyyMMdd}"));
        var candidate = stem + ".log";
        for (var n = 1; File.Exists(candidate) && new FileInfo(candidate).Length >= MaxFileBytes; n++)
        {
            candidate = string.Create(CultureInfo.InvariantCulture, $"{stem}-{n}.log");
        }

        return candidate;
    }

    internal static void DeleteOldFiles(string directory, DateTime now)
    {
        foreach (var file in Directory.EnumerateFiles(directory, FilePrefix + "-*.log"))
        {
            try
            {
                if (now - File.GetLastWriteTime(file) > Retention)
                {
                    File.Delete(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private StreamWriter? GetWriter(DateTime now)
    {
        var day = DateOnly.FromDateTime(now);
        if (_writer is not null && day == _day && _bytes < MaxFileBytes)
        {
            return _writer;
        }

        _writer?.Dispose();
        _writer = null;
        var file = GetLogFile(_directory!, now);
        var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)) { AutoFlush = true };
        _day = day;
        _bytes = stream.Length;
        CurrentFile = file;
        return _writer;
    }
}
