using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Engine.Import;

/// <summary>Her OBS scene collection and profile, as read from OBS's settings folder.</summary>
/// <param name="CollectionPath">The file the scenes came from (the collection, or OBS's own backup of it).</param>
/// <param name="BasicIni">The profile's basic.ini (picture size, frame rate, quality), or null when there's no profile.</param>
/// <param name="StreamEncoder">The profile's streamEncoder.json (Advanced output's bitrate), or null.</param>
internal sealed record ObsImportFiles(
    string ConfigRoot,
    string CollectionPath,
    string CollectionName,
    JsonObject Collection,
    IniDocument? BasicIni,
    JsonObject? StreamEncoder);

internal sealed record ObsImportCollectionInfo(string Path, string Name, DateTimeOffset Modified, bool IsDefault);

/// <summary>
/// Finds and reads her OBS scenes. Every file is opened for reading only, sharing it with OBS, so OBS can keep
/// running and nothing of hers ever changes.
/// </summary>
internal static class ObsImportLocator
{
    /// <summary>Points the import at another OBS settings folder (for testing with made-up scenes).</summary>
    public const string ConfigDirVariable = "STREAMSTUDIO_OBS_CONFIG_DIR";

    /// <summary>
    /// OBS's settings folder: <see cref="ConfigDirVariable"/> when set (and nothing else), else the one of the OBS
    /// Stream Studio uses, else %APPDATA%\obs-studio. With <see cref="AppPaths.DataRootVariable"/> set (a test copy of
    /// Stream Studio), only a portable OBS's folder or <see cref="ConfigDirVariable"/> is used, never the real one.
    /// </summary>
    public static string? FindConfigRoot(IObsProcess? process, Func<string, string?> environment, string appDataFolder)
    {
        if (environment(ConfigDirVariable) is { } custom && !string.IsNullOrWhiteSpace(custom))
        {
            return Directory.Exists(custom) ? custom : null;
        }

        string? found = null;
        try
        {
            found = process?.FindConfigFolder();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            found = null;
        }

        if (!string.IsNullOrWhiteSpace(found) && Directory.Exists(found))
        {
            return found;
        }

        if (!string.IsNullOrWhiteSpace(environment(AppPaths.DataRootVariable)) || string.IsNullOrWhiteSpace(appDataFolder))
        {
            return null;
        }

        var standard = Path.Combine(appDataFolder, "obs-studio");
        return Directory.Exists(standard) ? standard : null;
    }

    /// <summary>
    /// Reads the scene collection OBS opens when it starts (user.ini, then global.ini), falling back to OBS's own
    /// backup of it and then to the newest collection. Null when there are no readable scenes.
    /// </summary>
    public static ObsImportFiles? Read(string configRoot)
    {
        var scenesFolder = Path.Combine(configRoot, "basic", "scenes");
        if (!Directory.Exists(scenesFolder))
        {
            return null;
        }

        var candidates = new List<string>();
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ActiveCollectionFile(configRoot) is { } file)
        {
            var path = Path.Combine(scenesFolder, file + ".json");
            candidates.Add(path);
            candidates.Add(path + ".bak");
            active.Add(path);
            active.Add(path + ".bak");
        }

        candidates.AddRange(Directory.EnumerateFiles(scenesFolder, "*.json")
            .Where(p => string.Equals(Path.GetExtension(p), ".json", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc));

        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ReadCollectionWithRetry(path) is not { } collection)
            {
                continue;
            }

