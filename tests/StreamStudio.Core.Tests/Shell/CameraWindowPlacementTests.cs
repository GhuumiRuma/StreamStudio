using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

/// <summary>
/// Where the camera window opens and how it resizes. Her screens (synthetic copies of the real layout): the main screen,
/// 3440×1440 at 100%, and a 3840×2160 screen at 150% above it at (-169, -2160). Everything is in screen pixels.
/// </summary>
public sealed class CameraWindowPlacementTests
{
    private static readonly ScreenBounds Main = new(0, 0, 3440, 1440);
    private static readonly ScreenBounds Above = new(-169, -2160, 3840, 2160);
    private static readonly ScreenBounds[] HerScreens = [Main, Above];

    [Fact]
    public void Until_she_moves_it_it_opens_in_the_middle_of_the_main_screen_with_a_16_by_9_picture()
    {
        var placement = WindowPlacementMath.CameraWindow(null, HerScreens);

        AssertPlacement(1080, 360, 1280, 720, placement);
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void Its_borders_and_title_bar_are_added_around_the_picture()
    {
        AssertPlacement(1072, 340, 1296, 759, WindowPlacementMath.CameraWindow(null, HerScreens, frameWidth: 16, frameHeight: 39));
    }

    [Fact]
    public void Without_any_screen_it_uses_a_1080p_main_screen()
    {
        AssertPlacement(320, 180, 1280, 720, WindowPlacementMath.CameraWindow(null, []));
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(2d)]
    public void On_a_scaled_main_screen_it_is_bigger_but_never_bigger_than_the_engine_draws(double scale)
    {
        AssertPlacement(960, 540, 1920, 1080, WindowPlacementMath.CameraWindow(null, [new ScreenBounds(0, 0, 3840, 2160)], scale));
    }

    [Fact]
    public void On_a_small_screen_it_takes_two_thirds_of_it_with_the_same_shape()
    {
        AssertPlacement(228, 128, 910, 512, WindowPlacementMath.CameraWindow(null, [new ScreenBounds(0, 0, 1366, 768)]));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0.5)]
    public void A_scale_that_makes_no_sense_counts_as_100_percent(double scale)
    {
        AssertPlacement(1080, 360, 1280, 720, WindowPlacementMath.CameraWindow(null, HerScreens, scale));
    }

    [Theory]
    [InlineData(100d, 200d, 960d, 540d)]
    [InlineData(-169d, -2000d, 1920d, 1080d)]
    [InlineData(100d, 100d, WindowPlacementMath.CameraWindowMinWidth, WindowPlacementMath.CameraWindowMinHeight)]
    public void Where_she_left_it_it_opens_again(double left, double top, double width, double height)
    {
        var saved = new WindowPlacement { Left = left, Top = top, Width = width, Height = height };

        var placement = WindowPlacementMath.CameraWindow(saved, HerScreens);

        AssertPlacement(left, top, width, height, placement);
        Assert.NotSame(saved, placement);
    }

    [Fact]
    public void A_window_too_small_to_use_gets_the_first_size_where_it_was()
    {
        AssertPlacement(100, 100, 1280, 720, WindowPlacementMath.CameraWindow(new WindowPlacement { Left = 100, Top = 100, Width = 200, Height = 100 }, HerScreens));
    }

    [Fact]
    public void A_spot_off_every_screen_or_damaged_opens_in_the_first_spot()
    {
        AssertPlacement(1080, 360, 1280, 720, WindowPlacementMath.CameraWindow(new WindowPlacement { Left = -5000, Top = -5000, Width = 1280, Height = 720 }, HerScreens));
        AssertPlacement(1080, 360, 1280, 720, WindowPlacementMath.CameraWindow(new WindowPlacement { Left = double.NaN, Top = 0, Width = 1280, Height = 720 }, HerScreens));

        // It was on the screen above, which is now unplugged.
        AssertPlacement(1080, 360, 1280, 720, WindowPlacementMath.CameraWindow(new WindowPlacement { Left = 500, Top = -1500, Width = 1280, Height = 720 }, [Main]));
    }

