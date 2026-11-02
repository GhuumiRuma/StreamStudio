using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.GameCapture;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Runtime;

/// <summary>
/// What OBS 32.2.2's own win-capture start-up code (game-capture-file-init.c, update_hook_file) would do with the
/// hook folder it shares with OBS Studio and Streamlabs, C:\ProgramData\obs-studio-hook.
/// </summary>
internal enum SharedHookPlan
{
    /// <summary>Stream Studio's own files aren't ready (or a version can't be read), so the shared folder isn't touched or used.</summary>
    UseOwn,

    /// <summary>A shared file is missing, so win-capture copies the hook and its Vulkan file there.</summary>
    Copy,

    /// <summary>The shared hook is older than Stream Studio's, so win-capture updates it.</summary>
    Update,

    /// <summary>The shared hook is the same version, or newer with the same major version: left as it is, and used.</summary>
    Keep,

    /// <summary>The shared hook is from a newer major version: left as it is, and game capture uses Stream Studio's own copy.</summary>
    NewerMajor,

    /// <summary>
    /// The shared Vulkan file is missing next to a newer (or unreadable) shared hook, so win-capture would overwrite
    /// that hook with an older one. Never allowed.
    /// </summary>
    WouldReplace,
}

internal enum RegistryLookup
{
    Found,
    NotFound,
    OtherError,
}

/// <summary>The machine state win-capture's start-up code looks at. Everything here only reads.</summary>
internal interface IGameCaptureSystem
{
    /// <summary>C:\ProgramData, or empty when Windows can't say.</summary>
    string ProgramDataDirectory { get; }

    /// <summary>The process is in the Administrators group (OBS's has_elevation).</summary>
    bool IsElevated { get; }

    /// <summary>Looks for <paramref name="valueName"/> under SOFTWARE\Khronos\Vulkan\ImplicitLayers exactly the way OBS's get_reg does.</summary>
    RegistryLookup LookUpVulkanLayer(bool localMachine, int bits, string valueName);

    /// <summary>The version in the file's version resource, or null when it can't be read.</summary>
    Version? FileVersion(string path);

    bool FileExists(string path);
}

internal sealed unsafe class WindowsGameCaptureSystem : IGameCaptureSystem
{
    private const string ImplicitLayers = @"SOFTWARE\Khronos\Vulkan\ImplicitLayers";

    private bool? _elevated;

    // S-1-5-32-544: BUILTIN\Administrators.
    private static ReadOnlySpan<byte> AdministratorsSid => [1, 2, 0, 0, 0, 0, 0, 5, 0x20, 0, 0, 0, 0x20, 2, 0, 0];

    public string ProgramDataDirectory => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    public bool IsElevated => _elevated ??= CheckElevation();

    public RegistryLookup LookUpVulkanLayer(bool localMachine, int bits, string valueName)
    {
        nint key = 0;
        var view = bits == 64 ? Win32.KEY_WOW64_64KEY : Win32.KEY_WOW64_32KEY;
        var status = Win32.RegOpenKeyExW(localMachine ? Win32.HKEY_LOCAL_MACHINE : Win32.HKEY_CURRENT_USER, ImplicitLayers, 0, Win32.KEY_READ | view, &key);
        if (status == Win32.ERROR_SUCCESS)
        {
            // A DWORD-sized buffer, like OBS: a bigger value answers ERROR_MORE_DATA, which OBS counts as an error.
            uint value = 0;
            uint size = sizeof(uint);
            status = Win32.RegQueryValueExW(key, valueName, 0, null, (byte*)&value, &size);
            Win32.RegCloseKey(key);
        }

        return status switch
        {
            Win32.ERROR_SUCCESS => RegistryLookup.Found,
            Win32.ERROR_FILE_NOT_FOUND => RegistryLookup.NotFound,
            _ => RegistryLookup.OtherError,
        };
    }

    public Version? FileVersion(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);

            // A file without a version resource reads as 0.0.0.0; OBS's get_dll_ver can't read one either.
            return version == new Version(0, 0, 0, 0) ? null : version;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public bool FileExists(string path) => File.Exists(path);

