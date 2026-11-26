using System.Globalization;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Tests;

public sealed class EngineFrontendTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ss-engine-tests", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
    private readonly VideoSettings _defaultVideo = new(1920, 1080, 1280, 720, 30, 1);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void EngineSettings_Load_missing_file_uses_defaults()
    {
        var settings = EngineSettings.Load(Path.Combine(_directory, "settings.json"), _defaultVideo);

        Assert.Equal(_defaultVideo, settings.Video);
        Assert.Null(settings.MonitoringDevice);
        Assert.False(settings.StudioMode);
        Assert.Equal("Simple", settings.GetProfile("Output", "Mode"));
        Assert.Equal(new StreamQuality(VideoEncoderChoice.Nvenc, EngineSettings.DefaultVideoBitrateKbps, EngineSettings.DefaultAudioBitrateKbps), settings.Quality);
    }

    [Fact]
    public void EngineSettings_Load_corrupt_file_moves_it_aside_and_uses_defaults()
    {
        var path = Path.Combine(_directory, "settings.json");
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, "not json");

        var settings = EngineSettings.Load(path, _defaultVideo);

        Assert.Equal(_defaultVideo, settings.Video);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(path + ".broken"));
    }

    [Fact]
    public void EngineSettings_saves_and_loads_round_trip()
    {
        var path = Path.Combine(_directory, "settings.json");
        var settings = EngineSettings.Load(path, _defaultVideo);
        var video = new VideoSettings(1280, 720, 960, 540, 60, 1);

        settings.SetProfileValue("SimpleOutput", "VBitrate", "4500");
        settings.SetProfileValue("SimpleOutput", "ABitrate", "192");
        settings.SetProfileValue("SimpleOutput", "StreamEncoder", "x264");
        settings.SetVideo(video);
        settings.SetMonitoringDevice(new MonitoringDevice("device-id", "Headphones"));
        settings.SetStudioMode(true);

        var loaded = EngineSettings.Load(path, _defaultVideo);
        Assert.Equal(video, loaded.Video);
        Assert.Equal(new StreamQuality(VideoEncoderChoice.X264, 4500, 192), loaded.Quality);
        Assert.Equal(new MonitoringDevice("device-id", "Headphones"), loaded.MonitoringDevice);
        Assert.True(loaded.StudioMode);
        Assert.True(loaded.HasProfileValue("SimpleOutput", "VBitrate"));
        Assert.Equal("4500", loaded.GetProfileValue("SimpleOutput", "VBitrate"));
    }

    [Fact]
    public void EngineSettings_profile_value_null_removes_saved_override()
    {
        var path = Path.Combine(_directory, "settings.json");
        var settings = EngineSettings.Load(path, _defaultVideo);

        settings.SetProfileValue("Output", "Mode", "Advanced");
        Assert.True(settings.HasProfileValue("Output", "Mode"));
        settings.SetProfileValue("Output", "Mode", null);

        Assert.False(settings.HasProfileValue("Output", "Mode"));
        Assert.Equal("Simple", settings.GetProfile("Output", "Mode"));
    }

    [Fact]
    public void EngineSettings_SetEncoderDefaults_and_quality_mapping_are_stable()
    {
        var settings = EngineSettings.Load(null, _defaultVideo);
        settings.SetEncoderDefaults(nvencAvailable: false);

        Assert.Equal("x264", settings.GetProfileDefault("SimpleOutput", "StreamEncoder"));
        Assert.Equal(VideoEncoderChoice.X264, settings.Quality.Encoder);
        Assert.Equal(VideoEncoderChoice.Nvenc, EngineSettings.MapEncoder("obs_nvenc_h264_soft"));
        Assert.Equal(VideoEncoderChoice.X264, EngineSettings.MapEncoder("obs_x264"));
        Assert.Equal(VideoEncoderChoice.Auto, EngineSettings.MapEncoder("unknown"));
    }

    [Fact]
    public void EngineSettings_VideoToJson_and_VideoFromJson_validate_values()
    {
        var video = new VideoSettings(1920, 1080, 1280, 720, 60000, 1001);
        var json = EngineSettings.VideoToJson(video);

        Assert.Equal(video, EngineSettings.VideoFromJson(json));
        json["baseWidth"] = 4;
        Assert.Null(EngineSettings.VideoFromJson(json));
        Assert.Null(EngineSettings.VideoFromJson(null));
    }

    [Fact]
    public void EngineSettings_SetMonitoringDevice_null_clears_saved_device()
    {
        var path = Path.Combine(_directory, "settings.json");
        var settings = EngineSettings.Load(path, _defaultVideo);
        settings.SetMonitoringDevice(new MonitoringDevice("id", "name"));

        settings.SetMonitoringDevice(null);

        Assert.Null(EngineSettings.Load(path, _defaultVideo).MonitoringDevice);
    }

    [Fact]
    public void CollectionStore_Read_missing_file_without_backups_returns_empty_without_notice()
    {
        using var store = CreateStore(() => "{}");

        var result = store.Read();

        Assert.Null(result.Root);
        Assert.Empty(result.Notices);
        Assert.Null(result.FromBackup);
    }

    [Fact]
    public void CollectionStore_Read_valid_file_returns_root()
    {
        var (path, _) = Paths();
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, "{\"name\":\"Main\"}");
        using var store = CreateStore(() => "{}", path: path);

        var result = store.Read();

        Assert.Equal("Main", result.Root!["name"]!.GetValue<string>());
        Assert.Empty(result.Notices);
    }

    [Fact]
    public void CollectionStore_Read_corrupt_file_falls_back_to_newest_good_backup()
    {
        var (path, backups) = Paths();
        Directory.CreateDirectory(backups);
        File.WriteAllText(path, "broken");
        File.WriteAllText(Path.Combine(backups, "scenes-20260101-120000.json"), "{\"name\":\"old\"}");
        var newest = Path.Combine(backups, "scenes-20260102-120000.json");
        File.WriteAllText(newest, "{\"name\":\"new\"}");
        using var store = CreateStore(() => "{}", path: path, backups: backups);

        var result = store.Read();

        Assert.Equal("new", result.Root!["name"]!.GetValue<string>());
        Assert.Equal(newest, result.FromBackup);
        Assert.Single(result.Notices);
        Assert.True(File.Exists(path + ".broken"));
    }

    [Fact]
    public void CollectionStore_SaveNow_writes_atomically_and_creates_backup_of_previous_file()
    {
        var (path, backups) = Paths();
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, "{\"name\":\"previous\"}");
        using var store = CreateStore(() => "{\"name\":\"next\"}", path: path, backups: backups, options: new CollectionStoreOptions { BackupInterval = TimeSpan.Zero });

        Assert.True(store.SaveNow());

        Assert.Equal("next", JsonNode.Parse(File.ReadAllText(path))!["name"]!.GetValue<string>());
        Assert.False(File.Exists(path + ".tmp"));
        var backup = Assert.Single(Directory.EnumerateFiles(backups, "scenes-*.json"));
        Assert.Equal("previous", JsonNode.Parse(File.ReadAllText(backup))!["name"]!.GetValue<string>());
    }

    [Fact]
    public void CollectionStore_Queue_writes_newest_pending_json_and_WaitForWrites_waits()
    {
        var (path, backups) = Paths();
        using var store = CreateStore(() => "{}", path: path, backups: backups);

        store.Queue("{\"n\":1}");
        store.Queue("{\"n\":2}");

        Assert.True(store.WaitForWrites(TimeSpan.FromSeconds(2)));
        Assert.Equal(2, JsonNode.Parse(File.ReadAllText(path))!["n"]!.GetValue<int>());
    }

    [Fact]
    public async Task CollectionStore_MarkDirty_posts_debounced_save()
    {
        var posted = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (path, backups) = Paths();
        using var store = CreateStore(
            () => "{\"saved\":true}",
            action => posted.TrySetResult(action),
            path,
            backups,
            new CollectionStoreOptions { Debounce = TimeSpan.Zero, MaxDelay = TimeSpan.Zero });

        store.MarkDirty();
        (await posted.Task.WaitAsync(TimeSpan.FromSeconds(2)))();

        Assert.True(store.WaitForWrites(TimeSpan.FromSeconds(2)));
        Assert.False(store.IsDirty);
        Assert.True(JsonNode.Parse(File.ReadAllText(path))!["saved"]!.GetValue<bool>());
    }

    [Fact]
    public void CollectionStore_rolls_backups_to_count_limit()
    {
        var (path, backups) = Paths();
        Directory.CreateDirectory(backups);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, "{\"name\":\"current\"}");
        for (var i = 0; i < 5; i++)
        {
            File.WriteAllText(Path.Combine(backups, $"scenes-2026010{i + 1}-120000.json"), "{}");
        }

        using var store = CreateStore(() => "{\"name\":\"saved\"}", path: path, backups: backups, options: new CollectionStoreOptions { BackupInterval = TimeSpan.Zero, BackupsKept = 3 });
        Assert.True(store.SaveNow());

        Assert.Equal(3, Directory.EnumerateFiles(backups, "scenes-*.json").Count());
    }

    [Fact]
    public void CollectionStore_Dispose_flushes_background_writes()
    {
        var (path, backups) = Paths();
        var store = CreateStore(() => "{}", path: path, backups: backups);

        store.Queue("{\"disposed\":true}");
        store.Dispose();

        Assert.True(JsonNode.Parse(File.ReadAllText(path))!["disposed"]!.GetValue<bool>());
    }

    [Fact]
    public void SceneCollection_helpers_read_order_and_coordinate_mode()
    {
        var root = JsonNode.Parse("""
        {
          "version": 1,
          "resolution": { "x": 1280, "y": 720 },
          "scene_order": [ { "name": "B" }, { "name": "A" }, { "name": "" }, { "other": "C" } ]
        }
        """)!.AsObject();

        Assert.True(SceneCollection.UsesAbsoluteCoordinates(root, 1920, 1080));
        root["version"] = 2;
        Assert.False(SceneCollection.UsesAbsoluteCoordinates(root, 1920, 1080));
        Assert.Equal(["B", "A"], SceneCollection.ReadSceneOrder(root));
        Assert.Equal(["B", "A", "C"], SceneCollection.OrderScenes(["A", "B", "C"], ["B", "Missing", "A"], static s => s));
    }

    [Theory]
    [InlineData(int.MinValue, 50)]
    [InlineData(0, 50)]
    [InlineData(49, 50)]
    [InlineData(50, 50)]
    [InlineData(20_000, 20_000)]
    [InlineData(20_001, 20_000)]
    [InlineData(int.MaxValue, 20_000)]
    public void SceneCollection_normalizes_transition_duration(int durationMs, int expected) =>
        Assert.Equal(expected, SceneCollection.NormalizeTransitionDuration(durationMs));

    [Fact]
    public void SceneCollection_transition_json_keeps_duration_separate_and_allows_fixed_transitions()
    {
        var listed = SceneCollection.TransitionJson("Fade", "fade-uuid", "fade_transition", fixedDuration: false);
        var fade = SceneCollection.CurrentTransitionJson("Fade", "fade-uuid", "fade_transition", fixedDuration: false, 425);
        var cut = SceneCollection.CurrentTransitionJson("Cut", "cut-uuid", "cut_transition", fixedDuration: true, 425);

        Assert.False(listed.ContainsKey("transitionDuration"));
        Assert.Equal(425, fade["transitionDuration"]!.GetValue<int>());
        Assert.Null(cut["transitionDuration"]);
        Assert.True(cut["transitionFixed"]!.GetValue<bool>());
    }

    [Fact]
    public void ObsJson_parse_and_read_helpers_are_tolerant()
    {
        var obj = ObsJson.Parse("{\"s\":\"text\",\"n\":12,\"d\":12.5,\"b\":true,\"f\":false}");

        Assert.Empty(ObsJson.Parse("not json"));
        Assert.Equal("text", ObsJson.ReadString(obj, "s"));
        Assert.Equal(12, ObsJson.ReadLong(obj, "n"));
        Assert.Null(ObsJson.ReadLong(obj, "d"));
        Assert.True(ObsJson.ReadBool(obj, "b"));
        Assert.False(ObsJson.ReadBool(obj, "f"));
        Assert.Null(ObsJson.ReadBool(obj, "s"));
    }

    [Theory]
    [InlineData("7", 7L)]
    [InlineData("7.0", 7L)]
    [InlineData("-0.0", 0L)]
    [InlineData("1e3", 1000L)]
    [InlineData("4294967296", 4294967296L)]
    [InlineData("4294967296.0", 4294967296L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("7.5", null)]
    [InlineData("1e19", null)]
    [InlineData("\"7\"", null)]
    [InlineData("true", null)]
    [InlineData("null", null)]
    public void Scene_collection_numbers_count_when_whole_even_written_with_a_point(string value, long? expected) =>
        Assert.Equal(expected, ObsJson.ReadLong(ObsJson.Parse($$"""{"f":{{value}}}"""), "f"));

    [Theory]
    [InlineData("60", 60u)]
    [InlineData("60.0", 60u)]
    [InlineData("1e3", 1000u)]
    [InlineData("2147483647", 2147483647u)]
    [InlineData("2147483647.0", 2147483647u)]
    [InlineData("2147483648", null)]
    [InlineData("2147483648.0", null)]
    [InlineData("59.94", null)]
    [InlineData("\"60\"", null)]
    public void EngineSettings_video_numbers_count_when_whole_and_they_fit_an_int(string fps, uint? expected)
    {
        var video = EngineSettings.VideoFromJson(JsonNode.Parse(
            $$"""{"baseWidth":1920,"baseHeight":1080,"outputWidth":1280,"outputHeight":720.0,"fpsNumerator":{{fps}},"fpsDenominator":1}"""));

        Assert.Equal(expected, video?.FpsNumerator);
    }

    private CollectionStore CreateStore(Func<string?> build, string? path = null, string? backups = null, CollectionStoreOptions? options = null) =>
        CreateStore(build, action => action(), path, backups, options);

    private CollectionStore CreateStore(Func<string?> build, Action<Action> post, string? path = null, string? backups = null, CollectionStoreOptions? options = null)
    {
        var paths = Paths();
        return new CollectionStore(path ?? paths.Path, backups ?? paths.Backups, post, build, options);
    }

    private (string Path, string Backups) Paths() =>
        (Path.Combine(_directory, "scenes.json"), Path.Combine(_directory, "backups"));
}


