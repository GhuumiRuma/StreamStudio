using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Contracts.Sources;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;

namespace StreamStudio.Engine.Frontend;

/// <summary>
/// TikTok's own picture. Each scene TikTok shows gets a private 1080x1920 twin scene holding the same sources, placed
/// the way the owner arranged them for TikTok or, until she does, exactly where the old centre crop showed them.
/// Arrangements live in each item's private settings, so they're saved (and undone) with her scenes. Twins are only
/// made for the scenes in use (the one TikTok is showing and the one being previewed), and are never listed, saved or
/// announced. Chat from other sites stays off TikTok (its rules for going live don't allow it) unless she chose to show
/// it there: chat boxes from other sites are hidden, also inside scenes in scenes and groups, and Stream Studio's own
/// overlay shows there without its chat box. Use on the dispatcher thread.
/// </summary>
internal sealed unsafe class VerticalPicture : IDisposable
{
    public const int Width = 1080;
    public const int Height = 1920;

    /// <summary>The key of an item's TikTok arrangement in its private settings: {transform?, shown?}.</summary>
    public const string SettingsKey = EngineProtocol.TikTokArrangementKey;

    private const string Category = "tiktok";

    /// <summary>The id the whole-picture item is tracked under; it has no item of its own in the normal scene.</summary>
    private const long WholePictureId = -1;

    /// <summary>OBS_ALIGN_LEFT | OBS_ALIGN_TOP.</summary>
    private const uint AlignTopLeft = 5;

    /// <summary>How deep scenes in scenes are followed to keep chat off TikTok.</summary>
    private const int MaxDepth = 8;

    private static readonly string[] CropKeys = ["cropLeft", "cropRight", "cropTop", "cropBottom"];

    private readonly Dictionary<nint, Twin> _twins = [];
    private int _overlayPort;
    private ChatArea? _overlayChat;

    /// <summary>How many scenes have a TikTok picture right now.</summary>
    public int Count => _twins.Count;

    /// <summary>
    /// Where an item of the normal picture lands on the TikTok picture by default: the relay's old centre crop (scaled
    /// until it covers 1080x1920, then the middle). Matches ObsVerticalLayout.FromLandscape in the app.
    /// </summary>
    public static ObsTransformInfo FromLandscape(in ObsTransformInfo info, double canvasWidth, double canvasHeight)
    {
        var w = canvasWidth > 0 ? canvasWidth : 1920;
        var h = canvasHeight > 0 ? canvasHeight : 1080;
        var factor = Math.Max(Width / w, Height / h);
        var offsetX = (w - (Width / factor)) / 2;
        var offsetY = (h - (Height / factor)) / 2;
        var result = info;
        result.Pos = new Vec2((float)((info.Pos.X - offsetX) * factor), (float)((info.Pos.Y - offsetY) * factor));
        result.Scale = new Vec2((float)(info.Scale.X * factor), (float)(info.Scale.Y * factor));
        result.Bounds = new Vec2((float)(info.Bounds.X * factor), (float)(info.Bounds.Y * factor));
        return result;
    }

    /// <summary>The normal picture's size, which the default placement depends on.</summary>
    public static (double Width, double Height) CanvasSize()
    {
        ObsVideoInfo info;
        return Obs.obs_get_video_info(&info) && info.BaseWidth > 0 && info.BaseHeight > 0
            ? (info.BaseWidth, info.BaseHeight)
            : (1920, 1080);
    }

    // --- Arrangements ----------------------------------------------------------------------------------------

    /// <summary>
    /// An item's TikTok arrangement: its own place there (null = follows the normal picture) and whether she chose to
    /// show it there (null = she didn't choose: it shows, unless it's a chat box from another site).
    /// </summary>
    internal readonly record struct Arrangement(JsonElement? Transform, bool? Shown)
    {
        public static Arrangement Default { get; } = new(null, null);

        public bool HasCrop => Transform is { } t && Array.Exists(CropKeys, key => t.TryGetProperty(key, out _));

        /// <summary>Whether the item shows on TikTok. TikTok's rules for going live don't allow chat from other sites.</summary>
        public bool ShownFor(bool chatBox) => Shown ?? !chatBox;
    }

    /// <summary>The arrangement as saved in the item's private settings, or null when it has none.</summary>
    internal static string? ReadJson(nint item)
    {
        using var settings = new DataRef(Obs.obs_sceneitem_get_private_settings(item));
        if (settings.IsNull)
        {
            return null;
        }

        using var value = new DataRef(Obs.obs_data_get_obj(settings, SettingsKey));
        return value.IsNull ? null : Utf8.ReadOrNull(Obs.obs_data_get_json(value));
    }

