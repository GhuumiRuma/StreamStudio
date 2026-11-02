using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Session;

/// <summary>
/// TikTok's own picture: where each item sits on each scene's 1080x1920 TikTok picture and whether it shows there, a
/// preview of it for arranging, and a second stream that sends it to the relay next to the normal one.
/// </summary>
internal sealed partial class EngineSession
{
    private const string TikTokCategory = "tiktok";
    private const string TikTokFallback = "so TikTok shows the middle of your Twitch picture instead, including any chat in it.";

    /// <summary>Set to 1 (tests only) to let the app take pictures of TikTok's picture.</summary>
    internal const string TikTokTestHooksVariable = "STREAMSTUDIO_TEST_TIKTOK_HOOKS";

    private readonly VerticalPicture _verticalPicture = new();
    private VerticalOutput? _vertical;
    private VerticalStreamPlan? _tiktokStream;
    private string? _tiktokPreviewUuid;
    private nint _tiktokPreviewTwin;
    private bool _tiktokSyncQueued;

    private void RegisterTikTok()
    {
        _router.Add(EngineProtocol.GetTikTokLayout, GetTikTokLayout, RouteFlags.Hidden);
        _router.Add(EngineProtocol.SetTikTokLayout, SetTikTokLayout, RouteFlags.Mutates | RouteFlags.Hidden);
        _router.Add(EngineProtocol.SetTikTokStream, SetTikTokStream, RouteFlags.Hidden);
        _router.Add(EngineProtocol.SetTikTokPreview, SetTikTokPreview, RouteFlags.Hidden);
        _router.Add(EngineProtocol.SetTikTokChat, SetTikTokChat, RouteFlags.Hidden);
        _router.Add(EngineProtocol.GetTikTokChat, GetTikTokChat, RouteFlags.Hidden);
        if (string.Equals(Environment.GetEnvironmentVariable(TikTokTestHooksVariable), "1", StringComparison.Ordinal))
        {
            _router.AddAsync(EngineProtocol.TestTikTokScreenshot, TestTikTokScreenshotAsync, RouteFlags.Hidden);
        }
    }

    // --- Chat ------------------------------------------------------------------------------------------------

    private JsonNode? SetTikTokChat(RequestArgs args)
    {
        var (port, chat) = ReadTikTokChat(args);
        if (_verticalPicture.SetChat(port, chat))
        {
            RequestTikTokSync();
        }

        return null;
    }

    internal static (int OverlayPort, VerticalPicture.ChatArea? OverlayChat) ReadTikTokChat(RequestArgs args)
    {
        var port = (int)args.Long("overlayPort", 0, 65535);
        if (args.OptionalObject("overlayChat") is not { } value)
        {
            return (port, null);
        }

        var area = new RequestArgs(value);
        return (port, new VerticalPicture.ChatArea(
            area.Number("x", -100_000, 100_000),
            area.Number("y", -100_000, 100_000),
            area.Number("width", 0, 100_000),
            area.Number("height", 0, 100_000),
            area.Number("rotation", -100_000, 100_000)));
    }

    private JsonNode? GetTikTokChat(RequestArgs args)
    {
        var chatBoxes = new JsonArray();
        if (_collection is { } collection)
        {
            foreach (var scene in collection.Scenes)
            {
                VerticalPicture.AddChatBoxes(scene, chatBoxes);
            }
        }

        return new JsonObject { ["chatBoxes"] = chatBoxes };
    }

    /// <summary>Tests only: a picture of a scene's TikTok picture as it is now.</summary>
    private async Task<JsonNode?> TestTikTokScreenshotAsync(RequestArgs args)
    {
        var width = args.Contains("imageWidth") ? (int)args.Long("imageWidth", 8, VerticalPicture.Width) : VerticalPicture.Width / 2;
        var height = (int)Math.Round(width * (double)VerticalPicture.Height / VerticalPicture.Width);
        SourceRef twin;
        using (var scene = args.Scene())
        {
            var picture = _verticalPicture.Get(scene);
            _verticalPicture.SyncAll();
            twin = new SourceRef(picture == 0 ? 0 : Obs.obs_source_get_ref(picture));
        }

        using (twin)
        {
            if (twin.IsNull)
            {
                throw new RequestFailure(EngineStatus.RequestProcessingFailed, "That scene's TikTok picture couldn't be made.");
            }

            var image = await SourceSnapshot.CaptureExactAsync(twin, width, height);
            PruneTikTok();
            if (image is null)
            {
                throw new RequestFailure(EngineStatus.RequestProcessingFailed, "Failed to render screenshot.");
            }

            var png = await Task.Run(() => PngEncoder.Encode(image.Width, image.Height, image.Rgba));
            return new JsonObject
            {
                ["imageData"] = "data:image/png;base64," + Convert.ToBase64String(png),
                ["width"] = image.Width,
                ["height"] = image.Height,
            };
        }
    }

