using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Preview;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Spike;

internal sealed partial class SpikeRunner
{
    /// <summary>color_source's "color" is 0xAABBGGRR: this is RGB(16, 32, 80), a dark blue.</summary>
    private const long BackgroundColor = 0xFF502010;

    private nint _scene;
    private nint _browser;
    private nint _text;
    private string? _previewName;
    private PreviewMemory? _previewMemory;
    private PreviewRenderer? _renderer;
    private PreviewProbe? _probe;

    // --- Step 3: a scene with a colour, text and a web page, and the live preview ---------------------------

    private async Task BuildSceneAsync()
    {
        _scene = Obs.obs_scene_create("Engine check");
        if (_scene == 0)
        {
            throw new InvalidOperationException("The scene couldn't be created.");
        }

        Obs.obs_set_output_source(0, Obs.obs_scene_get_source(_scene));

        var background = CreateSource("color_source", "Background", isPrivate: false, settings =>
        {
            Obs.obs_data_set_int(settings, "color", BackgroundColor);
            Obs.obs_data_set_int(settings, "width", 1920);
            Obs.obs_data_set_int(settings, "height", 1080);
        });
        AddItem(background, 0, 0);
        Obs.obs_source_release(background);

        var page = _config.Page ?? Path.Combine(ObsRuntime.EngineDirectory, "Spike", "spike.html");
        _browser = CreateSource("browser_source", "Engine check page", isPrivate: false, settings =>
        {
            Obs.obs_data_set_bool(settings, "is_local_file", true);
            Obs.obs_data_set_string(settings, "local_file", page);
            Obs.obs_data_set_int(settings, "width", 1280);
            Obs.obs_data_set_int(settings, "height", 720);
            Obs.obs_data_set_bool(settings, "fps_custom", true);
            Obs.obs_data_set_int(settings, "fps", 30);
            // The page's sound goes into the engine (and the stream), never straight to the speakers.
            Obs.obs_data_set_bool(settings, "reroute_audio", true);
            Obs.obs_data_set_string(settings, "css", string.Empty);
        });
        AddItem(_browser, 320, 180);

        _text = CreateSource("text_gdiplus", "Title", isPrivate: false, settings =>
        {
            Obs.obs_data_set_string(settings, "text", "Stream Studio built-in engine");
            Obs.obs_data_set_int(settings, "color", 0xFFFFFF);
            var font = Obs.obs_data_create();
            Obs.obs_data_set_string(font, "face", "Segoe UI");
            Obs.obs_data_set_int(font, "size", 72);
            Obs.obs_data_set_string(font, "style", "Regular");
            Obs.obs_data_set_int(font, "flags", 0);
            Obs.obs_data_set_obj(settings, "font", font);
            Obs.obs_data_release(font);
        });
        AddItem(_text, 40, 40);

        StartPreview();
        await CheckBrowserAsync();
        await CheckTextAsync();
        await CheckAudioAsync();
        await CheckPreviewAsync();
    }

    private static nint CreateSource(string unversionedId, string? name, bool isPrivate, Action<nint> configure)
    {
        var id = ObsRuntime.LatestInputType(unversionedId) ?? throw new InvalidOperationException($"There is no {unversionedId} source type.");
        var settings = Obs.obs_data_create();
        try
        {
            configure(settings);
            var source = isPrivate
                ? Obs.obs_source_create_private(id, name, settings)
                : Obs.obs_source_create(id, name ?? unversionedId, settings, 0);
            return source != 0 ? source : throw new InvalidOperationException($"The {id} source couldn't be created.");
        }
        finally
        {
            Obs.obs_data_release(settings);
        }
    }

    private unsafe nint AddItem(nint source, float x, float y)
    {
        var item = Obs.obs_scene_add(_scene, source);
        if (item == 0)
        {
            throw new InvalidOperationException("A source couldn't be added to the scene.");
        }

        ObsTransformInfo info;
        Obs.obs_sceneitem_get_info2(item, &info);
        info.Pos = new Vec2(x, y);
        Obs.obs_sceneitem_set_info2(item, &info);
        return item;
    }

    private unsafe void StartPreview()
    {
        const int width = PreviewBufferLayout.DefaultCapacityWidth;
        const int height = PreviewBufferLayout.DefaultCapacityHeight;
        _previewName = string.Create(CultureInfo.InvariantCulture, $"Local\\StreamStudio.Spike.{Environment.ProcessId}");
        var length = PreviewBufferLayout.TotalSize(width, height);
        _previewMemory = PreviewMemory.CreateNew(_previewName, length);
        var writer = new PreviewBufferWriter(_previewMemory.Pointer, _previewMemory.Length, width, height);

        ObsVideoInfo video;
        if (!Obs.obs_get_video_info(&video))
        {
            throw new InvalidOperationException("libobs has no video settings.");
        }

        _renderer = new PreviewRenderer(writer, video, 30);
        _renderer.Start();
        _probe = new PreviewProbe(_previewName, length);
    }