    private static bool CheckElevation()
    {
        var member = 0;
        fixed (byte* sid = AdministratorsSid)
        {
            return Win32.CheckTokenMembership(0, sid, &member) && member != 0;
        }
    }
}

/// <summary>The guard's decision for one bitness of games.</summary>
/// <param name="FilesReady">The four pinned files are there and match.</param>
/// <param name="RegistryLeftAlone">OBS's code wouldn't change the Vulkan layer setting in the registry.</param>
/// <param name="VulkanLayerRegistered">The shared Vulkan layer is registered (by OBS Studio or Streamlabs), so Vulkan games can be captured.</param>
/// <param name="Armed">win-capture is allowed to use the shared folder (the Vulkan file was put next to the hook).</param>
internal sealed record GameCaptureBits(int Bits, bool FilesReady, SharedHookPlan Plan, bool RegistryLeftAlone, bool VulkanLayerRegistered, bool Armed)
{
    public string Describe()
    {
        var games = string.Create(CultureInfo.InvariantCulture, $"Game capture for {Bits}-bit games");
        if (!FilesReady)
        {
            return $"{games}: its files aren't downloaded yet.";
        }

        var how = (Armed, Plan) switch
        {
            (true, SharedHookPlan.Keep) => "uses the shared hook folder, which already has this version or newer (left as it is)",
            (true, SharedHookPlan.Update) => "the shared hook folder has an older hook, so it's updated the way OBS Studio does",
            (true, SharedHookPlan.Copy) => "the shared hook folder is missing its files, so they're copied there the way OBS Studio does",
            (true, SharedHookPlan.NewerMajor) => "the shared hook folder has a newer major version (left as it is), so Stream Studio's own copy is used",
            (true, _) => "Stream Studio's own copy is used (the shared hook folder is left as it is)",
            (false, SharedHookPlan.WouldReplace) => "the shared hook folder has a newer hook without its Vulkan file, so it's left as it is and Stream Studio's own copy is used",
            (false, _) when !RegistryLeftAlone => "Stream Studio's own copy is used, so the shared hook folder and the Vulkan setting in Windows are left as they are",
            _ => "Stream Studio's own copy is used (the shared hook folder is left as it is)",
        };
        var vulkan = VulkanLayerRegistered ? "Vulkan games can be captured" : "Vulkan games can't be captured (Windows doesn't have the shared Vulkan layer registered)";
        return $"{games}: ready; {how}. {vulkan}.";
    }
}

/// <summary>What happened to game capture when win-capture loaded.</summary>
/// <param name="LoadWinCapture">False when the files couldn't be made safe, so win-capture (screen, window and game capture) is skipped this time.</param>
internal sealed record GameCaptureDecision(bool LoadWinCapture, IReadOnlyList<GameCaptureBits> Bits, string? Problem)
{
    public bool FilesReady => Bits.Count > 0 && Bits.All(b => b.FilesReady);

    public GameCaptureBits? For(int bits) => Bits.FirstOrDefault(b => b.Bits == bits);

    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["loaded"] = LoadWinCapture,
            ["filesReady"] = FilesReady,
            ["vulkanReady"] = For(64)?.VulkanLayerRegistered ?? false,
        };
        foreach (var bits in Bits)
        {
            var suffix = bits.Bits.ToString(CultureInfo.InvariantCulture);
            json["armed" + suffix] = bits.Armed;
            json["sharedFolder" + suffix] = PlanName(bits.Plan);
            json["vulkan" + suffix] = bits.VulkanLayerRegistered;
        }

        if (Problem is not null)
        {
            json["problem"] = Problem;
        }

        return json;
    }

    internal static string PlanName(SharedHookPlan plan) => plan switch
    {
        SharedHookPlan.UseOwn => "useOwn",
        SharedHookPlan.Copy => "copy",
        SharedHookPlan.Update => "update",
        SharedHookPlan.Keep => "keep",
        SharedHookPlan.NewerMajor => "newerMajor",
        SharedHookPlan.WouldReplace => "wouldReplace",
        _ => "unknown",
    };
}

