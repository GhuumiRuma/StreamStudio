using System.Globalization;
using System.Security.Cryptography;
using StreamStudio.Engine.Contracts.GameCapture;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// Game capture's guard: it must do exactly what OBS 32.2.2's own win-capture start-up code would do with the hook
/// folder shared with OBS Studio and Streamlabs, never replace a newer shared hook, and never let win-capture write
/// the Vulkan layer setting to the registry. Uses made-up files in a temp folder and a fake registry; the real shared
/// folder and registry are never read or touched.
/// </summary>
public sealed class GameCaptureTests : IDisposable
{
    private static readonly Version Ours = GameCaptureFilePins.HookVersion;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-engine-tests", "game-capture-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
    private readonly string _runtime;
    private readonly string _programData;
    private readonly FakeSystem _system;

    public GameCaptureTests()
    {
        _runtime = Path.Combine(_root, "obs");
        _programData = Path.Combine(_root, "ProgramData");
        Directory.CreateDirectory(Path.Combine(_runtime, "bin", "64bit"));
        Directory.CreateDirectory(Path.Combine(_programData, "obs-studio-hook"));
        _system = new FakeSystem(_programData);
    }

    private string EngineFolder => Path.Combine(_runtime, "bin", "64bit");

    private string DataFolder => GameCaptureFilePins.DataFolder(_runtime);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, true, true, "1.8.8.0", "1.8.8.0", nameof(SharedHookPlan.UseOwn))]
    [InlineData(true, false, false, "1.8.8.0", null, nameof(SharedHookPlan.Copy))]
    [InlineData(true, false, true, "1.8.8.0", null, nameof(SharedHookPlan.Copy))]
    [InlineData(true, true, false, "1.8.8.0", "1.8.7.0", nameof(SharedHookPlan.Copy))]
    [InlineData(true, true, false, "1.8.8.0", "1.8.8.0", nameof(SharedHookPlan.Copy))]
    [InlineData(true, true, false, "1.8.8.0", "1.8.9.0", nameof(SharedHookPlan.WouldReplace))]
    [InlineData(true, true, false, "1.8.8.0", "2.0.0.0", nameof(SharedHookPlan.WouldReplace))]
    [InlineData(true, true, false, "1.8.8.0", null, nameof(SharedHookPlan.WouldReplace))]
    [InlineData(true, true, true, "1.8.8.0", "1.8.7.0", nameof(SharedHookPlan.Update))]
    [InlineData(true, true, true, "1.8.8.0", "1.7.9.9", nameof(SharedHookPlan.Update))]
    [InlineData(true, true, true, "1.8.8.0", "1.8.8.0", nameof(SharedHookPlan.Keep))]
    [InlineData(true, true, true, "1.8.8.0", "1.9.0.0", nameof(SharedHookPlan.Keep))]
    [InlineData(true, true, true, "1.8.8.0", "2.0.0.0", nameof(SharedHookPlan.NewerMajor))]
    [InlineData(true, true, true, "1.8.8.0", null, nameof(SharedHookPlan.UseOwn))]
    [InlineData(true, true, true, null, "1.8.8.0", nameof(SharedHookPlan.UseOwn))]
    public void Shared_folder_plan_follows_obs_update_hook_file(bool ownReady, bool hookExists, bool vulkanFileExists, string? own, string? shared, string expected)
    {
        var plan = GameCaptureHooks.PredictSharedFolder(ownReady, hookExists, vulkanFileExists, own is null ? null : Version.Parse(own), shared is null ? null : Version.Parse(shared));

        Assert.Equal(Enum.Parse<SharedHookPlan>(expected), plan);
    }

    [Theory]
    [InlineData(nameof(RegistryLookup.Found), null, false, true)]
    [InlineData(nameof(RegistryLookup.Found), null, true, true)]
    [InlineData(nameof(RegistryLookup.OtherError), null, true, true)]
    [InlineData(nameof(RegistryLookup.NotFound), nameof(RegistryLookup.Found), false, true)]
    [InlineData(nameof(RegistryLookup.NotFound), nameof(RegistryLookup.OtherError), true, true)]
    [InlineData(nameof(RegistryLookup.NotFound), nameof(RegistryLookup.Found), true, false)]
    [InlineData(nameof(RegistryLookup.NotFound), nameof(RegistryLookup.NotFound), false, false)]
    [InlineData(nameof(RegistryLookup.NotFound), nameof(RegistryLookup.NotFound), true, false)]
    public void Registry_is_left_alone_exactly_when_obs_init_vulkan_registry_would_not_write(string localMachine, string? currentUser, bool elevated, bool leftAlone)
    {
        Assert.Equal(leftAlone, GameCaptureHooks.RegistryLeftAlone(Enum.Parse<RegistryLookup>(localMachine), currentUser is null ? null : Enum.Parse<RegistryLookup>(currentUser), elevated));
    }

    [Fact]
    public void Her_pc_keeps_the_shared_hook_and_arms_both_bitnesses_without_writing_anything()
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);
        var before = Snapshot(_programData);

        var decision = Prepare();

        Assert.True(decision.LoadWinCapture);
        Assert.Null(decision.Problem);
        Assert.True(decision.FilesReady);
        foreach (var bits in GameCaptureFilePins.Bitnesses)
        {
            var result = Assert.IsType<GameCaptureBits>(decision.For(bits));
            Assert.Equal(SharedHookPlan.Keep, result.Plan);
            Assert.True(result.Armed);
            Assert.True(result.RegistryLeftAlone);
            Assert.True(result.VulkanLayerRegistered);
            var vulkan = GameCaptureFilePins.VulkanLayer(bits);
            Assert.Equal(Pinned(vulkan), File.ReadAllText(Path.Combine(DataFolder, vulkan.Name)));
        }

        Assert.Equal(before, Snapshot(_programData));
        Assert.DoesNotContain(_system.Queries, q => q.StartsWith("HKCU", StringComparison.Ordinal));
        Assert.Contains($@"HKLM 64 {_programData}\obs-studio-hook\obs-vulkan64.json", _system.Queries);
        Assert.Contains($@"HKLM 32 {_programData}\obs-studio-hook\obs-vulkan32.json", _system.Queries);
        Assert.Empty(Directory.EnumerateFiles(DataFolder, "*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Never_arms_when_obs_code_would_register_the_vulkan_layer(bool elevated)
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);
        _system.LocalMachine = RegistryLookup.NotFound;
        _system.CurrentUser = RegistryLookup.NotFound;
        _system.IsElevated = elevated;
        File.WriteAllText(Path.Combine(DataFolder, "obs-vulkan64.json"), Pinned(GameCaptureFilePins.VulkanLayer(64)));

        var decision = Prepare();

        Assert.True(decision.LoadWinCapture);
        Assert.All(decision.Bits, b =>
        {
            Assert.False(b.Armed);
            Assert.False(b.RegistryLeftAlone);
            Assert.False(b.VulkanLayerRegistered);
        });
        Assert.Empty(Directory.EnumerateFiles(DataFolder, "obs-vulkan*.json"));
        Assert.Contains("Vulkan games can't be captured", decision.For(64)!.Describe(), StringComparison.Ordinal);
        Assert.False(decision.ToJson()["vulkanReady"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_layer_registered_for_the_user_is_used_only_when_obs_would_leave_it(bool elevated, bool armed)
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);
        _system.LocalMachine = RegistryLookup.NotFound;
        _system.CurrentUser = RegistryLookup.Found;
        _system.IsElevated = elevated;

        var decision = Prepare();

        Assert.All(decision.Bits, b =>
        {
            Assert.Equal(armed, b.Armed);
            Assert.True(b.VulkanLayerRegistered);
        });
        Assert.Equal(armed, File.Exists(Path.Combine(DataFolder, "obs-vulkan64.json")));
        Assert.Contains(_system.Queries, q => q.StartsWith("HKCU 64", StringComparison.Ordinal));
    }

    [Fact]
    public void A_registry_read_error_leaves_everything_alone_and_still_arms()
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);
        _system.LocalMachine = RegistryLookup.OtherError;

        var decision = Prepare();

        Assert.All(decision.Bits, b =>
        {
            Assert.True(b.Armed);
            Assert.True(b.RegistryLeftAlone);
            Assert.False(b.VulkanLayerRegistered);
        });
    }

    [Fact]
    public void A_newer_shared_hook_without_its_vulkan_file_is_never_replaced()
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);
        File.Delete(Path.Combine(_programData, "obs-studio-hook", "obs-vulkan64.json"));
        _system.SharedVersions[64] = new Version(1, 9, 0, 0);
        var before = Snapshot(_programData);

        var decision = Prepare();

        var bits64 = decision.For(64)!;
        Assert.Equal(SharedHookPlan.WouldReplace, bits64.Plan);
        Assert.False(bits64.Armed);
        Assert.False(File.Exists(Path.Combine(DataFolder, "obs-vulkan64.json")));
        Assert.True(decision.For(32)!.Armed);
        Assert.True(File.Exists(Path.Combine(DataFolder, "obs-vulkan32.json")));
        Assert.Equal(before, Snapshot(_programData));
        Assert.Equal("wouldReplace", decision.ToJson()["sharedFolder64"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("1.8.7.0", nameof(SharedHookPlan.Update))]
    [InlineData("2.1.0.0", nameof(SharedHookPlan.NewerMajor))]
    public void Older_and_newer_major_shared_hooks_are_handed_to_obs_code(string shared, string plan)
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);
        _system.SharedVersions[64] = Version.Parse(shared);

        var decision = Prepare();

        Assert.Equal(Enum.Parse<SharedHookPlan>(plan), decision.For(64)!.Plan);
        Assert.True(decision.For(64)!.Armed);
    }

    [Fact]
    public void A_missing_shared_folder_is_left_for_obs_code_to_create()
    {
        WritePinnedFiles();

        var decision = Prepare();

        Assert.All(decision.Bits, b =>
        {
            Assert.Equal(SharedHookPlan.Copy, b.Plan);
            Assert.True(b.Armed);
        });
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_programData, "obs-studio-hook")));
    }

    [Fact]
    public void Missing_files_use_nothing_shared_and_say_a_download_is_needed()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(Path.Combine(DataFolder, "obs-vulkan32.json"), "left over");

        var decision = Prepare();

        Assert.True(decision.LoadWinCapture);
        Assert.False(decision.FilesReady);
        Assert.All(decision.Bits, b =>
        {
            Assert.False(b.FilesReady);
            Assert.False(b.Armed);
            Assert.Equal(SharedHookPlan.UseOwn, b.Plan);
        });
        Assert.Empty(Directory.EnumerateFiles(DataFolder));
        Assert.EndsWith("its files aren't downloaded yet.", decision.For(64)!.Describe(), StringComparison.Ordinal);
        var json = decision.ToJson();
        Assert.True(json["loaded"]!.GetValue<bool>());
        Assert.False(json["filesReady"]!.GetValue<bool>());
    }

    [Fact]
    public void Only_one_bitness_ready_arms_only_that_one()
    {
        WritePinnedFiles(64);
        WriteSharedFolder(64, 32);

        var decision = Prepare();

        Assert.True(decision.For(64)!.Armed);
        Assert.False(decision.For(32)!.FilesReady);
        Assert.False(decision.For(32)!.Armed);
        Assert.False(decision.FilesReady);
        Assert.False(File.Exists(Path.Combine(DataFolder, "obs-vulkan32.json")));
    }

    [Theory]
    [InlineData("graphics-hook64.dll")]
    [InlineData("get-graphics-offsets32.exe")]
    [InlineData("inject-helper64.exe")]
    public void Hooks_and_helpers_that_are_not_the_pinned_ones_are_removed(string name)
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);
        var path = Path.Combine(DataFolder, name);
        File.WriteAllText(path, "something else");
        var bits = name.Contains("64", StringComparison.Ordinal) ? 64 : 32;

        var decision = Prepare();

        Assert.True(decision.LoadWinCapture);
        Assert.False(File.Exists(path));
        Assert.False(decision.For(bits)!.FilesReady);
        Assert.False(decision.For(bits)!.Armed);
        Assert.False(File.Exists(Path.Combine(DataFolder, GameCaptureFilePins.VulkanLayer(bits).Name)));
        Assert.True(decision.For(bits == 64 ? 32 : 64)!.Armed);
    }

    [Fact]
    public void A_damaged_staged_vulkan_file_disarms_that_bitness()
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);
        File.WriteAllText(GameCaptureFilePins.InstalledPath(_runtime, GameCaptureFilePins.VulkanLayer(64)), "changed");

        var decision = Prepare();

        Assert.False(decision.For(64)!.FilesReady);
        Assert.False(decision.For(64)!.Armed);
        Assert.False(File.Exists(Path.Combine(DataFolder, "obs-vulkan64.json")));
        Assert.True(decision.For(32)!.Armed);
    }

    [Fact]
    public void A_locked_unknown_hook_keeps_win_capture_from_loading()
    {
        WritePinnedFiles();
        var path = Path.Combine(DataFolder, "graphics-hook32.dll");
        File.WriteAllText(path, "unknown");

        GameCaptureDecision decision;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            decision = Prepare();
        }

        Assert.False(decision.LoadWinCapture);
        Assert.Contains("graphics-hook32.dll", decision.Problem, StringComparison.Ordinal);
        Assert.Empty(decision.Bits);
        Assert.False(decision.ToJson()["loaded"]!.GetValue<bool>());
    }

    [Fact]
    public void A_locked_vulkan_file_that_has_to_go_keeps_win_capture_from_loading()
    {
        WritePinnedFiles();
        _system.LocalMachine = RegistryLookup.NotFound;
        _system.CurrentUser = RegistryLookup.NotFound;
        var path = Path.Combine(DataFolder, "obs-vulkan64.json");
        File.WriteAllText(path, Pinned(GameCaptureFilePins.VulkanLayer(64)));

        GameCaptureDecision decision;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            decision = Prepare();
        }

        Assert.False(decision.LoadWinCapture);
        Assert.Contains("obs-vulkan64.json", decision.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wrong_vulkan_file_in_the_data_folder_is_replaced_by_the_pinned_one()
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);
        File.WriteAllText(Path.Combine(DataFolder, "obs-vulkan64.json"), "{ \"someone\": \"else\" }");

        var decision = Prepare();

        Assert.True(decision.For(64)!.Armed);
        Assert.Equal(Pinned(GameCaptureFilePins.VulkanLayer(64)), File.ReadAllText(Path.Combine(DataFolder, "obs-vulkan64.json")));
    }

    [Fact]
    public void Running_twice_gives_the_same_answer_and_a_registry_change_disarms()
    {
        WritePinnedFiles();
        WriteSharedFolder(64, 32);

        var first = Prepare();
        var second = Prepare();
        Assert.Equal(first.Bits, second.Bits);
        Assert.True(File.Exists(Path.Combine(DataFolder, "obs-vulkan64.json")));

        _system.LocalMachine = RegistryLookup.NotFound;
        var third = Prepare();

        Assert.All(third.Bits, b => Assert.False(b.Armed));
        Assert.Empty(Directory.EnumerateFiles(DataFolder, "obs-vulkan*.json"));
    }

    [Fact]
    public void An_engine_not_running_from_its_own_folder_skips_win_capture()
    {
        WritePinnedFiles();

        var decision = new GameCaptureHooks(_system, Matches).Prepare(_runtime, _root);

        Assert.False(decision.LoadWinCapture);
        Assert.Equal("the engine isn't running from its own folder", decision.Problem);
        Assert.Empty(Directory.EnumerateFiles(DataFolder, "obs-vulkan*.json"));
    }

    [Fact]
    public void Without_a_program_data_folder_the_own_copy_is_used()
    {
        WritePinnedFiles();
        _system.ProgramDataDirectory = string.Empty;

        var decision = Prepare();

        Assert.True(decision.LoadWinCapture);
        Assert.All(decision.Bits, b =>
        {
            Assert.True(b.FilesReady);
            Assert.False(b.Armed);
        });
        Assert.Empty(_system.Queries);
    }

    [Fact]
    public void Decision_json_has_what_the_app_shows()
    {
        var decision = new GameCaptureDecision(true,
        [
            new GameCaptureBits(64, true, SharedHookPlan.Keep, true, true, true),
            new GameCaptureBits(32, true, SharedHookPlan.NewerMajor, true, false, true),
        ], null);

        var json = decision.ToJson();

        Assert.True(json["loaded"]!.GetValue<bool>());
        Assert.True(json["filesReady"]!.GetValue<bool>());
        Assert.True(json["vulkanReady"]!.GetValue<bool>());
        Assert.True(json["armed64"]!.GetValue<bool>());
        Assert.Equal("keep", json["sharedFolder64"]!.GetValue<string>());
        Assert.Equal("newerMajor", json["sharedFolder32"]!.GetValue<string>());
        Assert.False(json["vulkan32"]!.GetValue<bool>());
        Assert.False(json.ContainsKey("problem"));
        Assert.Equal("the reason", new GameCaptureDecision(false, [], "the reason").ToJson()["problem"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("[game-capture: 'Game'] shared texture capture successful", "Game", true)]
    [InlineData("[game-capture: 'Game'] memory capture successful", "Game", true)]
    [InlineData("[game-capture: 'Game'] inject process failed: -1", "Game", false)]
    [InlineData("[game-capture: 'Game'] inject process failed: 5", "Game", false)]
    [InlineData("[game-capture: 'My game'] could not open process: Game.exe", "My game", false)]
    [InlineData("[game-capture: 'It's mine'] hook_direct: could not open process: Game.exe (5)", "It's mine", false)]
    [InlineData("[game-capture: 'Game'] hook_direct: inject failed: 2", "Game", false)]
    public void Game_capture_log_lines_say_when_a_game_blocks_capture(string line, string source, bool capturing)
    {
        var read = GameCaptureLog.Read(line);

        Assert.NotNull(read);
        Assert.Equal(source, read.Value.Source);
        Assert.Equal(capturing, read.Value.Capturing);
    }

    [Theory]
    [InlineData("[game-capture: 'Game'] cannot capture explorer.exe due to being blacklisted")]
    [InlineData("[game-capture: 'Game'] attempting to hook process: Game.exe")]
    [InlineData("[window-capture: 'Game'] shared texture capture successful")]
    [InlineData("game-capture: 'Game' inject process failed: -1")]
    [InlineData("")]
    public void Other_log_lines_are_ignored(string line)
    {
        Assert.Null(GameCaptureLog.Read(line));
    }

    private GameCaptureDecision Prepare() => new GameCaptureHooks(_system, Matches).Prepare(_runtime, EngineFolder);

    /// <summary>Writes made-up stand-ins for the pinned files (the fake matcher knows them by their text).</summary>
    private void WritePinnedFiles(params int[] bitnesses)
    {
        foreach (var bits in bitnesses.Length == 0 ? GameCaptureFilePins.Bitnesses.ToArray() : bitnesses)
        {
            foreach (var file in GameCaptureFilePins.ForBits(bits))
            {
                var path = GameCaptureFilePins.InstalledPath(_runtime, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Pinned(file));
            }
        }

        Directory.CreateDirectory(DataFolder);
    }

    private void WriteSharedFolder(params int[] bitnesses)
    {
        foreach (var bits in bitnesses)
        {
            var number = bits.ToString(CultureInfo.InvariantCulture);
            File.WriteAllText(Path.Combine(_programData, "obs-studio-hook", "graphics-hook" + number + ".dll"), "shared hook");
            File.WriteAllText(Path.Combine(_programData, "obs-studio-hook", "obs-vulkan" + number + ".json"), "shared vulkan");
        }
    }

    private static string Pinned(GameCaptureFile file) => "pinned:" + file.Name;

    private static bool Matches(string path, GameCaptureFile file)
    {
        try
        {
            return File.Exists(path) && File.ReadAllText(path) == Pinned(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Snapshot(string folder) => string.Join("\n", Directory
        .EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(path => File.Exists(path)
            ? $"{path}|{File.GetLastWriteTimeUtc(path).Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}"
            : path));

    private sealed class FakeSystem(string programData) : IGameCaptureSystem
    {
        private readonly List<string> _queries = [];

        public string ProgramDataDirectory { get; set; } = programData;

        public bool IsElevated { get; set; }

        public RegistryLookup LocalMachine { get; set; } = RegistryLookup.Found;

        public RegistryLookup CurrentUser { get; set; } = RegistryLookup.NotFound;

        public Dictionary<int, Version?> SharedVersions { get; } = new() { [32] = Ours, [64] = Ours };

        public IReadOnlyList<string> Queries => _queries;

        public RegistryLookup LookUpVulkanLayer(bool localMachine, int bits, string valueName)
        {
            _queries.Add($"{(localMachine ? "HKLM" : "HKCU")} {bits.ToString(CultureInfo.InvariantCulture)} {valueName}");
            return localMachine ? LocalMachine : CurrentUser;
        }

        public Version? FileVersion(string path)
        {
            var name = Path.GetFileName(path);
            if (path.StartsWith(ProgramDataDirectory, StringComparison.OrdinalIgnoreCase) && ProgramDataDirectory.Length > 0)
            {
                return SharedVersions[name == "graphics-hook64.dll" ? 64 : 32];
            }

            return Ours;
        }

        public bool FileExists(string path) => File.Exists(path);
    }
}
