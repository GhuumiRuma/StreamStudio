using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Session;

/// <summary>Source requests: whether a source is showing, and still pictures of sources and scenes.</summary>
internal sealed partial class EngineSession
{
    internal const string ScreenshotFormat = "png";

    private void RegisterSources()
    {
        _router.Add("GetSourceActive", GetSourceActive);
        _router.AddAsync("GetSourceScreenshot", GetSourceScreenshotAsync);
    }

    private JsonNode? GetSourceActive(RequestArgs args)
    {
        using var source = args.Source("sourceName", "sourceUuid");
        ThrowUnlessInputOrScene(source);
        return new JsonObject { ["videoActive"] = Obs.obs_source_active(source), ["videoShowing"] = Obs.obs_source_showing(source) };
    }

    private static void ThrowUnlessInputOrScene(nint source)
    {
        var type = Obs.obs_source_get_type(source);
        if (type != ObsSourceType.Input && type != ObsSourceType.Scene)
        {
            throw new RequestFailure(EngineStatus.InvalidResourceType, "The specified source is not an input or a scene.");
        }
    }

    private async Task<JsonNode?> GetSourceScreenshotAsync(RequestArgs args)
    {
        using var source = args.Source("sourceName", "sourceUuid");
        var format = args.String("imageFormat");
        ThrowUnlessInputOrScene(source);
        if (!string.Equals(format, ScreenshotFormat, StringComparison.OrdinalIgnoreCase))
        {
            throw new RequestFailure(EngineStatus.InvalidRequestField, "Your specified image format is invalid or not supported by this system.");
        }

        var requestedWidth = args.Contains("imageWidth") ? (int)args.Number("imageWidth", 8, 4096) : 0;
        var requestedHeight = args.Contains("imageHeight") ? (int)args.Number("imageHeight", 8, 4096) : 0;
        if (args.Contains("imageCompressionQuality"))
        {
            args.Number("imageCompressionQuality", -1, 100);
        }

        var (width, height) = ScreenshotSize((int)Obs.obs_source_get_width(source), (int)Obs.obs_source_get_height(source), requestedWidth, requestedHeight);
        var image = width <= 0 || height <= 0 ? null : await SourceSnapshot.CaptureExactAsync(source, width, height);
        if (image is null)
        {
            throw new RequestFailure(EngineStatus.RequestProcessingFailed, "Failed to render screenshot.");
        }

        // Encoding is plain CPU work; doing it off the dispatcher keeps the engine answering other requests.
        var png = await Task.Run(() => PngEncoder.Encode(image.Width, image.Height, image.Rgba));
        return new JsonObject { ["imageData"] = "data:image/png;base64," + Convert.ToBase64String(png) };
    }

    /// <summary>
    /// The picture size obs-websocket would use: the source's own size, or the requested width and/or height (when
    /// only one is given the other keeps the source's shape).
    /// </summary>
    internal static (int Width, int Height) ScreenshotSize(int sourceWidth, int sourceHeight, int requestedWidth, int requestedHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            return (0, 0);
        }

        var aspect = (double)sourceWidth / sourceHeight;
        var width = sourceWidth;
        var height = sourceHeight;
        if (requestedWidth > 0)
        {
            width = requestedWidth;
            if (requestedHeight <= 0)
            {
                height = (int)(width / aspect);
            }
        }

        if (requestedHeight > 0)
        {
            height = requestedHeight;
            if (requestedWidth <= 0)
            {
                width = (int)(height * aspect);
            }
        }

        return (Math.Max(width, 1), Math.Max(height, 1));
    }
}