/// <summary>
/// Runs just before win-capture loads. win-capture's start-up code (init_hook_files) copies its hook to the folder it
/// shares with OBS Studio and Streamlabs, and can register its Vulkan layer in the registry, but only when it finds the
/// Vulkan layer file (obs-vulkanNN.json) next to its own hook. That file is the switch: it's put there only when OBS's
/// code would leave the registry alone and never replace a newer shared hook; otherwise it's removed, win-capture stops
/// before touching anything, and game capture uses Stream Studio's own copy of the hook. Files that don't match the
/// pinned OBS 32.2.2 ones are removed first, so nothing else is ever run or injected into a game.
/// </summary>
/// <remarks>
/// OBS Studio or Streamlabs could change the shared folder or the registry in the moment between this check and
/// win-capture's own; win-capture then simply does what OBS Studio itself would do with what it finds.
/// </remarks>
internal sealed class GameCaptureHooks(IGameCaptureSystem system, Func<string, GameCaptureFile, bool>? matches = null)
{
    public const string ModuleName = "win-capture";

    private const string Category = "game-capture";

    private readonly Func<string, GameCaptureFile, bool> _matches = matches ?? GameCaptureFilePins.Matches;

    public static GameCaptureHooks ForWindows() => new(new WindowsGameCaptureSystem());

    /// <summary>
    /// The plan OBS's update_hook_file follows, from what it would find. When either shared file is missing it copies
    /// both of its files over whatever is there, so a newer shared hook would be replaced: that case is
    /// <see cref="SharedHookPlan.WouldReplace"/> and is never allowed.
    /// </summary>
    public static SharedHookPlan PredictSharedFolder(bool ownFilesReady, bool sharedHookExists, bool sharedVulkanFileExists, Version? ownVersion, Version? sharedVersion)
    {
        if (!ownFilesReady)
        {
            return SharedHookPlan.UseOwn;
        }

        if (!sharedHookExists || !sharedVulkanFileExists)
        {
            return sharedHookExists && (sharedVersion is null || ownVersion is null || sharedVersion > ownVersion)
                ? SharedHookPlan.WouldReplace
                : SharedHookPlan.Copy;
        }

        if (ownVersion is null || sharedVersion is null)
        {
            return SharedHookPlan.UseOwn;
        }

        if (sharedVersion < ownVersion)
        {
            return SharedHookPlan.Update;
        }

        return sharedVersion.Major > ownVersion.Major ? SharedHookPlan.NewerMajor : SharedHookPlan.Keep;
    }

    /// <summary>
    /// OBS's init_vulkan_registry writes only when HKLM doesn't have the layer and HKCU doesn't either (or HKCU has it
    /// and the process is elevated, when it moves it to HKLM). It reads HKCU only when HKLM answered "not found".
    /// </summary>
    public static bool RegistryLeftAlone(RegistryLookup localMachine, RegistryLookup? currentUser, bool elevated) =>
        localMachine != RegistryLookup.NotFound
        || currentUser == RegistryLookup.OtherError
        || (currentUser == RegistryLookup.Found && !elevated);

    /// <summary>Makes win-capture's data folder safe, then says what win-capture will do. Never touches the shared folder or the registry.</summary>
    public GameCaptureDecision Prepare(string runtimeRoot, string currentDirectory)
    {
        var dataFolder = GameCaptureFilePins.DataFolder(runtimeRoot);
        string seenByWinCapture;
        try
        {
            seenByWinCapture = Path.GetFullPath(Path.Combine(currentDirectory, "..", "..", "data", "obs-plugins", ModuleName));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Skip("the engine's working folder can't be read");
        }

        if (!SamePath(seenByWinCapture, dataFolder))
        {
            return Skip("the engine isn't running from its own folder");
        }

        var programData = system.ProgramDataDirectory;
        var results = new List<GameCaptureBits>();
        foreach (var bits in GameCaptureFilePins.Bitnesses)
        {
            if (RemoveUnpinnedFiles(runtimeRoot, bits) is { } problem)
            {
                return Skip(problem);
            }

            var decided = Decide(runtimeRoot, bits, programData);
            if (decided.Armed && !PutVulkanFileInPlace(runtimeRoot, bits))
            {
                decided = decided with { Armed = false };
            }

            if (!decided.Armed && RemoveVulkanFile(dataFolder, bits) is { } removeProblem)
            {
                return Skip(removeProblem);
            }

            results.Add(decided);
        }

        return new GameCaptureDecision(true, results, null);
    }

