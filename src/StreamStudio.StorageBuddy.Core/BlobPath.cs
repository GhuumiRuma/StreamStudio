namespace StreamStudio.StorageBuddy.Core;

public static class BlobPath
{
    public const string FolderMarkerName = ".storagebuddy-folder";

    public static string NormalizePrefix(string? prefix)
    {
        var path = prefix?.Trim('/') ?? "";
        if (path.Length == 0) return "";

        foreach (var segment in path.Split('/'))
        {
            ValidateRemoteSegment(segment);
        }

        return path;
    }

    public static string Combine(string? prefix, string name)
    {
        ValidateName(name);
        var cleanPrefix = NormalizePrefix(prefix);
        return cleanPrefix.Length == 0 ? name : $"{cleanPrefix}/{name}";
    }

    public static string PrefixOf(string path) =>
        NormalizePrefix(path) is { Length: > 0 } clean ? clean + "/" : "";

    public static string Parent(string path)
    {
        var clean = NormalizePrefix(path);
        var slash = clean.LastIndexOf('/');
        return slash < 0 ? "" : clean[..slash];
    }

    public static string Leaf(string path)
    {
        var clean = NormalizePrefix(path);
        var slash = clean.LastIndexOf('/');
        return slash < 0 ? clean : clean[(slash + 1)..];
    }

    public static bool IsFolderMarker(string path) =>
        string.Equals(Leaf(path), FolderMarkerName, StringComparison.Ordinal);

    public static IReadOnlyList<string> Parents(string path)
    {
        var clean = NormalizePrefix(path);
        if (clean.Length == 0) return [];

        var result = new List<string>();
        var slash = clean.IndexOf('/');
        while (slash >= 0)
        {
            result.Add(clean[..slash]);
            slash = clean.IndexOf('/', slash + 1);
        }

        result.Add(clean);
        return result;
    }

    public static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)
            || !string.Equals(name, name.Trim(), StringComparison.Ordinal)
            || name is "." or ".."
            || string.Equals(name, FolderMarkerName, StringComparison.Ordinal)
            || name.IndexOfAny(['/', '\\']) >= 0
            || name.Any(char.IsControl)
            || name.Length > 255)
            throw new StorageBuddyException(StorageProblem.Invalid, "Use a name with 1-255 characters and no slashes.");
    }

    private static void ValidateRemoteSegment(string segment)
    {
        if (segment.Length == 0 || segment is "." or ".." || segment.Any(char.IsControl))
            throw new StorageBuddyException(StorageProblem.Invalid, "That folder path isn't valid.");
    }
}
