using System.Security.Cryptography;

namespace StreamStudio.Engine.Contracts.GameCapture;

/// <summary>One of game capture's helper files, exactly as it ships in the pinned OBS Studio release.</summary>
/// <param name="Name">The file name (in the zip's <see cref="GameCaptureFilePins.ZipFolder"/>).</param>
/// <param name="Bits">32 or 64: which games it's for.</param>
/// <param name="IsVulkanLayer">The Vulkan layer description (obs-vulkanNN.json), which the engine keeps aside and only
/// puts next to the hook when OBS's own code would leave the Vulkan registry alone (see the engine's GameCaptureHooks).</param>
public sealed record GameCaptureFile(string Name, long Length, string Sha256, int Bits, bool IsVulkanLayer);

/// <summary>
/// Game capture's hook files from the official OBS Studio 32.2.2 Windows zip (the one the built-in engine already
/// downloads). The hook DLLs and helper programs are signed by the OBS Project; the sizes and SHA-256 fingerprints
/// below are pinned, so nothing else is ever installed or injected into a game.
/// </summary>
public static class GameCaptureFilePins
{
    public const string ObsVersion = "32.2.2";

    /// <summary>Where the files are in the OBS zip.</summary>
    public const string ZipFolder = "data/obs-plugins/win-capture/";

    /// <summary>The runtime subfolder that keeps the pinned Vulkan layer descriptions aside.</summary>
    public const string StagingFolderName = "game-capture";

    /// <summary>The version of graphics-hook32/64.dll in this release.</summary>
    public static Version HookVersion { get; } = new(1, 8, 8, 0);

    public static IReadOnlyList<GameCaptureFile> Files { get; } =
    [
        new("graphics-hook32.dll", 258920, "566B095DD1DE495A3F0233CB08D75AB3E7D7B184C80E2FC23F23F22CA8558632", 32, false),
        new("graphics-hook64.dll", 311144, "49C0DDEAC72B130D4F8AE90510219949022C1F992ADB48D81A4972F2CD6C2585", 64, false),
        new("get-graphics-offsets32.exe", 129296, "4627F12B8295B1EBAFD9909DFD0EAA46583E68E8976C8FEF76E64122FD2149B6", 32, false),
        new("get-graphics-offsets64.exe", 152848, "79ED6D2A983CC93A7AD6B96EB9D0FAE21871988A2823CCE11D4060ACE35753FB", 64, false),
        new("inject-helper32.exe", 103696, "226DA6B414470D17A4B4D368BB55916AB3922B1AE10BB2325EA627F63B1AEA71", 32, false),
        new("inject-helper64.exe", 123152, "A785AE14B5DEBAE83404942D5EF7A51C83A53C603D6F5A23162D7F52FF96D9FF", 64, false),
        new("obs-vulkan32.json", 514, "C16E0707AE66AD71E8A0720AEB6E6997A1017F19762333452AEF692115A9AB41", 32, true),
        new("obs-vulkan64.json", 514, "7B6B0813FB58B276847A8583EB5C3F94AEE7D7AD0AE3A1EF6133D5D8771F20F4", 64, true),
    ];

    /// <summary>The bitnesses game capture has files for.</summary>
    public static IReadOnlyList<int> Bitnesses { get; } = [64, 32];

    public static GameCaptureFile Hook(int bits) => Find("graphics-hook", bits, ".dll");

    public static GameCaptureFile VulkanLayer(int bits) => Find("obs-vulkan", bits, ".json");

    public static GameCaptureFile OffsetsProgram(int bits) => Find("get-graphics-offsets", bits, ".exe");

    public static GameCaptureFile InjectHelper(int bits) => Find("inject-helper", bits, ".exe");

    /// <summary>The four files games of one bitness need.</summary>
    public static IReadOnlyList<GameCaptureFile> ForBits(int bits) => [Hook(bits), VulkanLayer(bits), OffsetsProgram(bits), InjectHelper(bits)];

    /// <summary>win-capture's data folder in an OBS runtime folder (the one holding bin\64bit).</summary>
    public static string DataFolder(string runtimeRoot) => Path.Combine(runtimeRoot, "data", "obs-plugins", "win-capture");

    public static string StagingFolder(string runtimeRoot) => Path.Combine(runtimeRoot, StagingFolderName);

    /// <summary>Where a file is kept: the Vulkan layer descriptions in the staging folder, everything else in win-capture's data folder.</summary>
    public static string InstalledPath(string runtimeRoot, GameCaptureFile file) =>
        Path.Combine(file.IsVulkanLayer ? StagingFolder(runtimeRoot) : DataFolder(runtimeRoot), file.Name);

    /// <summary>True when the file at <paramref name="path"/> has the pinned size and fingerprint.</summary>
    public static bool Matches(string path, GameCaptureFile file)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024);
            if (stream.Length != file.Length)
            {
                return false;
            }

            return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), file.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static GameCaptureFile Find(string prefix, int bits, string extension)
    {
        var name = prefix + bits.ToString(System.Globalization.CultureInfo.InvariantCulture) + extension;
        foreach (var file in Files)
        {
            if (string.Equals(file.Name, name, StringComparison.Ordinal))
            {
                return file;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(bits), bits, "Game capture only has 32-bit and 64-bit files.");
    }
}