            var (basic, streamEncoder) = ReadProfile(configRoot);
            var name = NameOf(collection, active.Contains(path) ? configRoot : null, path);
            return new ObsImportFiles(configRoot, path, name, collection, basic, streamEncoder);
        }

        return null;
    }

    /// <summary>Lists OBS scene collections she can choose from, with the active collection first when known.</summary>
    public static IReadOnlyList<ObsImportCollectionInfo> ListCollections(string configRoot)
    {
        var scenesFolder = Path.Combine(configRoot, "basic", "scenes");
        if (!Directory.Exists(scenesFolder))
        {
            return [];
        }

        var active = ActiveCollectionFile(configRoot) is { } file ? Path.Combine(scenesFolder, file + ".json") : null;
        return Directory.EnumerateFiles(scenesFolder, "*.json")
            .Where(path => string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            .Select(path =>
            {
                var collection = ReadCollectionWithRetry(path);
                var activeMatch = string.Equals(path, active, StringComparison.OrdinalIgnoreCase);
                return collection is null
                    ? null
                    : new ObsImportCollectionInfo(path, NameOf(collection, activeMatch ? configRoot : null, path), File.GetLastWriteTimeUtc(path), activeMatch);
            })
            .OfType<ObsImportCollectionInfo>()
            .OrderByDescending(c => c.IsDefault)
            .ThenByDescending(c => c.Modified)
            .ToList();
    }

    /// <summary>Reads a specific OBS collection path, opening it read-only and shared with OBS.</summary>
    public static ObsImportFiles? Read(string configRoot, string collectionPath)
    {
        var fullPath = Path.GetFullPath(collectionPath);
        var scenesFolder = Path.GetFullPath(Path.Combine(configRoot, "basic", "scenes"));
        if (!fullPath.StartsWith(scenesFolder, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
        {
            return null;
        }

        if (ReadCollectionWithRetry(fullPath) is not { } collection)
        {
            return null;
        }

        var (basic, streamEncoder) = ReadProfile(configRoot);
        var activePath = ActiveCollectionFile(configRoot) is { } active ? Path.Combine(scenesFolder, active + ".json") : null;
        var name = NameOf(collection, string.Equals(activePath, fullPath, StringComparison.OrdinalIgnoreCase) ? configRoot : null, fullPath);
        return new ObsImportFiles(configRoot, fullPath, name, collection, basic, streamEncoder);
    }

    /// <summary>The file name (without .json) of the collection OBS opens when it starts, or null.</summary>
    internal static string? ActiveCollectionFile(string configRoot) =>
        ReadBasic(configRoot, "SceneCollectionFile") is { } file && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 ? file : null;

    /// <summary>A [Basic] value from user.ini (OBS 31 and later) or global.ini (older OBS), trimmed, or null.</summary>
    private static string? ReadBasic(string configRoot, string key)
    {
        foreach (var name in new[] { "user.ini", "global.ini" })
        {
            var path = Path.Combine(configRoot, name);
            try
            {
                if (File.Exists(path) && IniDocument.Load(path).Get("Basic", key) is { } value && !string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Try the next file.
            }
        }

        return null;
    }

    private static JsonObject? ReadCollection(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonNode.Parse(stream) is JsonObject collection && collection["sources"] is JsonArray ? collection : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static JsonObject? ReadCollectionWithRetry(string path)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (ReadCollection(path) is { } collection)
            {
                return collection;
            }

            Thread.Sleep(50);
        }

        return null;
    }

    private static (IniDocument? Basic, JsonObject? StreamEncoder) ReadProfile(string configRoot)
    {
        try
        {
            if (ObsProfileFiles.FindActive(configRoot) is not { } profile)
            {
                return (null, null);
            }

            return (IniDocument.Load(profile.BasicIni), ObsProfileFiles.ReadJsonObject(profile.StreamEncoderJson));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, null);
        }
    }

    /// <param name="activeConfigRoot">OBS's settings folder when this is the collection OBS opens (so its name in the INI applies), else null.</param>
    private static string NameOf(JsonObject collection, string? activeConfigRoot, string path)
    {
        if (collection["name"] is JsonValue value && value.TryGetValue(out string? name) && !string.IsNullOrWhiteSpace(name))
        {
            return name.Trim();
        }

        if (activeConfigRoot is not null && ReadBasic(activeConfigRoot, "SceneCollection") is { } fromIni)
        {
            return fromIni;
        }

        var fileName = Path.GetFileName(path);
        return fileName[..fileName.IndexOf(".json", StringComparison.OrdinalIgnoreCase)];
    }
}
