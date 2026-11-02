using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.Obs;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;
using StreamStudio.Engine.Runtime;
using StreamStudio.Engine.Session;

namespace StreamStudio.Engine.Tests;

/// <summary>The TikTok picture's maths and saved arrangements, which don't need libobs.</summary>
public sealed class VerticalPictureTests
{
    private const string TestKey = "vertical?user=publisher&pass=vertical-unit-test-secret";

    [Theory]
    [InlineData(1920, 1080, 0, 0, 1, 1, 0, 0)]
    [InlineData(1920, 1080, 960, 540, 1, 1, 0, 0)]
    [InlineData(1920, 1080, 100, 900, 0.5, 0.75, 400, 300)]
    [InlineData(2560, 1440, 1700, 20, 2, 2, 0, 0)]
    [InlineData(1280, 720, -50, 360, 1, -1, 640, 360)]
    [InlineData(0, 0, 960, 540, 1, 1, 0, 0)]
    public void Default_place_matches_the_app(double canvasWidth, double canvasHeight, double x, double y, double scaleX, double scaleY, double boundsWidth, double boundsHeight)
    {
        var info = new ObsTransformInfo
        {
            Pos = new Vec2((float)x, (float)y),
            Rot = 30,
            Scale = new Vec2((float)scaleX, (float)scaleY),
            Alignment = 5,
            BoundsType = boundsWidth > 0 ? ObsBoundsType.ScaleInner : ObsBoundsType.None,
            Bounds = new Vec2((float)boundsWidth, (float)boundsHeight),
        };
        var app = ObsVerticalLayout.FromLandscape(
            ObsTransform.Identity with { PositionX = x, PositionY = y, Rotation = 30, ScaleX = scaleX, ScaleY = scaleY, Alignment = 5, BoundsWidth = boundsWidth, BoundsHeight = boundsHeight },
            canvasWidth,
            canvasHeight);

        var engine = VerticalPicture.FromLandscape(info, canvasWidth, canvasHeight);

        Assert.Equal(app.PositionX, engine.Pos.X, 0.01);
        Assert.Equal(app.PositionY, engine.Pos.Y, 0.01);
        Assert.Equal(app.ScaleX, engine.Scale.X, 0.0001);
        Assert.Equal(app.ScaleY, engine.Scale.Y, 0.0001);
        Assert.Equal(app.BoundsWidth, engine.Bounds.X, 0.01);
        Assert.Equal(app.BoundsHeight, engine.Bounds.Y, 0.01);
        Assert.Equal(30f, engine.Rot);
        Assert.Equal(5u, engine.Alignment);
        Assert.Equal(info.BoundsType, engine.BoundsType);
    }

