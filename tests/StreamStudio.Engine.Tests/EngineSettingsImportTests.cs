using System.Globalization;
using StreamStudio.Core.Engine.Import;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Tests;

/// <summary>The engine reads the picture and quality the app's OBS import writes into its settings file.</summary>
public sealed class EngineSettingsImportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ss-engine-tests", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
    private readonly VideoSettings _defaultVideo = new(1920, 1080, 1920, 1080, 30, 1);

    public EngineSettingsImportTests() => Directory.CreateDirectory(_directory);

    private string SettingsPath => Path.Combine(_directory, "engine-settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("nvenc", true, "Nvenc")]
    [InlineData("x264", true, "X264")]
    [InlineData(null, true, "Nvenc")]
    [InlineData(null, false, "X264")]
    public void Engine_reads_the_imported_picture_and_quality(string? encoder, bool nvencAvailable, string expected)
    {
        File.WriteAllText(SettingsPath, EngineSettingsFile.Merge(null, new ObsImportVideo(1920, 1080, 1280, 720, 60000, 1001), new ObsImportQuality(2500, 160, encoder)));

        var settings = EngineSettings.Load(SettingsPath, _defaultVideo);
        settings.SetEncoderDefaults(nvencAvailable);

        Assert.Equal(new VideoSettings(1920, 1080, 1280, 720, 60000, 1001), settings.Video);
        Assert.Equal(new StreamQuality(Enum.Parse<VideoEncoderChoice>(expected), 2500, 160), settings.Quality);
        Assert.Equal("Simple", settings.GetProfile("Output", "Mode"));
    }

    [Fact]
    public void Import_keeps_what_the_engine_saved_and_switches_to_simple_output()
    {
        var engine = EngineSettings.Load(SettingsPath, _defaultVideo);
        engine.SetMonitoringDevice(new MonitoringDevice("device-id", "Headphones"));
        engine.SetStudioMode(true);
        engine.SetProfileValue("Output", "Mode", "Advanced");
        engine.SetProfileValue("AdvOut", "Encoder", "obs_x264");
        engine.SetProfileValue("SimpleOutput", "VBitrate", "6000");

        File.WriteAllText(SettingsPath, EngineSettingsFile.Merge(File.ReadAllText(SettingsPath), null, new ObsImportQuality(4500, 160, "x264")));
        var loaded = EngineSettings.Load(SettingsPath, _defaultVideo);

        Assert.Equal(new MonitoringDevice("device-id", "Headphones"), loaded.MonitoringDevice);
        Assert.True(loaded.StudioMode);
        Assert.Equal(_defaultVideo, loaded.Video);
        Assert.Equal("obs_x264", loaded.GetProfileValue("AdvOut", "Encoder"));
        Assert.Equal("Simple", loaded.GetProfile("Output", "Mode"));
        Assert.Equal(new StreamQuality(VideoEncoderChoice.X264, 4500, 160), loaded.Quality);
    }
}
