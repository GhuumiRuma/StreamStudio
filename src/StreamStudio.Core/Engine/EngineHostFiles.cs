namespace StreamStudio.Core.Engine;

/// <summary>Where to start the engine host from.</summary>
internal sealed record EngineLaunchTarget(string ExecutablePath, string WorkingDirectory);

/// <summary>Puts the engine host program where it can run (next to obs.dll in the downloaded OBS runtime).</summary>
internal interface IEngineHostFiles
{
    /// <exception cref="EngineUnavailableException">Files are missing or couldn't be copied; the message says what to do.</exception>
    EngineLaunchTarget Prepare(string runtimeDirectory);
}

/// <summary>
/// StreamStudio.Engine.exe ships in the app's <c>engine\</c> folder, but libobs finds its plugins and data relative
/// to the program that loads it, so the engine runs from the OBS runtime's <c>bin\64bit</c> folder. This copies the
/// engine's own files there when they changed, and removes ones an older Stream Studio copied that this one doesn't
/// ship any more. The OBS files themselves are never touched.
/// </summary>
internal sealed class EngineHostFiles(string sourceDirectory) : IEngineHostFiles
{
    public const string ExecutableName = "StreamStudio.Engine.exe";
    public const string ManifestName = "streamstudio-engine.files";
    private const string FilePattern = "StreamStudio.Engine*";
    private const string OldSuffix = ".old-";

    // The engine's other files, which aren't named after it. The published engine has them inside its one file; a plain
    // build of it (the tests' copy) has them beside it, and they go along. Only these names and the engine's own are
    // ever removed again.
    private static readonly string[] ExtraFiles =
    [
        "System.Security.Cryptography.ProtectedData.dll",
        "System.Numerics.Tensors.dll",
        "Microsoft.ML.OnnxRuntime.dll",
        "onnxruntime.dll",
        "onnxruntime_providers_shared.dll",
    ];

    public static EngineHostFiles ForApp() => new(Path.Combine(AppContext.BaseDirectory, "engine"));

    public string SourceDirectory { get; } = sourceDirectory;

    public EngineLaunchTarget Prepare(string runtimeDirectory)
    {
        var bin = Path.Combine(runtimeDirectory, "bin", "64bit");
        if (!File.Exists(Path.Combine(bin, "obs.dll")))
        {
            throw new EngineUnavailableException("The video engine's files are missing. Open Setup and download the video engine again.") { Permanent = true };
        }

        if (!File.Exists(Path.Combine(SourceDirectory, ExecutableName)))
        {
            throw new EngineUnavailableException("Part of Stream Studio is missing (StreamStudio.Engine.exe). Reinstall Stream Studio to fix it.") { Permanent = true };
        }

        try
        {
            DeleteLeftovers(bin);
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in Directory.EnumerateFiles(SourceDirectory, FilePattern, SearchOption.TopDirectoryOnly))
            {
                CopyHostFile(source, bin, names);
            }

            foreach (var extra in ExtraFiles)
            {
                var source = Path.Combine(SourceDirectory, extra);
                if (File.Exists(source))
                {
                    CopyHostFile(source, bin, names);
                }
            }

            var manifest = Path.Combine(bin, ManifestName);
            var previous = ReadManifest(manifest);
            foreach (var stale in previous.Where(n => !names.Contains(n)))
            {
                TryDelete(Path.Combine(bin, stale));
            }

            if (!previous.SetEquals(names))
            {
                File.WriteAllLines(manifest, names);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EngineUnavailableException("Stream Studio couldn't set up the video engine's files. Restarting Stream Studio usually fixes this.", ex);
        }

        return new EngineLaunchTarget(Path.Combine(bin, ExecutableName), bin);
    }

    private static void CopyHostFile(string source, string bin, SortedSet<string> names)
    {
        var name = Path.GetFileName(source);
        if (name.Contains(OldSuffix, StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        names.Add(name);
        var target = Path.Combine(bin, name);
        if (!IsSameFile(source, target))
        {
            Replace(source, target);
        }
    }

    private static bool IsSameFile(string source, string target)
    {
        var a = new FileInfo(source);
        var b = new FileInfo(target);
        return b.Exists && a.Length == b.Length && a.LastWriteTimeUtc == b.LastWriteTimeUtc;
    }

    private static void Replace(string source, string target)
    {
        var temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.Copy(source, temp, overwrite: true);
            File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(source));
            try
            {
                File.Move(temp, target, overwrite: true);
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && File.Exists(target))
            {
                // A program that's running can't be replaced, but it can be renamed out of the way.
                File.Move(target, target + OldSuffix + Guid.NewGuid().ToString("N")[..8]);
                File.Move(temp, target);
            }
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static HashSet<string> ReadManifest(string path)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            return names;
        }

        foreach (var line in File.ReadAllLines(path))
        {
            var name = line.Trim();

            // Only plain names of the engine's own files: never a path, never an OBS file.
            if (name.Length > 0 && name == Path.GetFileName(name) && IsOurs(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static bool IsOurs(string name) =>
        name.StartsWith("StreamStudio.Engine", StringComparison.OrdinalIgnoreCase)
        || ExtraFiles.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static void DeleteLeftovers(string bin)
    {
        var candidates = Directory.EnumerateFiles(bin, FilePattern, SearchOption.TopDirectoryOnly)
            .Concat(ExtraFiles.SelectMany(extra => Directory.EnumerateFiles(bin, extra + ".*", SearchOption.TopDirectoryOnly)));
        foreach (var file in candidates)
        {
            var name = Path.GetFileName(file);
            if (name.Contains(OldSuffix, StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(file);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still in use (an old engine that hasn't exited yet); the next start tries again.
        }
    }
}
