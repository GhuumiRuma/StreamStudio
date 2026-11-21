using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using StreamStudio.Core.Settings;
using StreamStudio.Core.Storage;

namespace StreamStudio.Core.Tests.Settings;

/// <summary>
/// The camera window's settings: closed on her first camera in its default spot to begin with, everything about it kept
/// across a restart, and the limits that keep a damaged file from losing the window.
/// </summary>
public sealed class CameraWindowSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ss-settings-camerawindow-" + Guid.NewGuid().ToString("N"));

    private AppPaths Paths => AppPaths.ForRoot(_root);

    public void Dispose() { try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void A_new_install_starts_with_it_closed_on_her_first_camera_in_its_default_spot()
    {
        Paths.EnsureCreated();

        var window = new SettingsService(Paths, NullLogger<SettingsService>.Instance).Current.CameraWindow;

        Assert.False(window.Open);
        Assert.Null(window.Camera);
        Assert.False(window.WholePicture);
        Assert.Null(window.Placement);
    }

    [Theory]
    [InlineData("""{ "schemaVersion": 1, "videoEngine": "builtIn", "soundboardWindow": { "open": true, "boardId": "b2" } }""")]
    [InlineData("""{ "schemaVersion": 1, "videoEngine": "builtIn", "soundboardWindow": { "open": true, "boardId": "b2" }, "cameraWindow": null }""")]
    public void Settings_from_before_the_camera_window_get_it_closed_and_keep_everything_else(string json)
    {
        var service = Load(json);
        var settings = service.Current;

        Assert.Null(service.LoadWarning);
        Assert.False(settings.CameraWindow.Open);
        Assert.Null(settings.CameraWindow.Camera);
        Assert.False(settings.CameraWindow.WholePicture);
        Assert.Null(settings.CameraWindow.Placement);
        Assert.True(settings.SoundboardWindow.Open);
        Assert.Equal("b2", settings.SoundboardWindow.BoardId);
        Assert.True(settings.UsesBuiltInEngine());
    }

    [Fact]
    public void Everything_about_it_survives_a_restart()
    {
        var service = Load("""{ "schemaVersion": 1, "videoEngine": "builtIn" }""");

        service.Update(s =>
        {
            s.CameraWindow.Open = true;
            s.CameraWindow.Camera = "Cam Link 4K";
            s.CameraWindow.WholePicture = true;
            s.CameraWindow.Placement = new WindowPlacement { Left = -169, Top = -1800, Width = 1296, Height = 759 };
        });
        using var saved = JsonDocument.Parse(File.ReadAllText(Paths.SettingsFile));
        var window = Reload().Current.CameraWindow;

        var section = saved.RootElement.GetProperty("cameraWindow");
        Assert.Equal(["camera", "open", "placement", "wholePicture"], section.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.True(window.Open);
        Assert.Equal("Cam Link 4K", window.Camera);
        Assert.True(window.WholePicture);
        Assert.Equal((-169d, -1800d, 1296d, 759d), (window.Placement!.Left, window.Placement.Top, window.Placement.Width, window.Placement.Height));
        Assert.False(window.Placement.Maximized);
    }

    [Fact]
    public void A_camera_name_is_kept_exactly_as_the_engine_has_it()
    {
        // Source names can start or end with spaces, and it has to match the engine's name exactly.
        Assert.Equal("Cam Link 4K", Normalized("Cam Link 4K"));
        Assert.Equal(" Webcam ", Normalized(" Webcam "));
        Assert.Equal("📷 Face cam", Normalized("📷 Face cam"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void An_empty_camera_name_is_forgotten_so_her_first_camera_shows(string? camera)
    {
        Assert.Null(Normalized(camera));
    }

    [Fact]
    public void A_camera_name_longer_than_any_real_one_is_forgotten()
    {
        var longest = new string('c', CameraWindowSettings.MaxCameraNameLength);

        Assert.Equal(1024, CameraWindowSettings.MaxCameraNameLength);
        Assert.Equal(longest, Normalized(longest));
        Assert.Null(Normalized(longest + "c"));
    }

    [Theory]
    [InlineData(1e9, 0d, 1280d, 720d)]
    [InlineData(0d, -100001d, 1280d, 720d)]
    [InlineData(0d, 0d, 0d, 720d)]
    [InlineData(0d, 0d, 1280d, -5d)]
    [InlineData(0d, 0d, 200000d, 720d)]
    [InlineData(0d, 0d, 1280d, 100001d)]
    public void A_damaged_spot_is_forgotten_so_it_opens_in_its_default_spot(double left, double top, double width, double height)
    {
        var service = Load($$"""{ "schemaVersion": 1, "cameraWindow": { "open": true, "camera": "Webcam", "wholePicture": true, "placement": { "left": {{Json(left)}}, "top": {{Json(top)}}, "width": {{Json(width)}}, "height": {{Json(height)}} } } }""");

        var window = service.Current.CameraWindow;
        Assert.Null(service.LoadWarning);
        Assert.Null(window.Placement);
        Assert.True(window.Open);
        Assert.Equal("Webcam", window.Camera);
        Assert.True(window.WholePicture);
    }

    [Fact]
    public void Numbers_that_arent_numbers_are_forgotten()
    {
        foreach (var placement in new[]
        {
            new WindowPlacement { Left = double.NaN, Top = 0, Width = 1280, Height = 720 },
            new WindowPlacement { Left = 0, Top = double.NegativeInfinity, Width = 1280, Height = 720 },
            new WindowPlacement { Left = 0, Top = 0, Width = double.PositiveInfinity, Height = 720 },
            new WindowPlacement { Left = 0, Top = 0, Width = 1280, Height = double.NaN },
        })
        {
            var settings = new AppSettings { CameraWindow = new CameraWindowSettings { Placement = placement } };

            SettingsService.Normalize(settings);

            Assert.Null(settings.CameraWindow.Placement);
        }
    }

    [Fact]
    public void A_spot_on_her_screen_above_is_kept_and_never_maximized()
    {
        var service = Load("""{ "schemaVersion": 1, "cameraWindow": { "placement": { "left": -169, "top": -2160, "width": 540, "height": 480, "maximized": true } } }""");

        var placement = service.Current.CameraWindow.Placement!;
        Assert.Equal((-169d, -2160d, 540d, 480d), (placement.Left, placement.Top, placement.Width, placement.Height));
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void The_furthest_spot_and_the_biggest_size_still_count()
    {
        var service = Load("""{ "schemaVersion": 1, "cameraWindow": { "placement": { "left": -100000, "top": 100000, "width": 100000, "height": 1 } } }""");

        var placement = service.Current.CameraWindow.Placement!;
        Assert.Equal((-100000d, 100000d, 100000d, 1d), (placement.Left, placement.Top, placement.Width, placement.Height));
    }

    [Fact]
    public void Normalizing_twice_changes_nothing()
    {
        var settings = new AppSettings
        {
            CameraWindow = new CameraWindowSettings
            {
                Open = true,
                Camera = " Webcam ",
                WholePicture = true,
                Placement = new WindowPlacement { Left = 100, Top = -1800, Width = 1296, Height = 759, Maximized = true },
            },
        };

        SettingsService.Normalize(settings);
        SettingsService.Normalize(settings);

        var window = settings.CameraWindow;
        Assert.True(window.Open);
        Assert.Equal(" Webcam ", window.Camera);
        Assert.True(window.WholePicture);
        Assert.Equal((100d, -1800d, 1296d, 759d), (window.Placement!.Left, window.Placement.Top, window.Placement.Width, window.Placement.Height));
        Assert.False(window.Placement.Maximized);
    }

    private static string? Normalized(string? camera)
    {
        var settings = new AppSettings { CameraWindow = new CameraWindowSettings { Camera = camera } };
        SettingsService.Normalize(settings);
        return settings.CameraWindow.Camera;
    }

    private static string Json(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private SettingsService Reload() => new(Paths, NullLogger<SettingsService>.Instance);

    private SettingsService Load(string json)
    {
        var paths = Paths;
        paths.EnsureCreated();
        File.WriteAllText(paths.SettingsFile, json);
        return new SettingsService(paths, NullLogger<SettingsService>.Instance);
    }
}