    // --- Arranging -------------------------------------------------------------------------------------------

    private JsonNode? GetTikTokLayout(RequestArgs args)
    {
        using var scene = args.Scene2();
        return VerticalPicture.Layout(scene);
    }

    private JsonNode? SetTikTokLayout(RequestArgs args)
    {
        using var scene = args.Scene2();
        VerticalPicture.Apply(scene, args.Array("items"));
        var source = Obs.obs_scene_get_source(scene);
        Raise(EngineProtocol.TikTokLayoutChanged, () => new JsonObject
        {
            ["sceneName"] = ObsObjects.Name(source),
            ["sceneUuid"] = ObsObjects.Uuid(source),
        });
        return VerticalPicture.Layout(scene);
    }

    private JsonNode? SetTikTokPreview(RequestArgs args)
    {
        string? uuid = null;
        if (args.Bool("enabled"))
        {
            using var scene = args.Scene();
            uuid = ObsObjects.Uuid(scene);
        }

        if (uuid != _tiktokPreviewUuid)
        {
            // Between the normal picture and a TikTok one, the preview changes shape.
            var reshape = (_tiktokPreviewUuid is null) != (uuid is null);
            _tiktokPreviewUuid = uuid;
            if (reshape)
            {
                RecreateRenderer();
            }
            else
            {
                ApplyTikTokPreview();
            }

            PruneTikTok();
        }

        return new JsonObject { ["width"] = _renderer?.Width ?? 0, ["height"] = _renderer?.Height ?? 0 };
    }

    /// <summary>The scene whose TikTok picture the preview shows, or 0 when it shows the normal picture.</summary>
    private nint TikTokPreviewScene()
    {
        if (_tiktokPreviewUuid is not { } uuid || _collection is not { } collection)
        {
            return 0;
        }

        foreach (var scene in collection.Scenes)
        {
            if (SceneCollection.UuidOf(scene) == uuid)
            {
                return scene;
            }
        }

        return 0;
    }

    /// <summary>Points the preview at the TikTok picture it should show, or back at the normal picture if that scene is gone.</summary>
    private void ApplyTikTokPreview()
    {
        if (_tiktokPreviewUuid is null)
        {
            return;
        }

        var scene = TikTokPreviewScene();
        if (scene == 0)
        {
            // That scene was removed: back to the normal picture.
            _tiktokPreviewUuid = null;
            RecreateRenderer();
            return;
        }

        var twin = _verticalPicture.Get(scene);
        if (twin == _tiktokPreviewTwin || _renderer is not { } renderer)
        {
            return;
        }

        if (twin != 0 && _tiktokPreviewTwin != 0)
        {
            _tiktokPreviewTwin = twin;
            renderer.SetSource(twin);
        }
        else
        {
            RecreateRenderer();
        }
    }

    // --- Keeping the pictures up to date ---------------------------------------------------------------------

    /// <summary>Brings TikTok's pictures up to date once the current changes are done (a drag sends many).</summary>
    private void RequestTikTokSync()
    {
        if (_tiktokSyncQueued || _verticalPicture.Count == 0 || _shuttingDown)
        {
            return;
        }

        _tiktokSyncQueued = true;
        _dispatcher.Post(_ =>
        {
            _tiktokSyncQueued = false;
            if (_initialized && !_shuttingDown)
            {
                _verticalPicture.SyncAll();
                ApplyTikTokPreview();
            }
        }, null);
    }

    /// <summary>Lets go of the TikTok pictures nothing shows: only the one on the air and the one in the preview are kept.</summary>
    private void PruneTikTok()
    {
        var program = _vertical is not null ? _collection?.Program ?? 0 : 0;
        _verticalPicture.Prune([program, TikTokPreviewScene()]);
    }