    /// <summary>Reads a saved arrangement; anything unreadable counts as "follows the normal picture".</summary>
    internal static Arrangement Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Arrangement.Default;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Arrangement.Default;
            }

            JsonElement? transform = root.TryGetProperty("transform", out var t) && t.ValueKind == JsonValueKind.Object ? t.Clone() : null;
            bool? shown = root.TryGetProperty("shown", out var s) ? s.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null,
            } : null;
            return new Arrangement(transform, shown);
        }
        catch (JsonException)
        {
            return Arrangement.Default;
        }
    }

    /// <summary>The JSON saved for an arrangement, or null when there's nothing to save.</summary>
    internal static JsonObject? ToJson(JsonObject? transform, bool? shown)
    {
        if (transform is null && shown is null)
        {
            return null;
        }

        var value = new JsonObject();
        if (transform is not null)
        {
            value["transform"] = transform;
        }

        if (shown is { } chosen)
        {
            value["shown"] = chosen;
        }

        return value;
    }

    /// <summary>
    /// What to save for a request to show or hide an item on TikTok. Hiding is always saved (as the import saves it, so
    /// hiding a chat box again after showing it doesn't look like a change of hers on the next import); showing is saved
    /// only for a chat box from another site, which TikTok otherwise doesn't show.
    /// </summary>
    internal static bool? Choice(bool shown, bool chatBox) => shown ? (chatBox ? true : null) : false;

    /// <summary>Saves an arrangement in the item's private settings (or removes it when there's nothing to save).</summary>
    internal static void Write(nint item, JsonObject? transform, bool? shown)
    {
        using var settings = new DataRef(Obs.obs_sceneitem_get_private_settings(item));
        if (settings.IsNull)
        {
            return;
        }

        if (ToJson(transform, shown) is not { } value)
        {
            Obs.obs_data_erase(settings, SettingsKey);
            return;
        }

        using var data = new DataRef(Obs.obs_data_create_from_json(value.ToJsonString()));
        if (!data.IsNull)
        {
            Obs.obs_data_set_obj(settings, SettingsKey, data);
        }
    }

    /// <summary>Saves a whole arrangement as read by <see cref="ReadJson"/> (or removes it when there's none).</summary>
    internal static void WriteJson(nint item, string? json)
    {
        using var settings = new DataRef(Obs.obs_sceneitem_get_private_settings(item));
        if (settings.IsNull)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            Obs.obs_data_erase(settings, SettingsKey);
            return;
        }

        using var data = new DataRef(Obs.obs_data_create_from_json(json));
        if (!data.IsNull)
        {
            Obs.obs_data_set_obj(settings, SettingsKey, data);
        }
    }

    /// <summary>Copies an item''s arrangement to another item (a duplicate shows in the same place on TikTok).</summary>
    internal static void Copy(nint from, nint to)
    {
        using var source = new DataRef(Obs.obs_sceneitem_get_private_settings(from));
        using var target = new DataRef(Obs.obs_sceneitem_get_private_settings(to));
        if (source.IsNull || target.IsNull)
        {
            return;
        }

        using var value = new DataRef(Obs.obs_data_get_obj(source, SettingsKey));
        if (value.IsNull)
        {
            Obs.obs_data_erase(target, SettingsKey);
            return;
        }

        using var copy = new DataRef(Obs.obs_data_create_from_json(Utf8.Read(Obs.obs_data_get_json(value))));
        if (!copy.IsNull)
        {
            Obs.obs_data_set_obj(target, SettingsKey, copy);
        }
    }

    /// <summary>
    /// The arrangement saved for a transform: every field but the crop, which is only kept when it was arranged
    /// (otherwise the TikTok picture keeps following the normal picture's crop).
    /// </summary>
    internal static JsonObject Stored(in ObsTransformInfo info, in ObsSceneItemCrop crop, bool includeCrop)
    {
        var transform = new JsonObject
        {
            ["positionX"] = info.Pos.X,
            ["positionY"] = info.Pos.Y,
            ["rotation"] = info.Rot % 360f,
            ["scaleX"] = info.Scale.X,
            ["scaleY"] = info.Scale.Y,
            ["alignment"] = info.Alignment,
            ["boundsType"] = ObsNames.Bounds(info.BoundsType),
            ["boundsAlignment"] = info.BoundsAlignment,
            ["cropToBounds"] = info.CropToBounds != 0,
        };

        // obs-websocket only takes bounds of at least 1; smaller ones mean "no bounds" and needn't be kept.
        if (info.Bounds.X >= 1 && info.Bounds.Y >= 1)
        {
            transform["boundsWidth"] = info.Bounds.X;
            transform["boundsHeight"] = info.Bounds.Y;
        }

        if (includeCrop)
        {
            transform["cropLeft"] = crop.Left;
            transform["cropRight"] = crop.Right;
            transform["cropTop"] = crop.Top;
            transform["cropBottom"] = crop.Bottom;
        }

        return transform;
    }

    /// <summary>Where an item shows on the TikTok picture: its own arrangement over the default placement.</summary>
    internal static void Effective(nint item, JsonElement? arranged, double canvasWidth, double canvasHeight, out ObsTransformInfo info, out ObsSceneItemCrop crop)
    {
        ObsTransformInfo main;
        ObsSceneItemCrop mainCrop;
        Obs.obs_sceneitem_get_info2(item, &main);
        Obs.obs_sceneitem_get_crop(item, &mainCrop);
        info = FromLandscape(main, canvasWidth, canvasHeight);
        crop = mainCrop;
        if (arranged is not { } transform)
        {
            return;
        }

        var source = Obs.obs_sceneitem_get_source(item);
        var custom = info;
        var customCrop = crop;
        try
        {
            TransformArgs.Apply(new RequestArgs(transform), ref custom, ref customCrop,
                Obs.obs_source_get_width(source), Obs.obs_source_get_height(source), out _, out _);
            info = custom;
            crop = customCrop;
        }
        catch (RequestFailure ex)
        {
            // A saved value that no longer fits (the source changed size): show the default placement instead.
            EngineLog.Current.Warn(Category, $"An item's TikTok arrangement couldn't be used: {ex.Message}");
        }
    }

    // --- Requests ------------------------------------------------------------------------------------------

    /// <summary>A scene's TikTok picture as EngineGetTikTokLayout returns it.</summary>
    public static JsonObject Layout(nint scene)
    {
        var (canvasWidth, canvasHeight) = CanvasSize();
        var items = ObsEnum.SceneItems(scene);
        try
        {
            var list = new JsonArray();
            var wholePicture = false;
            foreach (var item in items)
            {
                wholePicture |= Obs.obs_sceneitem_is_group(item);
                var arrangement = Parse(ReadJson(item));
                Effective(item, arrangement.Transform, canvasWidth, canvasHeight, out var info, out var crop);
                var source = Obs.obs_sceneitem_get_source(item);
                var chatBox = IsChatBox(source);
                list.Add((JsonNode)new JsonObject
                {
                    ["sceneItemId"] = Obs.obs_sceneitem_get_id(item),
                    ["sourceName"] = ObsObjects.Name(source),
                    ["sceneItemEnabled"] = Obs.obs_sceneitem_visible(item),
                    ["shown"] = arrangement.ShownFor(chatBox),
                    ["chat"] = chatBox,
                    ["custom"] = arrangement.Transform is not null,
                    ["sceneItemTransform"] = ObsObjects.Transform(info, crop, Obs.obs_source_get_width(source), Obs.obs_source_get_height(source)),
                });
            }

            return new JsonObject
            {
                ["canvasWidth"] = Width,
                ["canvasHeight"] = Height,
                ["wholePicture"] = wholePicture,
                ["items"] = list,
            };
        }
        finally
        {
            ObsEnum.DisposeAll(items);
        }
    }

    /// <summary>
    /// EngineSetTikTokLayout's changes to a scene's items: per item, <c>reset</c> (follow the normal picture again),
    /// then <c>shown</c>, then <c>sceneItemTransform</c> over where the item is now. Every change is checked before
    /// any is saved, so a bad one changes nothing.
    /// </summary>
    public static void Apply(nint scene, JsonElement changes)
    {
        var (canvasWidth, canvasHeight) = CanvasSize();
        var pending = new List<(SceneItemRef Item, JsonObject? Transform, bool? Shown)>();
        try
        {
            foreach (var change in changes.EnumerateArray())
            {
                if (change.ValueKind != JsonValueKind.Object)
                {
                    throw new RequestFailure(EngineStatus.InvalidRequestFieldType, "Each of the `items` must be an object.");
                }

                var args = new RequestArgs(change);
                var id = args.Long("sceneItemId", 0);
                var handle = Obs.obs_scene_find_sceneitem_by_id(scene, id);
                if (handle == 0)
                {
                    throw new RequestFailure(EngineStatus.ResourceNotFound,
                        $"No scene items were found in scene `{ObsObjects.Name(Obs.obs_scene_get_source(scene))}` with the ID `{id}`.");
                }

                Obs.obs_sceneitem_addref(handle);
                var item = new SceneItemRef(handle);
                pending.Add((item, null, null));

                var arrangement = Parse(ReadJson(item));
                if (args.OptionalBool("reset") == true)
                {
                    arrangement = arrangement with { Transform = null };
                }

                var shown = args.OptionalBool("shown") is { } wantShown
                    ? Choice(wantShown, IsChatBox(Obs.obs_sceneitem_get_source(item)))
                    : arrangement.Shown;
                JsonObject? transform = arrangement.Transform is { } kept ? JsonNode.Parse(kept.GetRawText()) as JsonObject : null;
                if (args.OptionalObject("sceneItemTransform", allowEmpty: true) is { } requested)
                {
                    Effective(item, arrangement.Transform, canvasWidth, canvasHeight, out var info, out var crop);
                    var source = Obs.obs_sceneitem_get_source(item);
                    TransformArgs.Apply(new RequestArgs(requested), ref info, ref crop,
                        Obs.obs_source_get_width(source), Obs.obs_source_get_height(source), out _, out var cropChanged);
                    transform = Stored(info, crop, includeCrop: cropChanged || arrangement.HasCrop);
                }

                pending[^1] = (item, transform, shown);
            }

            foreach (var (item, transform, shown) in pending)
            {
                Write(item, transform, shown);
            }
        }
        finally
        {
            foreach (var (item, _, _) in pending)
            {
                item.Dispose();
            }
        }
    }

    // --- Chat from other sites --------------------------------------------------------------------------------

    /// <summary>The web pages TikTok's picture treats differently.</summary>
    internal enum PageKind
    {
        None,

        /// <summary>A chat box page from another site (a Streamlabs chat box).</summary>
        ChatBox,

        /// <summary>Stream Studio's own overlay page.</summary>
        Overlay,
    }

    /// <summary>What kind of web page a source shows (its address is only looked at, never kept or logged).</summary>
    internal static PageKind Page(nint source, int overlayPort)
    {
        if (source == 0 || !string.Equals(Utf8.ReadOrNull(Obs.obs_source_get_unversioned_id(source)), "browser_source", StringComparison.Ordinal))
        {
            return PageKind.None;
        }

        using var settings = new DataRef(Obs.obs_source_get_settings(source));
        if (settings.IsNull)
        {
            return PageKind.None;
        }

        var url = Utf8.ReadOrNull(Obs.obs_data_get_string(settings, "url"));
        var localFile = Obs.obs_data_get_bool(settings, "is_local_file");
        return WebPageSources.IsChatBoxPage(url, localFile) ? PageKind.ChatBox
            : WebPageSources.IsOverlayPage(url, localFile, overlayPort) ? PageKind.Overlay
            : PageKind.None;
    }

    /// <summary>True for a chat box page from another site, which stays off TikTok's picture unless she chose to show it there.</summary>
    internal static bool IsChatBox(nint source) => Page(source, 0) == PageKind.ChatBox;

    /// <summary>
    /// Where Stream Studio's chat box sits on its overlay page: on the page's 1920x1080 stage, its top-left corner
    /// before turning, its size, and how far it's turned clockwise about its middle (degrees).
    /// </summary>
    internal readonly record struct ChatArea(double X, double Y, double Width, double Height, double Rotation);

    /// <summary>A rectangle of page pixels: from left and top (inside) to right and bottom (outside).</summary>
    internal readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
    {
        public bool IsEmpty => Right <= Left || Bottom <= Top;
    }

    /// <summary>The overlay page's stage (overlay-renderer.js), which it scales to fit the page.</summary>
    internal const double StageWidth = 1920;

    internal const double StageHeight = 1080;

    /// <summary>Page pixels left out around the chat box too, for its shadows and soft edges.</summary>
    internal const int HoleMargin = 8;

    /// <summary>
    /// Tells TikTok's pictures where Stream Studio's overlay page is (its port) and where its chat box sits on it; null
    /// when its chat may show there (chat is off, or she chose to show it on TikTok). True when that changed.
    /// </summary>
    public bool SetChat(int overlayPort, ChatArea? chat)
    {
        if (overlayPort == _overlayPort && chat == _overlayChat)
        {
            return false;
        }

        _overlayPort = overlayPort;
        _overlayChat = chat;
        return true;
    }

    /// <summary>
    /// The part of a width x height overlay page that the chat box can draw on, with a margin, or null when there's
    /// none. The page scales its 1920x1080 stage to fit, centred, and nothing shows outside the stage.
    /// </summary>
    internal static PixelRect? Hole(ChatArea chat, uint width, uint height)
    {
        if (width == 0 || height == 0 || !double.IsFinite(chat.X) || !double.IsFinite(chat.Y) || !double.IsFinite(chat.Width)
            || !double.IsFinite(chat.Height) || !double.IsFinite(chat.Rotation) || chat.Width <= 0 || chat.Height <= 0)
        {
            return null;
        }

        // The box once turned: the smallest upright rectangle around it, then only the part on the stage.
        var radians = chat.Rotation * Math.PI / 180;
        var cos = Math.Abs(Math.Cos(radians));
        var sin = Math.Abs(Math.Sin(radians));
        var halfWidth = ((chat.Width * cos) + (chat.Height * sin)) / 2;
        var halfHeight = ((chat.Width * sin) + (chat.Height * cos)) / 2;
        var middleX = chat.X + (chat.Width / 2);
        var middleY = chat.Y + (chat.Height / 2);
        var left = Math.Max(middleX - halfWidth, 0);
        var top = Math.Max(middleY - halfHeight, 0);
        var right = Math.Min(middleX + halfWidth, StageWidth);
        var bottom = Math.Min(middleY + halfHeight, StageHeight);
        if (right <= left || bottom <= top)
        {
            return null;
        }

        var scale = Math.Min(width / StageWidth, height / StageHeight);
        var offsetX = (width - (StageWidth * scale)) / 2;
        var offsetY = (height - (StageHeight * scale)) / 2;
        var hole = new PixelRect(
            ToPixel(Math.Floor(Snap(offsetX + (left * scale))) - HoleMargin, width),
            ToPixel(Math.Floor(Snap(offsetY + (top * scale))) - HoleMargin, height),
            ToPixel(Math.Ceiling(Snap(offsetX + (right * scale))) + HoleMargin, width),
            ToPixel(Math.Ceiling(Snap(offsetY + (bottom * scale))) + HoleMargin, height));
        return hole.IsEmpty ? null : hole;
    }

    /// <summary>A whole number when a value is a hair away from one (a turned box's sides), so the hole isn't a pixel bigger for it.</summary>
    private static double Snap(double value)
    {
        var whole = Math.Round(value);
        return Math.Abs(value - whole) < 1e-6 ? whole : value;
    }

    private static int ToPixel(double value, uint max) => (int)Math.Clamp(value, 0, max);

    /// <summary>The four parts of a width x height page around a hole: above it, below it, and left and right of it.</summary>
    internal static PixelRect[] Bands(PixelRect hole, int width, int height) =>
    [
        new(0, 0, width, hole.Top),
        new(0, hole.Bottom, width, height),
        new(0, hole.Top, hole.Left, hole.Bottom),
        new(hole.Right, hole.Top, width, hole.Bottom),
    ];

    /// <summary>
    /// The chat boxes from other sites in a scene and its groups, for EngineGetTikTokChat: their names, whether they
    /// show on the normal picture and whether she chose to show them on TikTok too. Never their web addresses.
    /// </summary>
    public static void AddChatBoxes(nint sceneSource, JsonArray into) =>
        AddChatBoxes(Obs.obs_scene_from_source(sceneSource), ObsObjects.Name(sceneSource), true, into);

    private static void AddChatBoxes(nint scene, string sceneName, bool visible, JsonArray into)
    {
        var items = ObsEnum.SceneItems(scene);
        try
        {
            foreach (var item in items)
            {
                var source = Obs.obs_sceneitem_get_source(item);
                if (source == 0 || Obs.obs_source_removed(source))
                {
                    continue;
                }

                var shows = visible && Obs.obs_sceneitem_visible(item);
                if (Obs.obs_sceneitem_is_group(item))
                {
                    AddChatBoxes(Obs.obs_group_from_source(source), sceneName, shows, into);
                }
                else if (IsChatBox(source))
                {
                    into.Add((JsonNode)new JsonObject
                    {
                        ["sceneName"] = sceneName,
                        ["sourceName"] = ObsObjects.Name(source),
                        ["visible"] = shows,
                        ["shownOnTikTok"] = Parse(ReadJson(item)).Shown == true,
                    });
                }
            }
        }
        finally
        {
            ObsEnum.DisposeAll(items);
        }
    }

    // --- Twins ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The TikTok picture of <paramref name="scene"/> (a scene source), made if needed; <see cref="SyncAll"/> keeps it
    /// up to date. Borrowed: valid until <see cref="Prune"/>, <see cref="SyncAll"/> or <see cref="ReleaseAll"/> drops it.
    /// </summary>
    public nint Get(nint scene)
    {
        if (scene == 0 || Obs.obs_source_removed(scene))
        {
            return 0;
        }

        if (_twins.TryGetValue(scene, out var twin))
        {
            return twin.Source;
        }

        if (Create(scene) is not { } created)
        {
            return 0;
        }

        _twins[scene] = created;
        Sync(created);
        return created.Source;
    }

    /// <summary>True when <paramref name="scene"/>'s TikTok picture shows the middle of its normal picture (it has a group).</summary>
    public bool IsWholePicture(nint scene) => _twins.TryGetValue(scene, out var twin) && twin.WholePicture;

    /// <summary>Brings every TikTok picture up to date with its scene, and drops those whose scene was removed.</summary>
    public void SyncAll()
    {
        List<nint>? gone = null;
        foreach (var (scene, twin) in _twins)
        {
            if (Obs.obs_source_removed(scene))
            {
                (gone ??= []).Add(scene);
                continue;
            }

            Sync(twin);
        }

        if (gone is not null)
        {
            foreach (var scene in gone)
            {
                Drop(scene);
            }
        }
    }

    /// <summary>Lets go of the TikTok pictures of every scene but <paramref name="keep"/> (whatever shows them keeps its own reference).</summary>
    public void Prune(ReadOnlySpan<nint> keep)
    {
        List<nint>? drop = null;
        foreach (var scene in _twins.Keys)
        {
            if (!keep.Contains(scene))
            {
                (drop ??= []).Add(scene);
            }
        }

        if (drop is not null)
        {
            foreach (var scene in drop)
            {
                Drop(scene);
            }
        }
    }

    public void ReleaseAll()
    {
        foreach (var twin in _twins.Values)
        {
            Release(twin);
        }

        _twins.Clear();
    }

    public void Dispose() => ReleaseAll();

    private void Drop(nint scene)
    {
        if (_twins.Remove(scene, out var twin))
        {
            Release(twin);
        }
    }

    private static void Release(Twin twin)
    {
        Obs.obs_source_release(twin.Source);
        foreach (var standIn in twin.StandIns.Values)
        {
            Release(standIn);
        }

        twin.StandIns.Clear();
        ReleaseRetired(twin);
        Obs.obs_source_release(twin.Scene);
    }

    private static Twin? Create(nint scene)
    {
        var reference = Obs.obs_source_get_ref(scene);
        if (reference == 0)
        {
            return null;
        }

        var source = PrivateScene(scene, Width, Height);
        if (source == 0)
        {
            Obs.obs_source_release(reference);
            EngineLog.Current.Warn(Category, "A TikTok picture couldn't be made.");
            return null;
        }

        return new Twin(reference, source);
    }

    /// <summary>A private scene of a set size, named after what it's for (an own reference), or 0.</summary>
    private static nint PrivateScene(nint original, uint width, uint height)
    {
        using var settings = new DataRef(Obs.obs_data_create());
        Obs.obs_data_set_bool(settings, "custom_size", true);
        Obs.obs_data_set_int(settings, "cx", width);
        Obs.obs_data_set_int(settings, "cy", height);
        var source = Obs.obs_source_create_private("scene", "TikTok: " + ObsObjects.Name(original), settings);
        if (source != 0)
        {
            // A scene ignores its settings when it's created; loading them is what sets its size.
            Obs.obs_source_load(source);
        }

        return source;
    }

    private void Sync(Twin twin)
    {
        var (canvasWidth, canvasHeight) = CanvasSize();
        twin.Needs.Clear();
        foreach (var standIn in twin.StandIns.Values)
        {
            standIn.Used = false;
        }

        var items = ObsEnum.SceneItems(Obs.obs_scene_from_source(twin.Scene));
        try
        {
            Fill(Obs.obs_scene_from_source(twin.Source), twin.Items, Want(twin, items, canvasWidth, canvasHeight));
        }
        finally
        {
            ObsEnum.DisposeAll(items);
            ReleaseUnused(twin);
        }
    }

    /// <summary>
    /// Makes a private scene hold what's wanted (bottom first), changing only what differs. <paramref name="tracked"/>
    /// remembers which of its items copies which item of the scene it follows.
    /// </summary>
    private static void Fill(nint target, Dictionary<long, TwinItem> tracked, List<Wanted> wanted)
    {
        var targetItems = ObsEnum.SceneItems(target);
        var added = new List<SceneItemRef>();
        try
        {
            var existing = new Dictionary<long, nint>(targetItems.Count);
            foreach (var targetItem in targetItems)
            {
                existing[Obs.obs_sceneitem_get_id(targetItem)] = targetItem.Handle;
            }

            var keep = new HashSet<long>();
            var order = new List<nint>(wanted.Count);
            foreach (var want in wanted)
            {
                nint handle;
                if (tracked.TryGetValue(want.Id, out var known) && known.Source == want.Source && existing.TryGetValue(known.TwinId, out handle))
                {
                    Update(handle, known.State, want.State);
                }
                else
                {
                    var info = want.State.Info;
                    var crop = want.State.Crop;
                    var item = AtomicSceneItem.Add(want.Source, target, want.State.Visible, &info, &crop);
                    if (item.IsNull)
                    {
                        tracked.Remove(want.Id);
                        continue;
                    }

                    added.Add(item);
                    handle = item.Handle;
                    if (want.State.Blend != ObsBlendingType.Normal)
                    {
                        Obs.obs_sceneitem_set_blending_mode(handle, want.State.Blend);
                    }

                    if (want.State.Filter != ObsScaleType.Disable)
                    {
                        Obs.obs_sceneitem_set_scale_filter(handle, want.State.Filter);
                    }

                    known = new TwinItem { TwinId = Obs.obs_sceneitem_get_id(handle), Source = want.Source };
                    tracked[want.Id] = known;
                }

                known.State = want.State;
                known.Json = want.Json;
                known.Arrangement = want.Arrangement;
                keep.Add(known.TwinId);
                order.Add(handle);
            }

            var current = new List<nint>(order.Count);
            foreach (var targetItem in targetItems)
            {
                if (keep.Contains(Obs.obs_sceneitem_get_id(targetItem)))
                {
                    current.Add(targetItem.Handle);
                }
                else
                {
                    Obs.obs_sceneitem_remove(targetItem);
                }
            }

            foreach (var item in added)
            {
                current.Add(item.Handle);
            }

            if (tracked.Count != wanted.Count)
            {
                var ids = new HashSet<long>(wanted.Count);
                foreach (var want in wanted)
                {
                    ids.Add(want.Id);
                }

                foreach (var id in tracked.Keys.Where(id => !ids.Contains(id)).ToList())
                {
                    tracked.Remove(id);
                }
            }

            // New items go on top; put everything in the followed scene's order (bottom first) only when it differs.
            if (!current.SequenceEqual(order))
            {
                for (var position = 0; position < order.Count; position++)
                {
                    Obs.obs_sceneitem_set_order_position(order[position], position);
                }
            }
        }
        finally
        {
            foreach (var item in added)
            {
                item.Dispose();
            }

            ObsEnum.DisposeAll(targetItems);
        }
    }

    /// <summary>What the TikTok picture should hold, bottom first.</summary>
    private List<Wanted> Want(Twin twin, List<SceneItemRef> items, double canvasWidth, double canvasHeight)
    {
        var wanted = new List<Wanted>(items.Count);
        twin.WholePicture = items.Exists(item => Obs.obs_sceneitem_is_group(item));
        if (twin.WholePicture)
        {
            // A group can only be in one scene, so a scene with one shows the middle of its normal picture (without
            // chat from other sites).
            var whole = new ObsTransformInfo { Scale = new Vec2(1, 1), Alignment = AlignTopLeft };
            var state = new ItemState(FromLandscape(whole, canvasWidth, canvasHeight), default, true, ObsBlendingType.Normal, ObsScaleType.Disable);
            wanted.Add(new Wanted(WholePictureId, StandInFor(twin, twin.Scene, 0, mustCopy: false), state, null, Arrangement.Default));
            return wanted;
        }

        foreach (var item in items)
        {
            var source = Obs.obs_sceneitem_get_source(item);
            if (source == 0 || Obs.obs_source_removed(source))
            {
                continue;
            }

            var id = Obs.obs_sceneitem_get_id(item);
            var json = ReadJson(item);
            var arrangement = twin.Items.TryGetValue(id, out var known) && known.Json == json ? known.Arrangement : Parse(json);
            Effective(item, arrangement.Transform, canvasWidth, canvasHeight, out var info, out var crop);
            var shown = arrangement.ShownFor(IsChatBox(source));
            var state = new ItemState(info, crop, Obs.obs_sceneitem_visible(item) && shown,
                Obs.obs_sceneitem_get_blending_mode(item), Obs.obs_sceneitem_get_scale_filter(item));
            wanted.Add(new Wanted(id, shown ? StandInFor(twin, source, 0, mustCopy: false) : source, state, json, arrangement));
        }

        return wanted;
    }

    // --- Stand-ins ------------------------------------------------------------------------------------------

    /// <summary>
    /// What <paramref name="source"/> shows as on TikTok's picture: Stream Studio's overlay without its chat box, a
    /// scene or group without chat boxes from other sites, or (when nothing differs) the source itself.
    /// <paramref name="mustCopy"/> copies a scene or group even then (a group can't be in a second scene).
    /// </summary>
    private nint StandInFor(Twin twin, nint source, int depth, bool mustCopy)
    {
        if (depth > MaxDepth)
        {
            return source;
        }

        if (Page(source, _overlayPort) == PageKind.Overlay)
        {
            return Mask(twin, source) ?? source;
        }

        var scene = SceneOf(source);
        if (scene == 0 || (!mustCopy && !Differs(twin, source, depth)))
        {
            return source;
        }

        return Mirror(twin, source, scene, depth) ?? source;
    }

    /// <summary>
    /// True when a source shows differently on TikTok: a chat box from another site, Stream Studio's overlay while its
    /// chat box is kept off, or a scene or group holding either. Remembered for the rest of the sync.
    /// </summary>
    private bool Differs(Twin twin, nint source, int depth)
    {
        if (twin.Needs.TryGetValue(source, out var known))
        {
            return known;
        }

        var differs = false;
        if (depth <= MaxDepth)
        {
            switch (Page(source, _overlayPort))
            {
                case PageKind.ChatBox:
                    differs = true;
                    break;
                case PageKind.Overlay:
                    differs = OverlayHole(source) is not null;
                    break;
                default:
                    var scene = SceneOf(source);
                    if (scene == 0)
                    {
                        break;
                    }

                    var items = ObsEnum.SceneItems(scene);
                    try
                    {
                        foreach (var item in items)
                        {
                            var child = Obs.obs_sceneitem_get_source(item);
                            if (child != 0 && !Obs.obs_source_removed(child) && Differs(twin, child, depth + 1))
                            {
                                differs = true;
                                break;
                            }
                        }
                    }
                    finally
                    {
                        ObsEnum.DisposeAll(items);
                    }

                    break;
            }
        }

        twin.Needs[source] = differs;
        return differs;
    }

    private PixelRect? OverlayHole(nint overlay) =>
        _overlayChat is { } chat ? Hole(chat, Obs.obs_source_get_width(overlay), Obs.obs_source_get_height(overlay)) : null;

    /// <summary>The obs_scene_t of a scene or group source (borrowed), or 0 for anything else.</summary>
    private static nint SceneOf(nint source) =>
        Obs.obs_source_is_group(source) ? Obs.obs_group_from_source(source)
        : Obs.obs_source_is_scene(source) ? Obs.obs_scene_from_source(source)
        : 0;

    /// <summary>
    /// Stream Studio's overlay page without its chat box: the same page four times over, each piece cut to one side of
    /// the box, so everything else on it (alerts and the rest) still shows. Null when there's no box to leave out.
    /// </summary>
    private nint? Mask(Twin twin, nint overlay)
    {
        var width = Obs.obs_source_get_width(overlay);
        var height = Obs.obs_source_get_height(overlay);
        if (_overlayChat is not { } chat || Hole(chat, width, height) is not { } hole)
        {
            return null;
        }

        var standIn = Reuse(twin, overlay, width, height, isMask: true);
        if (standIn is null)
        {
            return null;
        }

        standIn.Used = true;
        if (standIn.Hole != hole)
        {
            Cut(standIn, overlay, hole);
        }

        return standIn.Source;
    }

    /// <summary>Points a mask's four pieces at the parts of the page around the hole.</summary>
    private static void Cut(StandIn mask, nint overlay, PixelRect hole)
    {
        var scene = Obs.obs_scene_from_source(mask.Source);
        var width = (int)mask.Width;
        var height = (int)mask.Height;
        var bands = Bands(hole, width, height);
        for (var i = 0; i < bands.Length; i++)
        {
            var band = bands[i];
            var visible = !band.IsEmpty;
            var info = new ObsTransformInfo { Pos = new Vec2(band.Left, band.Top), Scale = new Vec2(1, 1), Alignment = AlignTopLeft };
            var crop = visible
                ? new ObsSceneItemCrop { Left = band.Left, Top = band.Top, Right = width - band.Right, Bottom = height - band.Bottom }
                : default;
            if (mask.Pieces[i].IsNull)
            {
                mask.Pieces[i] = AtomicSceneItem.Add(overlay, scene, visible, &info, &crop);
                continue;
            }

            Obs.obs_sceneitem_set_info2(mask.Pieces[i], &info);
            Obs.obs_sceneitem_set_crop(mask.Pieces[i], &crop);
            Obs.obs_sceneitem_set_visible(mask.Pieces[i], visible);
        }

        mask.Hole = hole;
    }

    /// <summary>A scene or group as TikTok shows it: the same items, with chat boxes from other sites hidden and stand-ins inside.</summary>
    private nint? Mirror(Twin twin, nint source, nint scene, int depth)
    {
        var width = Obs.obs_source_get_width(source);
        var height = Obs.obs_source_get_height(source);
        if (width == 0 || height == 0)
        {
            return null;
        }

        if (twin.StandIns.TryGetValue(source, out var filled) && filled.Used)
        {
            // Already brought up to date in this sync (it shows in more than one place).
            return filled.Source;
        }

        var standIn = Reuse(twin, source, width, height, isMask: false);
        if (standIn is null)
        {
            return null;
        }

        standIn.Used = true;
        var items = ObsEnum.SceneItems(scene);
        try
        {
            var wanted = new List<Wanted>(items.Count);
            foreach (var item in items)
            {
                var child = Obs.obs_sceneitem_get_source(item);
                if (child == 0 || Obs.obs_source_removed(child))
                {
                    continue;
                }

                var shown = !IsChatBox(child) || Parse(ReadJson(item)).Shown == true;
                ObsTransformInfo info;
                ObsSceneItemCrop crop;
                Obs.obs_sceneitem_get_info2(item, &info);
                Obs.obs_sceneitem_get_crop(item, &crop);
                var state = new ItemState(info, crop, Obs.obs_sceneitem_visible(item) && shown,
                    Obs.obs_sceneitem_get_blending_mode(item), Obs.obs_sceneitem_get_scale_filter(item));
                var shows = shown ? StandInFor(twin, child, depth + 1, mustCopy: Obs.obs_sceneitem_is_group(item)) : child;
                wanted.Add(new Wanted(Obs.obs_sceneitem_get_id(item), shows, state, null, Arrangement.Default));
            }

            Fill(Obs.obs_scene_from_source(standIn.Source), standIn.Items, wanted);
        }
        finally
        {
            ObsEnum.DisposeAll(items);
        }

        return standIn.Source;
    }

    /// <summary>The stand-in kept for a source when it still fits, otherwise a new one (the old one goes after the sync).</summary>
    private static StandIn? Reuse(Twin twin, nint original, uint width, uint height, bool isMask)
    {
        if (twin.StandIns.TryGetValue(original, out var standIn))
        {
            if (standIn.IsMask == isMask && standIn.Width == width && standIn.Height == height)
            {
                return standIn;
            }

            // Its size changed: a new one is made, and the old one is let go of once nothing shows it.
            twin.StandIns.Remove(original);
            twin.Retired.Add(standIn);
        }

        var reference = Obs.obs_source_get_ref(original);
        if (reference == 0)
        {
            return null;
        }

        var source = PrivateScene(original, width, height);
        if (source == 0)
        {
            Obs.obs_source_release(reference);
            EngineLog.Current.Warn(Category, "Part of a TikTok picture couldn't be made.");
            return null;
        }

        var made = new StandIn(reference, source, width, height, isMask);
        twin.StandIns[original] = made;
        return made;
    }

    /// <summary>Lets go of the stand-ins the last sync didn't use, and of those it replaced.</summary>
    private static void ReleaseUnused(Twin twin)
    {
        List<nint>? unused = null;
        foreach (var (original, standIn) in twin.StandIns)
        {
            if (!standIn.Used)
            {
                (unused ??= []).Add(original);
            }
        }

        if (unused is not null)
        {
            foreach (var original in unused)
            {
                if (twin.StandIns.Remove(original, out var standIn))
                {
                    Release(standIn);
                }
            }
        }

        ReleaseRetired(twin);
    }

    private static void ReleaseRetired(Twin twin)
    {
        foreach (var standIn in twin.Retired)
        {
            Release(standIn);
        }

        twin.Retired.Clear();
    }

    private static void Release(StandIn standIn)
    {
        for (var i = 0; i < standIn.Pieces.Length; i++)
        {
            standIn.Pieces[i].Dispose();
            standIn.Pieces[i] = default;
        }

        Obs.obs_source_release(standIn.Source);
        Obs.obs_source_release(standIn.Original);
    }

    // --- Items ---------------------------------------------------------------------------------------------

    private static void Update(nint item, in ItemState was, in ItemState now)
    {
        if (!Same(was.Info, now.Info))
        {
            var info = now.Info;
            Obs.obs_sceneitem_set_info2(item, &info);
        }

        if (!Same(was.Crop, now.Crop))
        {
            var crop = now.Crop;
            Obs.obs_sceneitem_set_crop(item, &crop);
        }

        if (was.Visible != now.Visible)
        {
            Obs.obs_sceneitem_set_visible(item, now.Visible);
        }

        if (was.Blend != now.Blend)
        {
            Obs.obs_sceneitem_set_blending_mode(item, now.Blend);
        }

        if (was.Filter != now.Filter)
        {
            Obs.obs_sceneitem_set_scale_filter(item, now.Filter);
        }
    }

    internal static bool Same(in ObsTransformInfo a, in ObsTransformInfo b) =>
        a.Pos.X == b.Pos.X && a.Pos.Y == b.Pos.Y && a.Rot == b.Rot && a.Scale.X == b.Scale.X && a.Scale.Y == b.Scale.Y
        && a.Alignment == b.Alignment && a.BoundsType == b.BoundsType && a.BoundsAlignment == b.BoundsAlignment
        && a.Bounds.X == b.Bounds.X && a.Bounds.Y == b.Bounds.Y && a.CropToBounds == b.CropToBounds;

    internal static bool Same(in ObsSceneItemCrop a, in ObsSceneItemCrop b) =>
        a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    private readonly record struct ItemState(ObsTransformInfo Info, ObsSceneItemCrop Crop, bool Visible, ObsBlendingType Blend, ObsScaleType Filter);

    private readonly record struct Wanted(long Id, nint Source, ItemState State, string? Json, Arrangement Arrangement);

    /// <param name="Scene">The normal scene (an own reference).</param>
    /// <param name="Source">Its private TikTok twin (an own reference).</param>
    private sealed class Twin(nint scene, nint source)
    {
        public nint Scene { get; } = scene;

        public nint Source { get; } = source;

        public bool WholePicture { get; set; }

        /// <summary>The twin's items, by the id of the normal scene's item they copy.</summary>
        public Dictionary<long, TwinItem> Items { get; } = [];

        /// <summary>What sources show as on TikTok where that differs, by the source they stand in for.</summary>
        public Dictionary<nint, StandIn> StandIns { get; } = [];

        /// <summary>Stand-ins replaced during a sync, let go of when it's done.</summary>
        public List<StandIn> Retired { get; } = [];

        /// <summary>During a sync: whether each source looked at shows differently on TikTok.</summary>
        public Dictionary<nint, bool> Needs { get; } = [];
    }

    /// <summary>
    /// A private scene standing in for a source on TikTok's picture, the source's size: Stream Studio's overlay page
    /// with its chat box left out (a mask), or a scene or group with chat boxes from other sites hidden (a mirror).
    /// </summary>
    /// <param name="original">The source it stands in for (an own reference).</param>
    /// <param name="source">The private scene (an own reference).</param>
    private sealed class StandIn(nint original, nint source, uint width, uint height, bool isMask)
    {
        public nint Original { get; } = original;

        public nint Source { get; } = source;

        public uint Width { get; } = width;

        public uint Height { get; } = height;

        public bool IsMask { get; } = isMask;

        /// <summary>A mask's four pieces of the page (own references), made on its first cut.</summary>
        public SceneItemRef[] Pieces { get; } = isMask ? new SceneItemRef[4] : [];

        /// <summary>The hole a mask is cut around now.</summary>
        public PixelRect? Hole { get; set; }

        /// <summary>A mirror's items, by the id of the item they copy.</summary>
        public Dictionary<long, TwinItem> Items { get; } = [];

        /// <summary>Whether the current sync uses it; the rest are let go of after it.</summary>
        public bool Used { get; set; }
    }

    private sealed class TwinItem
    {
        public long TwinId { get; init; }

        /// <summary>Borrowed; only compared, to notice an item now showing something else.</summary>
        public nint Source { get; init; }

        public ItemState State { get; set; }

        public string? Json { get; set; }

        public Arrangement Arrangement { get; set; }
    }
}