    [Fact]
    public void The_middle_of_the_picture_stays_in_the_middle()
    {
        var info = new ObsTransformInfo { Pos = new Vec2(960, 540), Scale = new Vec2(1, 1) };

        var result = VerticalPicture.FromLandscape(info, 1920, 1080);

        Assert.Equal(540, result.Pos.X, 0.01);
        Assert.Equal(960, result.Pos.Y, 0.01);
        Assert.Equal(1920.0 / 1080, result.Scale.X, 0.0001);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"transform\":5}")]
    [InlineData("{\"shown\":\"no\"}")]
    [InlineData("{\"shown\":null}")]
    public void Unreadable_or_empty_arrangements_follow_the_normal_picture(string? json)
    {
        var arrangement = VerticalPicture.Parse(json);

        Assert.Null(arrangement.Transform);
        Assert.Null(arrangement.Shown);
        Assert.True(arrangement.ShownFor(chatBox: false));
        Assert.False(arrangement.HasCrop);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{\"transform\":{\"positionX\":4}}")]
    [InlineData("{\"shown\":\"yes\"}")]
    public void Chat_boxes_from_other_sites_stay_off_TikTok_unless_she_chose_otherwise(string? json) =>
        Assert.False(VerticalPicture.Parse(json).ShownFor(chatBox: true));

    [Theory]
    [InlineData("{\"shown\":true}", true)]
    [InlineData("{\"shown\":false}", false)]
    public void Her_choice_to_show_or_hide_something_on_TikTok_wins(string json, bool shown)
    {
        var arrangement = VerticalPicture.Parse(json);

        Assert.Equal(shown, arrangement.Shown);
        Assert.Equal(shown, arrangement.ShownFor(chatBox: false));
        Assert.Equal(shown, arrangement.ShownFor(chatBox: true));
    }

    [Theory]
    [InlineData(true, false, null)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void Hiding_is_always_saved_and_showing_only_for_chat_boxes(bool shown, bool chatBox, bool? saved) =>
        Assert.Equal(saved, VerticalPicture.Choice(shown, chatBox));

    [Fact]
    public void Arrangements_round_trip()
    {
        Assert.Null(VerticalPicture.ToJson(null, shown: null));

        var hidden = VerticalPicture.ToJson(null, shown: false);
        Assert.Equal("{\"shown\":false}", hidden!.ToJsonString());
        var parsedHidden = VerticalPicture.Parse(hidden.ToJsonString());
        Assert.Null(parsedHidden.Transform);
        Assert.False(parsedHidden.Shown);

        var shownAnyway = VerticalPicture.ToJson(null, shown: true);
        Assert.Equal("{\"shown\":true}", shownAnyway!.ToJsonString());
        Assert.True(VerticalPicture.Parse(shownAnyway.ToJsonString()).ShownFor(chatBox: true));

        var both = VerticalPicture.ToJson(new JsonObject { ["positionX"] = 12.5, ["cropLeft"] = 4 }, shown: false);
        var parsed = VerticalPicture.Parse(both!.ToJsonString());
        Assert.False(parsed.Shown);
        Assert.Equal(12.5, parsed.Transform!.Value.GetProperty("positionX").GetDouble());
        Assert.True(parsed.HasCrop);

        var placed = VerticalPicture.Parse(VerticalPicture.ToJson(new JsonObject { ["positionY"] = 3 }, shown: null)!.ToJsonString());
        Assert.Null(placed.Shown);
        Assert.True(placed.ShownFor(chatBox: false));
        Assert.NotNull(placed.Transform);
        Assert.False(placed.HasCrop);
    }

    // --- Keeping Stream Studio's chat box off TikTok -------------------------------------------------------

    [Theory]
    [InlineData(1920u, 1080u, 0, 1432, 112, 1888, 768)]
    [InlineData(1280u, 720u, 0, 952, 72, 1262, 515)]
    [InlineData(1080u, 1920u, 0, 802, 715, 1066, 1092)]
    [InlineData(1920u, 1080u, 90, 1332, 212, 1920, 668)]
    [InlineData(1920u, 1080u, 180, 1432, 112, 1888, 768)]
    [InlineData(1920u, 1080u, -270, 1332, 212, 1920, 668)]
    public void The_hole_covers_the_chat_box_where_the_page_draws_it(uint width, uint height, double rotation, int left, int top, int right, int bottom)
    {
        var chat = new VerticalPicture.ChatArea(1440, 120, 440, 640, rotation);

        Assert.Equal(new VerticalPicture.PixelRect(left, top, right, bottom), VerticalPicture.Hole(chat, width, height));
    }

    [Fact]
    public void A_turned_chat_box_is_covered_corner_to_corner()
    {
        var hole = VerticalPicture.Hole(new VerticalPicture.ChatArea(500, 300, 400, 200, 45), 1920, 1080)!.Value;

        // The box's middle is (700, 400); turned 45 degrees its corners reach about 212 pixels out each way.
        var reach = (400 + 200) / 2 / Math.Sqrt(2);
        Assert.True(hole.Left <= 700 - reach - VerticalPicture.HoleMargin + 1);
        Assert.True(hole.Right >= 700 + reach + VerticalPicture.HoleMargin - 1);
        Assert.True(hole.Top <= 400 - reach - VerticalPicture.HoleMargin + 1);
        Assert.True(hole.Bottom >= 400 + reach + VerticalPicture.HoleMargin - 1);
    }

    [Theory]
    [InlineData(2000, 120, 440, 640, 0)]
    [InlineData(-500, 120, 440, 640, 0)]
    [InlineData(1440, 1100, 440, 640, 0)]
    [InlineData(1440, 120, 0, 640, 0)]
    [InlineData(1440, 120, 440, -1, 0)]
    [InlineData(double.NaN, 120, 440, 640, 0)]
    [InlineData(1440, 120, 440, 640, double.PositiveInfinity)]
    public void There_is_no_hole_when_the_chat_box_is_not_on_the_page(double x, double y, double width, double height, double rotation) =>
        Assert.Null(VerticalPicture.Hole(new VerticalPicture.ChatArea(x, y, width, height, rotation), 1920, 1080));

    [Fact]
    public void There_is_no_hole_in_a_page_with_no_size() =>
        Assert.Null(VerticalPicture.Hole(new VerticalPicture.ChatArea(1440, 120, 440, 640, 0), 0, 0));

    [Fact]
    public void A_chat_box_partly_off_the_stage_only_cuts_the_part_on_it()
    {
        var hole = VerticalPicture.Hole(new VerticalPicture.ChatArea(1700, -100, 440, 640, 0), 1920, 1080);

        Assert.Equal(new VerticalPicture.PixelRect(1692, 0, 1920, 548), hole);
    }

    [Theory]
    [InlineData(1432, 112, 1888, 768)]
    [InlineData(0, 0, 100, 100)]
    [InlineData(0, 0, 1920, 1080)]
    [InlineData(900, 500, 901, 501)]
    [InlineData(1800, 900, 1920, 1080)]
    public void The_pieces_around_the_hole_cover_the_rest_of_the_page_once(int left, int top, int right, int bottom)
    {
        const int width = 1920;
        const int height = 1080;
        var hole = new VerticalPicture.PixelRect(left, top, right, bottom);

        var bands = VerticalPicture.Bands(hole, width, height);

        Assert.Equal(4, bands.Length);
        var covered = new int[width * height];
        foreach (var band in bands.Where(band => !band.IsEmpty))
        {
            for (var y = band.Top; y < band.Bottom; y++)
            {
                for (var x = band.Left; x < band.Right; x++)
                {
                    covered[(y * width) + x]++;
                }
            }
        }

        for (var y = 0; y < height; y += 7)
        {
            for (var x = 0; x < width; x += 7)
            {
                var inHole = x >= left && x < right && y >= top && y < bottom;
                Assert.Equal(inHole ? 0 : 1, covered[(y * width) + x]);
            }
        }

        Assert.Equal((width * height) - ((right - left) * (bottom - top)), covered.Sum());
    }

    [Fact]
    public void Where_the_chat_box_is_is_read_from_the_app()
    {
        var (port, chat) = EngineSession.ReadTikTokChat(Args("{\"overlayPort\":19811,\"overlayChat\":{\"x\":1440,\"y\":120,\"width\":440,\"height\":640,\"rotation\":-5}}"));

        Assert.Equal(19811, port);
        Assert.Equal(new VerticalPicture.ChatArea(1440, 120, 440, 640, -5), chat);
    }

    [Theory]
    [InlineData("{\"overlayPort\":19811}")]
    [InlineData("{\"overlayPort\":19811,\"overlayChat\":null}")]
    public void No_chat_box_means_the_whole_overlay_shows_on_TikTok(string json)
    {
        var (port, chat) = EngineSession.ReadTikTokChat(Args(json));

        Assert.Equal(19811, port);
        Assert.Null(chat);
    }

    [Theory]
    [InlineData("{}", EngineStatus.MissingRequestField)]
    [InlineData("{\"overlayPort\":70000}", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("{\"overlayPort\":1,\"overlayChat\":{\"x\":0,\"y\":0,\"width\":-4,\"height\":10,\"rotation\":0}}", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("{\"overlayPort\":1,\"overlayChat\":{\"x\":0,\"y\":0,\"width\":4,\"height\":10}}", EngineStatus.MissingRequestField)]
    [InlineData("{\"overlayPort\":1,\"overlayChat\":5}", EngineStatus.InvalidRequestFieldType)]
    public void A_bad_chat_box_is_refused(string json, int code)
    {
        var failure = Assert.Throws<RequestFailure>(() => EngineSession.ReadTikTokChat(Args(json)));

        Assert.Equal(code, failure.Code);
    }

    [Fact]
    public void Saved_arrangements_keep_the_crop_only_when_it_was_arranged()
    {
        var info = new ObsTransformInfo { Pos = new Vec2(10, 20), Rot = 450, Scale = new Vec2(0.5f, 0.5f), Alignment = 5, Bounds = new Vec2(0.5f, 0) };
        var crop = new ObsSceneItemCrop { Left = 1, Top = 2, Right = 3, Bottom = 4 };

        var withoutCrop = VerticalPicture.Stored(info, crop, includeCrop: false);
        var withCrop = VerticalPicture.Stored(info, crop, includeCrop: true);

        Assert.Equal(90f, withoutCrop["rotation"]!.GetValue<float>());
        Assert.Equal("OBS_BOUNDS_NONE", withoutCrop["boundsType"]!.GetValue<string>());
        Assert.False(withoutCrop.ContainsKey("boundsWidth"));
        Assert.False(withoutCrop.ContainsKey("cropLeft"));
        Assert.Equal(3, withCrop["cropRight"]!.GetValue<int>());
        Assert.Equal(4, withCrop["cropBottom"]!.GetValue<int>());
    }

    [Fact]
    public void A_saved_arrangement_puts_the_item_back_where_it_was()
    {
        var info = new ObsTransformInfo
        {
            Pos = new Vec2(-120.25f, 1400.5f),
            Rot = -90,
            Scale = new Vec2(1.75f, -1.75f),
            Alignment = 10,
            BoundsType = ObsBoundsType.ScaleOuter,
            BoundsAlignment = 4,
            Bounds = new Vec2(1080, 607.5f),
            CropToBounds = 1,
        };
        var crop = new ObsSceneItemCrop { Left = 10, Top = 0, Right = 20, Bottom = 30 };
        var saved = VerticalPicture.Stored(info, crop, includeCrop: true);
        var restored = new ObsTransformInfo { Scale = new Vec2(1, 1) };
        var restoredCrop = default(ObsSceneItemCrop);

        TransformArgs.Apply(Args(saved.ToJsonString()), ref restored, ref restoredCrop, 1920, 1080, out var moved, out var cropped);

        Assert.True(moved);
        Assert.True(cropped);
        Assert.True(VerticalPicture.Same(info, restored));
        Assert.True(VerticalPicture.Same(crop, restoredCrop));
    }

    [Theory]
    [InlineData("{\"boundsType\":\"OBS_BOUNDS_SIDEWAYS\"}", EngineStatus.InvalidRequestField)]
    [InlineData("{\"scaleX\":100}", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("{\"rotation\":400}", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("{\"boundsWidth\":0.5}", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("{\"cropLeft\":-1}", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("{\"positionX\":\"left\"}", EngineStatus.InvalidRequestFieldType)]
    public void Transform_fields_are_checked_like_obs_websocket(string json, int code)
    {
        var info = new ObsTransformInfo { Scale = new Vec2(1, 1) };
        var crop = default(ObsSceneItemCrop);

        var failure = Assert.Throws<RequestFailure>(() => TransformArgs.Apply(Args(json), ref info, ref crop, 1920, 1080, out _, out _));

        Assert.Equal(code, failure.Code);
    }

    [Fact]
    public void Missing_transform_fields_keep_their_values()
    {
        var info = new ObsTransformInfo { Pos = new Vec2(5, 6), Scale = new Vec2(2, 2), BoundsType = ObsBoundsType.Stretch };
        var crop = new ObsSceneItemCrop { Left = 7 };

        TransformArgs.Apply(Args("{\"positionY\":60}"), ref info, ref crop, 1920, 1080, out var moved, out var cropped);

        Assert.True(moved);
        Assert.False(cropped);
        Assert.Equal((5f, 60f, 2f), (info.Pos.X, info.Pos.Y, info.Scale.X));
        Assert.Equal(ObsBoundsType.Stretch, info.BoundsType);
        Assert.Equal(7, crop.Left);
    }

    [Fact]
    public void TikTok_stream_settings_are_read()
    {
        var plan = EngineSession.ReadTikTokStream(Args($$"""{"key":"{{TestKey}}","width":720,"height":1280,"bitrateKbps":3000,"maxFps":30,"encoder":"x264"}"""));
        var best = EngineSession.ReadTikTokStream(Args($$"""{"key":"{{TestKey}}","width":1080,"height":1920,"bitrateKbps":6000}"""));
        var best60 = EngineSession.ReadTikTokStream(Args($$"""{"key":"{{TestKey}}","width":1080,"height":1920,"bitrateKbps":6000,"maxFps":60,"encoder":"auto"}"""));

        Assert.Equal((720, 1280, 3000, 30, VideoEncoderChoice.X264), (plan.Width, plan.Height, plan.VideoBitrateKbps, plan.MaxFps, plan.Encoder));
        Assert.Equal(TestKey, plan.Key);
        Assert.Equal((1080, 1920, 0, VideoEncoderChoice.Auto), (best.Width, best.Height, best.MaxFps, best.Encoder));
        Assert.Equal((1080, 1920, 6000, 60, VideoEncoderChoice.Auto), (best60.Width, best60.Height, best60.VideoBitrateKbps, best60.MaxFps, best60.Encoder));
    }

    [Fact]
    public void TikTok_uses_the_graphics_card_when_there_is_one_unless_told_otherwise()
    {
        HashSet<string> withCard = [StreamOutput.NvencEncoderId, StreamOutput.X264EncoderId];
        HashSet<string> withoutCard = [StreamOutput.X264EncoderId];

        Assert.Equal(VideoEncoderChoice.Nvenc, new VerticalStreamPlan(TestKey, 720, 1280, 3000).EncoderFor(withCard));
        Assert.Equal(VideoEncoderChoice.X264, new VerticalStreamPlan(TestKey, 720, 1280, 3000).EncoderFor(withoutCard));
        Assert.Equal(VideoEncoderChoice.X264, new VerticalStreamPlan(TestKey, 720, 1280, 3000, Encoder: VideoEncoderChoice.X264).EncoderFor(withCard));
        Assert.Equal(VideoEncoderChoice.Nvenc, new VerticalStreamPlan(TestKey, 720, 1280, 3000, Encoder: VideoEncoderChoice.Nvenc).EncoderFor(withoutCard));
    }

    [Theory]
    [InlineData("\"width\":720,\"height\":1280,\"bitrateKbps\":3000", EngineStatus.MissingRequestField)]
    [InlineData("\"key\":\"x\",\"width\":721,\"height\":1280,\"bitrateKbps\":3000", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("\"key\":\"x\",\"width\":720,\"height\":1279,\"bitrateKbps\":3000", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("\"key\":\"x\",\"width\":100,\"height\":1280,\"bitrateKbps\":3000", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("\"key\":\"x\",\"width\":720,\"height\":2000,\"bitrateKbps\":3000", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("\"key\":\"x\",\"width\":720,\"height\":1280,\"bitrateKbps\":400", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("\"key\":\"x\",\"width\":720,\"height\":1280,\"bitrateKbps\":3000,\"maxFps\":0", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("\"key\":\"x\",\"width\":720,\"height\":1280,\"bitrateKbps\":3000,\"maxFps\":241", EngineStatus.RequestFieldOutOfRange)]
    [InlineData("\"key\":\"x\",\"width\":720,\"height\":1280,\"bitrateKbps\":3000,\"encoder\":\"qsv\"", EngineStatus.RequestFieldOutOfRange)]
    public void Bad_TikTok_stream_settings_are_refused(string fields, int code)
    {
        var failure = Assert.Throws<RequestFailure>(() => EngineSession.ReadTikTokStream(Args("{" + fields + "}")));

        Assert.Equal(code, failure.Code);
    }

    [Theory]
    [InlineData(0, 60u, 1u, 1u)]
    [InlineData(30, 60u, 1u, 2u)]
    [InlineData(30, 60000u, 1001u, 2u)]
    [InlineData(30, 30u, 1u, 1u)]
    [InlineData(30, 30000u, 1001u, 1u)]
    [InlineData(30, 24u, 1u, 1u)]
    [InlineData(30, 50u, 1u, 2u)]
    [InlineData(30, 120u, 1u, 4u)]
    [InlineData(30, 240u, 1u, 8u)]
    [InlineData(30, 1000u, 1u, 10u)]
    [InlineData(30, 0u, 1u, 1u)]
    [InlineData(60, 60u, 1u, 1u)]
    [InlineData(60, 60000u, 1001u, 1u)]
    [InlineData(60, 50u, 1u, 1u)]
    [InlineData(60, 30u, 1u, 1u)]
    [InlineData(60, 120u, 1u, 2u)]
    [InlineData(60, 144u, 1u, 3u)]
    public void TikTok_skips_frames_only_to_stay_under_its_most_frames_a_second(int maxFps, uint numerator, uint denominator, uint divisor)
    {
        var plan = new VerticalStreamPlan(TestKey, 720, 1280, 3000, maxFps);

        Assert.Equal(divisor, plan.DivisorFor(numerator, denominator));
    }

    [Fact]
    public void A_TikTok_stream_plan_never_prints_its_key()
    {
        var text = new VerticalStreamPlan(TestKey, 720, 1280, 3000, 30).ToString();

        Assert.DoesNotContain("unit-test-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("pass=", text, StringComparison.Ordinal);
        Assert.Contains("720x1280", text, StringComparison.Ordinal);
        Assert.Contains("up to 30 fps", text, StringComparison.Ordinal);
    }

    private static RequestArgs Args(string json)
    {
        using var document = JsonDocument.Parse(json);
        return new RequestArgs(document.RootElement.Clone(), document.RootElement.ValueKind == JsonValueKind.Object);
    }
}