    /// <summary>TikTok follows a scene change the way Twitch does: at once for a cut, otherwise with a fade as long.</summary>
    private void ShowTikTokProgram(nint scene)
    {
        if (_vertical is { } vertical && _collection is { } collection)
        {
            vertical.Show(_verticalPicture.Get(scene), collection.LastSwitchInstant, collection.TransitionDurationMs);
        }

        PruneTikTok();
    }

    // --- Streaming -------------------------------------------------------------------------------------------

    private JsonNode? SetTikTokStream(RequestArgs args)
    {
        var plan = args.Bool("enabled") ? ReadTikTokStream(args) : null;
        var changed = plan != _tiktokStream;
        _tiktokStream = plan;
        if (plan is null || changed)
        {
            // A new size, speed or encoder only takes effect with a fresh start.
            StopVertical();
        }

        if (plan is not null && _stream is { IsActive: true })
        {
            StartVertical();
        }

        return new JsonObject { ["active"] = _vertical is not null };
    }

    internal static VerticalStreamPlan ReadTikTokStream(RequestArgs args)
    {
        var key = args.String("key");
        var width = (int)args.Long("width", 144, VerticalPicture.Width);
        var height = (int)args.Long("height", 256, VerticalPicture.Height);
        if (width % 2 != 0 || height % 2 != 0)
        {
            throw new RequestFailure(EngineStatus.RequestFieldOutOfRange, "TikTok's picture needs an even width and height.");
        }

        var bitrate = (int)args.Long("bitrateKbps", 500, 20000);
        var maxFps = args.Contains("maxFps") ? (int)args.Long("maxFps", 1, 240) : 0;
        var encoder = !args.Contains("encoder") ? VideoEncoderChoice.Auto : args.String("encoder") switch
        {
            "auto" => VideoEncoderChoice.Auto,
            "nvenc" => VideoEncoderChoice.Nvenc,
            "x264" => VideoEncoderChoice.X264,
            _ => throw new RequestFailure(EngineStatus.RequestFieldOutOfRange, "TikTok's encoder must be auto, nvenc or x264."),
        };
        RelayService.RegisterSecret(key);
        return new VerticalStreamPlan(key, width, height, bitrate, maxFps, encoder);
    }

    /// <summary>Starts TikTok's own stream next to the normal one, when it's wanted and isn't already on.</summary>
    private void StartVertical()
    {
        if (_vertical is not null || _tiktokStream is not { } plan || _stream is not { } main || _collection is not { } collection
            || string.IsNullOrEmpty(_streamServer))
        {
            return;
        }

        var vertical = new VerticalOutput();
        vertical.Changed += e => _dispatcher.Post(_ => OnVerticalEvent(vertical, e), null);
        _vertical = vertical;
        string? error;
        bool started;
        try
        {
            started = vertical.Start(plan, _streamServer, main, _verticalPicture.Get(collection.Program), Runtime.EncoderTypes, out error);
        }
        catch (Exception ex)
        {
            EngineLog.Current.Error(TikTokCategory, "Starting TikTok's own stream threw.", ex);
            started = false;
            error = null;
        }

        if (!started)
        {
            _vertical = null;
            vertical.Dispose();
            PruneTikTok();
            EngineLog.Current.Warn(TikTokCategory, $"TikTok's own stream didn't start: {error ?? "unknown error"}");
            Notice(NoticeWarning, "TikTok's own picture couldn't start, " + TikTokFallback);
            return;
        }

        EngineLog.Current.Info(TikTokCategory, $"TikTok's own stream is on: {plan}");
    }

    private void StopVertical()
    {
        if (_vertical is not { } vertical)
        {
            return;
        }

        _vertical = null;
        vertical.Dispose();
        PruneTikTok();
        EngineLog.Current.Info(TikTokCategory, "TikTok's own stream is off.");
    }

    private void OnVerticalEvent(VerticalOutput vertical, StreamOutputEvent e)
    {
        if (_shuttingDown || !ReferenceEquals(vertical, _vertical) || e.Kind != StreamOutputEventKind.Stopped)
        {
            return;
        }

        StopVertical();
        if (e.Code != ObsConst.OutputSuccess)
        {
            Notice(NoticeWarning, $"TikTok's own picture stopped ({StreamOutput.DescribeStopCode(e.Code)}). Stream Studio is starting it again.");
        }
    }
}
