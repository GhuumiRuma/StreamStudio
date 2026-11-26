using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using StreamStudio.Core.Security;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Logging;

/// <summary>A problem report kept on this PC.</summary>
public sealed record CrashReportInfo(string Path, DateTimeOffset At, long Bytes);

/// <summary>What to do with problem reports. Nothing is ever sent anywhere: reports stay in the logs folder.</summary>
public sealed record CrashReportOptions(bool Keep = true, int KeepDays = 14, int KeepFiles = 20)
{
    public static CrashReportOptions Default { get; } = new();
}

public interface ICrashReportWriter
{
    /// <summary>Saves a masked report about <paramref name="exception"/> in the logs folder. Null when reports are off or the file could not be written.</summary>
    string? Write(string source, Exception? exception);

    /// <summary>Remembers one line about this PC or the app (a version, the engine mode) for later reports. Values are masked when written.</summary>
    void SetContext(string name, string value);

    /// <summary>The folder the reports are kept in.</summary>
    string Directory { get; }

    IReadOnlyList<CrashReportInfo> List();

    /// <summary>The newest report, or null.</summary>
    CrashReportInfo? Latest();

    /// <summary>Deletes reports older than the limits.</summary>
    void Prune();

    /// <summary>Deletes every report. Returns how many were deleted.</summary>
    int DeleteAll();
}

/// <summary>
/// Writes <c>logs\crashes\crash-yyyyMMdd-HHmmss.txt</c>: the masked exception, the last log lines and a few facts about
/// the app. It only uses plain files, so it also works while the app is starting or going down.
/// </summary>
public sealed class CrashReportWriter : ICrashReportWriter
{
    public const string FolderName = "crashes";

    /// <summary>The source of a report about the app itself failing. These are never rate-limited.</summary>
    public const string FatalSource = "fatal";

    /// <summary>Least time between reports that are not fatal, so an error repeating in a loop writes one file, not thousands.</summary>
    public static readonly TimeSpan QuietGap = TimeSpan.FromSeconds(30);
    private const int LogLines = 200;
    private const int MaxFrames = 60;
    private readonly string _directory;
    private ISecretMasker _masker;
    private ILogHistory? _history;
    private readonly TimeProvider _time;
    private Func<CrashReportOptions> _options;
    private readonly ConcurrentDictionary<string, string> _context = new(StringComparer.Ordinal);
    private readonly long _startedAt;
    private int _writing;
    private long _lastQuietWrite;

    internal CrashReportWriter(AppPaths paths, ISecretMasker masker, ILogHistory? history, TimeProvider time, Func<CrashReportOptions>? options = null)
    {
        _directory = System.IO.Path.Combine(paths.LogsDir, FolderName);
        _masker = masker;
        _history = history;
        _time = time;
        _options = options ?? (() => CrashReportOptions.Default);
        _startedAt = time.GetTimestamp();
    }

    /// <summary>A writer that needs nothing else to be running, for start-up and the last moments of a crash.</summary>
    public static CrashReportWriter CreateStandalone(AppPaths paths) =>
        new(paths, new SecretMasker(), null, TimeProvider.System);