    private async Task CheckBrowserAsync()
    {
        var watch = Stopwatch.StartNew();
        SnapshotImage? image = null;
        double opaque = 0;
        double lit = 0;
        while (watch.Elapsed < TimeSpan.FromSeconds(20))
        {
            image = await SourceSnapshot.CaptureAsync(_browser, 640, 360);
            if (image is not null)
            {
                opaque = ImageChecks.Fraction(image, ImageChecks.IsOpaque);
                lit = ImageChecks.Fraction(image, ImageChecks.IsNotBlack);
                if (opaque > 0.9 && lit > 0.9)
                {
                    break;
                }
            }

            await Task.Delay(500);
        }

        var readyMs = watch.Elapsed.TotalMilliseconds;
        if (image is not null)
        {
            SavePng("browser.png", image);
        }

        var helpers = _cpu!.BrowserProcesses();
        var helperCount = helpers.Count;
        helpers.ForEach(p => p.Dispose());
        _report["browser"] = new JsonObject
        {
            ["readyMs"] = Number(readyMs, 0),
            ["opaque"] = Number(opaque, 3),
            ["notBlack"] = Number(lit, 3),
            ["helperProcesses"] = helperCount,
        };
        Check("A web page shows in a browser source (obs-browser in Stream Studio's own host)", opaque > 0.9 && lit > 0.9,
            image is null
                ? "The browser source drew nothing in 20 s."
                : $"Ready after {Text(readyMs / 1000, "0.0")} s: {Percent(opaque)} opaque, {Percent(lit)} not black, {helperCount} web page helper process(es).");
    }

    private async Task CheckTextAsync()
    {
        SnapshotImage? image = null;
        for (var attempt = 0; attempt < 10 && image is null; attempt++)
        {
            image = await SourceSnapshot.CaptureAsync(_text, 960, 270);
            if (image is null)
            {
                await Task.Delay(200);
            }
        }

        var lettering = image is null ? 0 : ImageChecks.Fraction(image, ImageChecks.IsOpaque);
        if (image is not null)
        {
            SavePng("text.png", image);
        }

        Check("Text shows", lettering is > 0.01 and < 0.9,
            image is null
                ? "The text source drew nothing."
                : $"{Obs.obs_source_get_width(_text)}x{Obs.obs_source_get_height(_text)} px, {Percent(lettering)} of it lettering.");
    }

    private async Task CheckAudioAsync()
    {
        using var meter = new LevelProbe(_browser);
        await Task.Delay(TimeSpan.FromSeconds(3));
        var peak = meter.PeakDb;
        _report["audio"] = new JsonObject { ["browserPeakDb"] = Number(peak), ["levelUpdates"] = meter.Updates };
        Check("The web page's sound reaches the engine", peak > -30,
            $"Loudest peak {Text(peak, "0.0")} dBFS in 3 s ({meter.Updates} level updates); the page's 440 Hz test tone should be about -14 dBFS.");
    }

    private async Task CheckPreviewAsync()
    {
        var probe = _probe!;
        var watch = Stopwatch.StartNew();
        SnapshotImage? first;
        while ((first = probe.LatestFrame()) is null && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Task.Delay(100);
        }

        if (first is null)
        {
            Check("The live preview reaches shared memory", false, "No preview frame arrived within 5 s.");
            return;
        }

        await Task.Delay(500);
        var second = probe.LatestFrame()!;
        SavePng("preview.png", second);
        var corner = ImageChecks.PixelAt(second, 8, 8);
        var lit = ImageChecks.Fraction(second, ImageChecks.IsNotBlack);
        var changed = ImageChecks.ChangedFraction(first, second);
        var sized = second.Width == PreviewBufferLayout.DefaultCapacityWidth && second.Height == PreviewBufferLayout.DefaultCapacityHeight;
        Check("The live preview reaches shared memory", sized && ImageChecks.IsNear(corner, 16, 32, 80, 8) && lit > 0.9 && changed > 0.001,
            $"{second.Width}x{second.Height}; background pixel ({corner.R}, {corner.G}, {corner.B}), expected (16, 32, 80); "
            + $"{Percent(lit)} not black; {Percent(changed, "0.0")} of the picture changed in half a second (the page animates).");
    }

    private static string Percent(double fraction, string format = "0") => Text(fraction * 100, format) + "%";
}
