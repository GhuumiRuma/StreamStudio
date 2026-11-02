using StreamStudio.Core.Engine.Import;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Presentation.Engine;

/// <summary>Cheap, read-only checks for first-run import offers. It only checks whether expected folders/files exist.</summary>
public sealed record WelcomeImportSources(bool Obs, bool Streamlabs)
{
    public static WelcomeImportSources None { get; } = new(false, false);
    public bool Any => Obs || Streamlabs;
}

public static class WelcomeImportDetector
{
    public static WelcomeImportSources Detect(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        var appData = environment("APPDATA");
        if (string.IsNullOrWhiteSpace(appData))
        {
            appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        }

        return new WelcomeImportSources(HasObsScenes(environment, appData), HasStreamlabsScenes(environment, appData));
    }

    private static bool HasObsScenes(Func<string, string?> environment, string? appData)
    {
        var root = environment(ObsImportLocator.ConfigDirVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            if (!string.IsNullOrWhiteSpace(environment(AppPaths.DataRootVariable)) || string.IsNullOrWhiteSpace(appData))
            {
                return false;
            }

            root = Path.Combine(appData, "obs-studio");
        }

        var scenes = Path.Combine(root, "basic", "scenes");
        return Directory.Exists(scenes) && Directory.EnumerateFiles(scenes, "*.json").Any();
    }

    private static bool HasStreamlabsScenes(Func<string, string?> environment, string? appData)
    {
        var root = environment("STREAMSTUDIO_SLOBS_CONFIG_DIR");
        var folder = !string.IsNullOrWhiteSpace(root)
            ? Path.Combine(root, "SceneCollections")
            : !string.IsNullOrWhiteSpace(environment(AppPaths.DataRootVariable)) || string.IsNullOrWhiteSpace(appData)
                ? null
                : Path.Combine(appData, "slobs-client", "SceneCollections");

        return folder is not null
            && File.Exists(Path.Combine(folder, "manifest.json"))
            && Directory.EnumerateFiles(folder, "*.json").Any(path => !string.Equals(Path.GetFileName(path), "manifest.json", StringComparison.OrdinalIgnoreCase));
    }
}