    public string Directory
    {
        get
        {
            // Created on ask so Open folder works before the first report exists.
            try
            {
                System.IO.Directory.CreateDirectory(_directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing to open then; the caller copes.
            }

            return _directory;
        }
    }

    public void SetContext(string name, string value) => _context[name] = value;

    /// <summary>Once the app is running: reports then include the recent log lines and follow the saved settings.</summary>
    public void Attach(ISecretMasker masker, ILogHistory history, Func<CrashReportOptions> options)
    {
        _masker = masker;
        _history = history;
        _options = options;
    }

    public string? Write(string source, Exception? exception)
    {
        // A report written while another is being written (a crash inside the handler) is skipped, never repeated.
        if (Interlocked.Exchange(ref _writing, 1) == 1)
        {
            return null;
        }

        try
        {
            var options = _options();
            if (!options.Keep)
            {
                return null;
            }

            if (source != FatalSource)
            {
                var last = Interlocked.Read(ref _lastQuietWrite);
                if (last != 0 && _time.GetElapsedTime(last) < QuietGap)
                {
                    return null;
                }

                Interlocked.Exchange(ref _lastQuietWrite, _time.GetTimestamp());
            }

            System.IO.Directory.CreateDirectory(_directory);
            var now = _time.GetLocalNow();
            var path = NextPath(now);
            File.WriteAllText(path, Build(source, exception, now), new UTF8Encoding(false));
            Prune();
            return path;
        }
        catch (Exception ex)
        {
            // Writing a report must never be the thing that crashes the app.
            Debug.WriteLine(ex.Message);
            return null;
        }
        finally
        {
            Volatile.Write(ref _writing, 0);
        }
    }

    public IReadOnlyList<CrashReportInfo> List()
    {
        try
        {
            if (!System.IO.Directory.Exists(_directory))
            {
                return [];
            }

            return [.. new DirectoryInfo(_directory).EnumerateFiles("crash-*.txt")
                .OrderByDescending(static f => f.LastWriteTimeUtc)
                .Select(static f => new CrashReportInfo(f.FullName, new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero), f.Length))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public CrashReportInfo? Latest() => List().FirstOrDefault();

    public void Prune()
    {
        var options = _options();
        var cutoff = _time.GetUtcNow().AddDays(-Math.Max(1, options.KeepDays));
        var files = List();
        for (var i = 0; i < files.Count; i++)
        {
            if (i < Math.Max(1, options.KeepFiles) && files[i].At >= cutoff)
            {
                continue;
            }

            try { File.Delete(files[i].Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.Message); }
        }
    }

    public int DeleteAll()
    {
        var deleted = 0;
        foreach (var report in List())
        {
            try
            {
                File.Delete(report.Path);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.Message); }
        }

        return deleted;
    }

    private string NextPath(DateTimeOffset now)
    {
        var stamp = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = System.IO.Path.Combine(_directory, $"crash-{stamp}.txt");
        for (var i = 2; File.Exists(path); i++)
        {
            path = System.IO.Path.Combine(_directory, $"crash-{stamp}-{i}.txt");
        }

        return path;
    }

    private string Build(string source, Exception? exception, DateTimeOffset now)
    {
        var text = new StringBuilder();
        text.AppendLine("Stream Studio problem report");
        text.AppendLine("This file stays on this PC. Nothing was sent anywhere.");
        text.AppendLine();
        text.AppendLine($"When: {now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}");
        text.AppendLine($"What stopped: {source}");
        text.AppendLine($"App: {AppVersion()}");
        text.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}");
        text.AppendLine($"Windows: {RuntimeInformation.OSDescription}");
        text.AppendLine($"Running for: {_time.GetElapsedTime(_startedAt).TotalMinutes.ToString("0", CultureInfo.InvariantCulture)} minutes");
        foreach (var (name, value) in _context.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            text.AppendLine($"{name}: {value}");
        }

        text.AppendLine();
        text.AppendLine("What went wrong:");
        AppendException(text, exception);
        text.AppendLine();
        text.AppendLine($"The last {LogLines} log lines:");
        if (_history is not null)
        {
            foreach (var line in _history.Recent(LogLines))
            {
                text.AppendLine(line);
            }
        }

        return _masker.Mask(text.ToString());
    }

    private static void AppendException(StringBuilder text, Exception? exception)
    {
        if (exception is null)
        {
            text.AppendLine("(no details)");
            return;
        }

        var depth = 0;
        for (var current = exception; current is not null && depth < 8; current = current.InnerException, depth++)
        {
            text.AppendLine($"{(depth == 0 ? "" : "Caused by: ")}{current.GetType().FullName}: {current.Message}");
            var frames = (current.StackTrace ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(MaxFrames);
            foreach (var frame in frames)
            {
                text.AppendLine(frame.TrimEnd('\r'));
            }
        }
    }

    private static string AppVersion() =>
        typeof(CrashReportWriter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
}