    [Fact]
    public void A_window_bigger_than_its_screen_shrinks_to_fit()
    {
        var placement = WindowPlacementMath.CameraWindow(new WindowPlacement { Left = 0, Top = 0, Width = 5000, Height = 3000, Maximized = true }, [Main]);

        AssertPlacement(0, 0, 3440, 1440, placement);
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void Wherever_it_was_saved_it_opens_fully_on_one_of_her_screens_at_a_usable_size()
    {
        foreach (var left in new double[] { -100000, -5000, -400, -169, 0, 1000, 3080, 3400, 3671, 100000 })
        {
            foreach (var top in new double[] { -100000, -2400, -2160, -400, -100, 0, 1120, 1400, 100000 })
            {
                foreach (var (width, height) in new[] { (1280d, 720d), (1936d, 1119d), (200d, 100d), (5000d, 3000d) })
                {
                    var placement = WindowPlacementMath.CameraWindow(new WindowPlacement { Left = left, Top = top, Width = width, Height = height }, HerScreens, frameWidth: 16, frameHeight: 39);

                    Assert.Contains(HerScreens, s => placement.Left >= s.Left && placement.Top >= s.Top && placement.Left + placement.Width <= s.Right && placement.Top + placement.Height <= s.Bottom);
                    Assert.True(placement.Width >= WindowPlacementMath.CameraWindowMinWidth && placement.Height >= WindowPlacementMath.CameraWindowMinHeight);
                }
            }
        }
    }

    [Fact]
    public void A_size_button_keeps_the_window_on_its_screen_with_the_pictures_shape()
    {
        Assert.Equal((1227d, 720d), WindowPlacementMath.CameraWindowSize(1280, 720, new ScreenBounds(0, 0, 1280, 720), 16, 39));

        // Before the first frame, it's sized for a 16:9 picture.
        Assert.Equal((1227d, 720d), WindowPlacementMath.CameraWindowSize(0, 0, new ScreenBounds(0, 0, 1280, 720), 16, 39));

        // Never smaller than the smallest window.
        Assert.Equal((240d, 160d), WindowPlacementMath.CameraWindowSize(1280, 720, new ScreenBounds(0, 0, 100, 100)));
    }

    [Theory]
    [InlineData(2, 100, 100, 756, 500, 100, 100, 756, 499)]
    [InlineData(1, 900, 100, 956, 499, 716, 100, 956, 265)]
    [InlineData(4, -3000, -2000, 956, 499, -980, -620, 956, 499)]
    [InlineData(8, 100, 100, 756, 679, 100, 100, 1076, 679)]
    [InlineData(3, 100, -2000, 756, 599, 100, -520, 2036, 599)]
    [InlineData(0, 100, 100, 300, 300, 100, 100, 300, 300)]
    [InlineData(9, 100, 100, 300, 300, 100, 100, 300, 300)]
    public void Dragging_an_edge_keeps_the_pictures_shape_between_the_smallest_and_biggest_size(
        int edge, int left, int top, int right, int bottom, int expectedLeft, int expectedTop, int expectedRight, int expectedBottom)
    {
        var sized = WindowPlacementMath.CameraWindowSizing(edge, new PixelRect(left, top, right, bottom), 16, 39, 1280, 720);

        Assert.Equal(new PixelRect(expectedLeft, expectedTop, expectedRight, expectedBottom), sized);
    }

    [Fact]
    public void Dragging_follows_the_shape_of_the_picture_it_shows()
    {
        Assert.Equal(new PixelRect(0, 0, 800, 600), WindowPlacementMath.CameraWindowSizing(2, new PixelRect(0, 0, 800, 100), 0, 0, 640, 480));

        // An upright phone camera stops at the tallest picture the engine draws.
        Assert.Equal(new PixelRect(0, 0, 608, 1080), WindowPlacementMath.CameraWindowSizing(6, new PixelRect(0, 0, 100, 5000), 0, 0, 720, 1280));

        // Before the first frame, it's a 16:9 picture.
        Assert.Equal(
            WindowPlacementMath.CameraWindowSizing(2, new PixelRect(100, 100, 756, 500), 16, 39, 1280, 720),
            WindowPlacementMath.CameraWindowSizing(2, new PixelRect(100, 100, 756, 500), 16, 39, 0, 0));
    }

    [Theory]
    [InlineData(1280, 720, 1280, 720, 0, 0, 1280, 720)]
    [InlineData(640, 480, 1280, 720, 160, 0, 1120, 720)]
    [InlineData(1280, 720, 800, 600, 0, 75, 800, 525)]
    [InlineData(1280, 720, 1280, 722, 0, 0, 1280, 722)]
    [InlineData(1280, 720, 1280, 723, 0, 1, 1280, 721)]
    [InlineData(100000, 1, 1280, 720, 0, 359, 1280, 360)]
    public void The_picture_fills_the_window_with_bars_only_where_the_shapes_differ(
        int pictureWidth, int pictureHeight, int boxWidth, int boxHeight, int left, int top, int right, int bottom)
    {
        Assert.Equal(new PixelRect(left, top, right, bottom), WindowPlacementMath.CameraPictureBox(pictureWidth, pictureHeight, boxWidth, boxHeight));
    }

    [Theory]
    [InlineData(0, 720, 1280, 720)]
    [InlineData(1280, -1, 1280, 720)]
    [InlineData(1280, 720, 0, 720)]
    [InlineData(1280, 720, 1280, 0)]
    public void Without_a_picture_or_room_for_one_nothing_is_drawn(int pictureWidth, int pictureHeight, int boxWidth, int boxHeight)
    {
        Assert.Equal(default(PixelRect), WindowPlacementMath.CameraPictureBox(pictureWidth, pictureHeight, boxWidth, boxHeight));
    }

    private static void AssertPlacement(double left, double top, double width, double height, WindowPlacement actual)
    {
        Assert.Equal((left, top, width, height), (actual.Left, actual.Top, actual.Width, actual.Height));
    }
}
