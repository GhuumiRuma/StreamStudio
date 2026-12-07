using System.Globalization;
using StreamStudio.StorageBuddy.Core;

namespace StreamStudio.StorageBuddy.App;

public static class FormatHelpers
{
    public static string FormatSize(long? bytes)
    {
        if (bytes is null) return "-";
        var value = (double)bytes.Value;
        string suffix;
        if (value >= 1024L * 1024 * 1024)
        {
            value /= 1024L * 1024 * 1024;
            suffix = "GB";
        }
        else if (value >= 1024L * 1024)
        {
            value /= 1024L * 1024;
            suffix = "MB";
        }
        else if (value >= 1024)
        {
            value /= 1024;
            suffix = "KB";
        }
        else
        {
            return $"{value:N0} B";
        }

        return $"{value:0.##} {suffix}";
    }

    public static string FormatModified(DateTimeOffset? value) =>
        value is null
            ? "-"
            : value.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    public static string Kind(StorageEntry entry)
    {
        if (entry.IsFolder) return "Folder";
        return entry.Name.Contains('.', StringComparison.Ordinal)
            ? entry.Name[(entry.Name.LastIndexOf('.') + 1)..].ToUpperInvariant() + " file"
            : "File";
    }

    public static string CurrentFolder(string prefix) =>
        BlobPath.NormalizePrefix(prefix) is { Length: > 0 } clean ? BlobPath.Leaf(clean) : "All files";
}