    private GameCaptureBits Decide(string runtimeRoot, int bits, string programData)
    {
        var filesReady = GameCaptureFilePins.ForBits(bits).All(file => _matches(GameCaptureFilePins.InstalledPath(runtimeRoot, file), file));
        if (string.IsNullOrEmpty(programData))
        {
            return new GameCaptureBits(bits, filesReady, SharedHookPlan.UseOwn, false, false, false);
        }

        // Built exactly like OBS builds them (SHGetFolderPathW + "\obs-studio-hook\..."): the registry value's name is the path.
        var sharedFolder = programData + @"\obs-studio-hook\";
        var number = bits.ToString(CultureInfo.InvariantCulture);
        var sharedHook = sharedFolder + "graphics-hook" + number + ".dll";
        var sharedVulkanFile = sharedFolder + "obs-vulkan" + number + ".json";

        var localMachine = system.LookUpVulkanLayer(true, bits, sharedVulkanFile);
        RegistryLookup? currentUser = localMachine == RegistryLookup.NotFound ? system.LookUpVulkanLayer(false, bits, sharedVulkanFile) : null;
        var registryLeftAlone = RegistryLeftAlone(localMachine, currentUser, system.IsElevated);
        var vulkanRegistered = localMachine == RegistryLookup.Found || currentUser == RegistryLookup.Found;

        var hookExists = system.FileExists(sharedHook);
        var vulkanFileExists = system.FileExists(sharedVulkanFile);
        var ownVersion = filesReady ? system.FileVersion(GameCaptureFilePins.InstalledPath(runtimeRoot, GameCaptureFilePins.Hook(bits))) : null;
        var sharedVersion = hookExists ? system.FileVersion(sharedHook) : null;
        var plan = PredictSharedFolder(filesReady, hookExists, vulkanFileExists, ownVersion, sharedVersion);

        var armed = filesReady && registryLeftAlone && plan != SharedHookPlan.WouldReplace;
        return new GameCaptureBits(bits, filesReady, plan, registryLeftAlone, vulkanRegistered, armed);
    }

    /// <summary>Removes hooks and helper programs that aren't the pinned ones, so they're never run or injected.</summary>
    private string? RemoveUnpinnedFiles(string runtimeRoot, int bits)
    {
        foreach (var file in GameCaptureFilePins.ForBits(bits))
        {
            if (file.IsVulkanLayer)
            {
                continue;
            }

            var path = GameCaptureFilePins.InstalledPath(runtimeRoot, file);
            if (!File.Exists(path) || _matches(path, file))
            {
                continue;
            }

            try
            {
                File.Delete(path);
                EngineLog.Current.Warn(Category, $"Removed {file.Name}: it wasn't the file Stream Studio downloaded.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"{file.Name} isn't the file Stream Studio downloaded and couldn't be removed ({ex.GetType().Name})";
            }
        }

        return null;
    }

    private bool PutVulkanFileInPlace(string runtimeRoot, int bits)
    {
        var pin = GameCaptureFilePins.VulkanLayer(bits);
        var target = Path.Combine(GameCaptureFilePins.DataFolder(runtimeRoot), pin.Name);
        if (_matches(target, pin))
        {
            return true;
        }

        var temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.Copy(GameCaptureFilePins.InstalledPath(runtimeRoot, pin), temp, overwrite: false);
            if (!_matches(temp, pin))
            {
                File.Delete(temp);
                return false;
            }

            File.Move(temp, target, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            EngineLog.Current.Warn(Category, $"Couldn't put {pin.Name} in place ({ex.GetType().Name}), so Stream Studio's own copy of the hook is used.");
            TryDelete(temp);
            return false;
        }
    }

    private static string? RemoveVulkanFile(string dataFolder, int bits)
    {
        var path = Path.Combine(dataFolder, GameCaptureFilePins.VulkanLayer(bits).Name);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            File.Delete(path);
            return File.Exists(path) ? $"{Path.GetFileName(path)} couldn't be removed" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{Path.GetFileName(path)} couldn't be removed ({ex.GetType().Name})";
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static GameCaptureDecision Skip(string problem) => new(false, [], problem);

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
