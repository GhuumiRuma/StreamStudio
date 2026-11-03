using System.Security.Cryptography;

namespace StreamStudio.Core.Recording;

/// <summary>
/// What My recordings writes to its list on the drive. Nothing in it is trusted when it is read back: every id, name,
/// date and number is checked before it is used.
/// </summary>
internal sealed class RecordingIndexFile
{
    public int SchemaVersion { get; set; } = RecordingFiles.IndexVersion;

    public List<RecordingIndexEntry?>? Recordings { get; set; } = [];
}

internal sealed class RecordingIndexEntry
{
    public string? Id { get; set; }

    public string? Name { get; set; }

    public string? SavedAt { get; set; }

    public string? Format { get; set; }

    public string? Source { get; set; }

    public string? Hash { get; set; }

    public int? DurationMs { get; set; }
}

/// <summary>
/// The rules for the files My recordings keeps. A kept sound is always called "&lt;its id&gt;.&lt;wav, mp3 or ogg&gt;" and
/// lives directly in the recordings folder, so nothing she names a sound, and nothing in the list on the drive, can
/// point anywhere else.
/// </summary>
internal static class RecordingFiles
{
    public const int IndexVersion = 1;
    public const int IdLength = 32;

    private const int DiskFullHResult = unchecked((int)0x80070070);
    private const int HandleDiskFullHResult = unchecked((int)0x80070027);
    private const int MaxDurationMs = 24 * 60 * 60 * 1000;

    public static readonly string[] Formats = ["wav", "mp3", "ogg"];

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>32 lowercase letters and digits, as <see cref="NewId"/> makes them, and nothing else.</summary>
    public static bool IsValidId(string? id)
    {
        if (id is null || id.Length != IdLength)
        {
            return false;
        }

        foreach (var character in id)
        {
            if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>"wav" when none is given (the first version only kept WAV files), a known format in lowercase, or null for anything else.</summary>
    public static string? NormalizeFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return "wav";
        }

        var lower = format.Trim().ToLowerInvariant();
        return Array.IndexOf(Formats, lower) >= 0 ? lower : null;
    }

    public static bool IsKnownFormat(string? format) => format is not null && Array.IndexOf(Formats, format) >= 0;

    /// <summary>Where a kept sound is, or null unless the id and format are ones Stream Studio makes and the path is inside <paramref name="directory"/>.</summary>
    public static string? MasterPath(string directory, string? id, string? format) =>
        IsValidId(id) && IsKnownFormat(format) ? Inside(directory, id + "." + format) : null;

    /// <summary>Where a sound is while it is being copied in, or null unless the id is one Stream Studio makes.</summary>
    public static string? TempPath(string directory, string? id) =>
        IsValidId(id) ? Inside(directory, id + ".tmp") : null;

    public static bool IsValidHash(string? hash)
    {
        if (hash is null || hash.Length != 64)
        {
            return false;
        }

        foreach (var character in hash)
        {
            if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }

    public static int? SaneDuration(int? durationMs)
    {
        if (durationMs is { } milliseconds && milliseconds >= 0 && milliseconds <= MaxDurationMs)
        {
            return milliseconds;
        }

        return null;
    }

    /// <summary>The size of a file that is really there and not a link, or false.</summary>
    public static bool TryStat(string path, out long bytes)
    {
        bytes = 0;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null)
            {
                return false;
            }

            bytes = info.Length;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Copies a stream into a new file, on the drive for good, and works out its SHA-256 on the way.</summary>
    public static (string Hash, long Bytes) CopyAndHash(Stream source, string destination)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[80 * 1024];
        long total = 0;
        using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.WriteThrough))
        {
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                target.Write(buffer, 0, read);
                total += read;
            }

            target.Flush(flushToDisk: true);
        }

        return (Convert.ToHexStringLower(hash.GetHashAndReset()), total);
    }

    public static string HashOf(string path)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Convert.ToHexStringLower(SHA256.HashData(source));
    }

    public static void TryDelete(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static bool IsDiskFull(Exception ex) =>
        ex is IOException && (ex.HResult == DiskFullHResult || ex.HResult == HandleDiskFullHResult);

    public static RecordingProblem ProblemFor(Exception ex) =>
        IsDiskFull(ex) ? RecordingProblem.DiskFull : RecordingProblem.CouldNotAccess;

    /// <summary>What kind of thing went wrong, with nothing in it that could name a sound or a folder. This is all that is ever logged about an exception.</summary>
    public static string Describe(Exception ex) => $"{ex.GetType().Name} 0x{ex.HResult:X8}";

    private static string? Inside(string directory, string fileName)
    {
        var root = Path.GetFullPath(directory);
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(prefix, fileName));
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
