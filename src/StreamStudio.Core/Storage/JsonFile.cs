using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StreamStudio.Core;

namespace StreamStudio.Core.Storage;

internal sealed record JsonLoadResult<T>(T Value, string? Warning);

internal static class JsonFile
{
    public static JsonLoadResult<T> Load<T>(string path, Func<T> createDefault, int currentSchemaVersion, string friendlyName, ILogger logger)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            return new JsonLoadResult<T>(createDefault(), null);
        }

        var primary = TryRead<T>(path, currentSchemaVersion, out var newerWarning, out var ioFailure);
        if (primary is not null)
        {
            return new JsonLoadResult<T>(primary, newerWarning);
        }

        if (ioFailure)
        {
            logger.LogWarning("Could not read {FriendlyName} after retrying.", friendlyName);
            return new JsonLoadResult<T>(createDefault(), $"Stream Studio couldn't read your {friendlyName} file, so it started with defaults. Please try again in a moment.");
        }

        var timestamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var corruptPath = path + ".corrupt-" + timestamp;
        TryMoveAside(path, corruptPath, logger);

        var backupPath = path + ".bak";
        if (File.Exists(backupPath))
        {
            var backup = TryRead<T>(backupPath, currentSchemaVersion, out var backupNewerWarning, out _);
            if (backup is not null)
            {
                var warning = $"Your {friendlyName} file was damaged, so Stream Studio restored the last good copy.";
                if (backupNewerWarning is not null)
                {
                    warning += " " + backupNewerWarning;
                }

                return new JsonLoadResult<T>(backup, warning);
            }
        }

        return new JsonLoadResult<T>(createDefault(), $"Your {friendlyName} file was damaged, so Stream Studio started with default settings. The damaged file was kept as {Path.GetFileName(corruptPath)}.");
    }

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        var bak = path + ".bak";

        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, StudioJson.File);
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
        {
            File.Replace(tmp, path, bak, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tmp, path, overwrite: true);
        }
    }

    private static T? TryRead<T>(string path, int currentSchemaVersion, out string? newerWarning, out bool ioFailure)
    {
        newerWarning = null;
        ioFailure = false;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllBytes(path));
                if (document.RootElement.TryGetProperty("schemaVersion", out var schemaElement) &&
                    schemaElement.TryGetInt32(out var schemaVersion) &&
                    schemaVersion > currentSchemaVersion)
                {
                    newerWarning = "These settings were saved by a newer version of Stream Studio. Some newer options may not be available here.";
                }

                return document.RootElement.Deserialize<T>(StudioJson.File);
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(200);
            }
            catch (IOException)
            {
                ioFailure = true;
                return default;
            }
            catch (UnauthorizedAccessException) when (attempt < 4)
            {
                Thread.Sleep(200);
            }
            catch (UnauthorizedAccessException)
            {
                ioFailure = true;
                return default;
            }
            catch (JsonException)
            {
                return default;
            }
            catch (NotSupportedException)
            {
                return default;
            }
        }

        ioFailure = true;
        return default;
    }

    private static void TryMoveAside(string source, string target, ILogger logger)
    {
        try
        {
            if (File.Exists(target))
            {
                File.Delete(target);
            }

            File.Move(source, target);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not move a damaged JSON file aside.");
        }
    }
}
