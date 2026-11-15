using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Recording;

internal sealed partial class RecordingStorage
{
    internal const long LowDiskBytes = 10L * 1024 * 1024 * 1024;
    internal const string MarkerSuffix = ".streamstudio-recording";
    private const string MarkerContents = "Stream Studio completed recording v1";
    private readonly ILogger _logger;
    private readonly Func<string, FileAttributes> _attributes;
    private readonly Action? _afterAgeCleanup;

    internal RecordingStorage(
        ILogger logger,
        Func<string, FileAttributes>? attributes = null,
        Action? afterAgeCleanup = null)
    {
        _logger = logger;
        _attributes = attributes ?? File.GetAttributes;
        _afterAgeCleanup = afterAgeCleanup;
    }

    internal string? MarkCompleted(string recordingDirectory, string filePath)
    {
        try
        {
            var root = Path.GetFullPath(recordingDirectory);
            if (!Directory.Exists(root)
                || HasReparsePoint(root)
                || !IsSafeManagedPath(root, filePath, activeFile: null))
                return "Stream Studio could not mark the finished recording for automatic cleanup. The recording is kept.";
            File.WriteAllText(filePath + MarkerSuffix, MarkerContents);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogWarning(ex, "Could not mark completed stream recording for cleanup");
            return "Stream Studio could not mark the finished recording for automatic cleanup. The recording is kept.";
        }
    }

    internal RecordingCleanupResult Cleanup(
        string recordingDirectory,
        string? activeFile,
        StreamRecordingSettings settings,
        DateTimeOffset now,
        IEnumerable<string>? candidates = null)
    {
        if (!settings.AutoCleanup)
            return new(0, 0, null);
        if (settings.CleanupAgeDays is < StreamRecordingSettings.MinCleanupAgeDays or > StreamRecordingSettings.MaxCleanupAgeDays
            || settings.MaxStorageGb is < StreamRecordingSettings.MinMaxStorageGb or > StreamRecordingSettings.MaxMaxStorageGb)
            return new(0, 0, "Automatic cleanup did not run because its age or storage limit is invalid. Check Recording settings.");

        var deleted = 0;
        long deletedBytes = 0;
        try
        {
            var root = Path.GetFullPath(recordingDirectory);
            if (!Directory.Exists(root))
                return new(0, 0, null);
            if (HasReparsePoint(root))
                return new(0, 0, "Automatic cleanup did not run because the recordings folder or one of its parent folders points to another location.");

            var active = SafeFullPath(activeFile);
            if (!string.IsNullOrWhiteSpace(activeFile)
                && (active is null || !string.Equals(Path.GetDirectoryName(active), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)))
                return new(0, 0, "Automatic cleanup did not run because the active recording path was not safe. Nothing was removed.");
            var files = (candidates ?? Directory.EnumerateFiles(root, "*.mp4", SearchOption.TopDirectoryOnly))
                .Where(path => IsManagedCompletedRecording(root, path, active))
                .Select(path => new FileInfo(path))
                .OrderBy(file => file.LastWriteTimeUtc)
                .ToList();

            var failures = new List<string>();
            var cutoff = now.UtcDateTime.AddDays(-settings.CleanupAgeDays);
            foreach (var file in files.Where(file => file.LastWriteTimeUtc < cutoff).ToArray())
                Delete(file, files, ref deleted, ref deletedBytes, failures);
            _afterAgeCleanup?.Invoke();

            var maxBytes = checked((long)settings.MaxStorageGb * 1024 * 1024 * 1024);
            var currentBytes = files.Sum(file => file.Length);
            foreach (var file in files.ToArray())
            {
                if (currentBytes <= maxBytes)
                    break;
                var length = file.Length;
                if (Delete(file, files, ref deleted, ref deletedBytes, failures))
                    currentBytes -= length;
            }

            var problem = failures.Count == 0
                ? null
                : $"Automatic cleanup had {failures.Count} file error(s). Check the recordings folder and free space; files it could not remove were kept.";
            return new(deleted, deletedBytes, problem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or OverflowException)
        {
            _logger.LogWarning(ex, "Could not clean up completed stream recordings");
            var problem = deleted == 0
                ? "Automatic cleanup could not check your recordings. Nothing was removed; check the recordings folder and free space."
                : $"Automatic cleanup removed {deleted} recording(s), then could not finish checking the rest. Check the recordings folder and free space.";
            return new(deleted, deletedBytes, problem);
        }
    }

    internal string? CheckFreeSpace(string recordingDirectory)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(recordingDirectory));
            if (string.IsNullOrEmpty(root))
                throw new IOException("The recordings folder has no drive.");
            var available = new DriveInfo(root).AvailableFreeSpace;
            return available < LowDiskBytes
                ? $"Your recordings drive has only {FormatGb(available)} GB free. Your stream will keep running, but this recording may stop when the drive is full."
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogWarning(ex, "Could not check free space for stream recordings");
            return "Stream Studio could not check free space for recordings. Your stream will keep running; check the recordings drive in Windows.";
        }
    }

    internal bool IsManagedCompletedRecording(string root, string path, string? activeFile)
    {
        if (!IsSafeManagedPath(root, path, activeFile))
            return false;
        var marker = Path.GetFullPath(path) + MarkerSuffix;
        FileAttributes markerAttributes;
        try { markerAttributes = _attributes(marker); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        return (markerAttributes & FileAttributes.ReparsePoint) == 0
            && string.Equals(File.ReadAllText(marker), MarkerContents, StringComparison.Ordinal);
    }

    private bool IsSafeManagedPath(string root, string path, string? activeFile)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(path);
        return string.Equals(Path.GetDirectoryName(fullPath), fullRoot, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fullPath, activeFile, StringComparison.OrdinalIgnoreCase)
            && ManagedRecordingName().IsMatch(Path.GetFileName(fullPath))
            && !HasReparsePoint(fullPath);
    }

    private bool HasReparsePoint(string path)
    {
        var current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            if ((_attributes(current) & FileAttributes.ReparsePoint) != 0)
                return true;
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current));
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = parent;
        }
        return false;
    }

    private bool Delete(FileInfo file, List<FileInfo> files, ref int deleted, ref long deletedBytes, List<string> failures)
    {
        try
        {
            var length = file.Length;
            file.Delete();
            try { File.Delete(file.FullName + MarkerSuffix); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not remove cleanup marker for {Recording}", file.Name);
                failures.Add(file.Name);
            }
            files.Remove(file);
            deleted++;
            deletedBytes += length;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not remove completed recording {Recording}", file.Name);
            failures.Add(file.Name);
            return false;
        }
    }

    private static string? SafeFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try { return Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
    }

    private static string FormatGb(long bytes) =>
        (bytes / 1024d / 1024d / 1024d).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);

    [GeneratedRegex(@"^Stream-\d{4}-\d{2}-\d{2}-\d{6}-[0-9a-f]{32}\.mp4$", RegexOptions.CultureInvariant)]
    private static partial Regex ManagedRecordingName();
}

internal sealed record RecordingCleanupResult(int DeletedCount, long DeletedBytes, string? Problem);
