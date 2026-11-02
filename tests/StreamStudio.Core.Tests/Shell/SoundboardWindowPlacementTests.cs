using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

/// <summary>
/// Where the pop-out soundboard opens (0.10.0). Her screens (synthetic copies of the real layout): the main screen,
/// 3440×1440 at 100% where WoW runs, and a 3840×2160 screen at 150% above it at (-169, -2160), so everything on it has
/// negative Top. Placements are in screen pixels.
/// </summary>
public sealed class SoundboardWindowPlacementTests
{
    private static readonly ScreenBounds Main = new(0, 0, 3440, 1440);
    private static readonly ScreenBounds Above = new(-169, -2160, 3840, 2160);
    private static readonly ScreenBounds[] HerScreens = [Main, Above];

    [Fact]
    public void Until_she_moves_it_it_opens_on_the_left_of_the_main_screen_halfway_down()
    {
        var placement = WindowPlacementMath.SoundboardWindow(null, HerScreens);

        AssertPlacement(72, 560, 360, 320, placement);
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void Its_first_spot_is_clear_of_the_chat_windows_first_spot()
    {
        var soundboard = WindowPlacementMath.SoundboardWindow(null, HerScreens);
        var chat = WindowPlacementMath.ChatWindow(null, HerScreens);

        Assert.True(soundboard.Left + soundboard.Width < chat.Left);
    }

    [Fact]
    public void The_first_spot_is_bigger_on_a_scaled_main_screen()
    {
        // 360×320 at 150%, with a gap of a fifth of its width from the left edge.
        AssertPlacement(108, 840, 540, 480, WindowPlacementMath.SoundboardWindow(null, [new ScreenBounds(0, 0, 3840, 2160)], scale: 1.5));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0d)]
    [InlineData(0.5)]
    [InlineData(-2d)]
    public void A_scale_that_makes_no_sense_counts_as_100_percent(double scale)
    {
        AssertPlacement(72, 560, 360, 320, WindowPlacementMath.SoundboardWindow(null, HerScreens, scale));
    }

    [Fact]
    public void A_screen_smaller_than_the_window_gets_a_window_that_fits()
    {
        AssertPlacement(100, 0, 540, 400, WindowPlacementMath.SoundboardWindow(null, [new ScreenBounds(0, 0, 640, 400)], scale: 1.5));
    }

    [Fact]
    public void Without_any_screen_it_uses_a_1080p_main_screen()
    {
        AssertPlacement(72, 380, 360, 320, WindowPlacementMath.SoundboardWindow(null, []));
        AssertPlacement(72, 380, 360, 320, WindowPlacementMath.SoundboardWindow(new WindowPlacement { Left = 10, Top = 10, Width = 400, Height = 300 }, []));
    }

    [Fact]
    public void Where_she_left_it_on_the_main_screen_it_opens_again()
    {
        var saved = new WindowPlacement { Left = 120, Top = 900, Width = 300, Height = 260 };

        var placement = WindowPlacementMath.SoundboardWindow(saved, HerScreens);

        AssertPlacement(120, 900, 300, 260, placement);
        Assert.NotSame(saved, placement);
    }

    [Fact]
    public void On_the_150_percent_screen_above_negative_coordinates_are_kept()
    {
        // Dragged up onto the 150% screen, where it's bigger in pixels.
        AssertPlacement(100, -1800, 540, 480, WindowPlacementMath.SoundboardWindow(new WindowPlacement { Left = 100, Top = -1800, Width = 540, Height = 480 }, HerScreens));

        // The screen above starts 169 pixels further left than the main screen.
        AssertPlacement(-169, -600, 540, 480, WindowPlacementMath.SoundboardWindow(new WindowPlacement { Left = -169, Top = -600, Width = 540, Height = 480 }, HerScreens));
    }

    [Fact]
    public void A_window_left_across_both_screens_moves_onto_the_one_it_is_mostly_on()
    {
        // 200 of its 320 pixels are on the screen above, 120 on the main screen.
        var mostlyAbove = new WindowPlacement { Left = 1000, Top = -200, Width = 360, Height = 320 };
        // 220 of its 320 pixels are on the main screen.
        var mostlyMain = new WindowPlacement { Left = 1000, Top = -100, Width = 360, Height = 320 };

        AssertPlacement(1000, -320, 360, 320, WindowPlacementMath.SoundboardWindow(mostlyAbove, HerScreens));
        AssertPlacement(1000, 0, 360, 320, WindowPlacementMath.SoundboardWindow(mostlyMain, HerScreens));
    }

    [Fact]
    public void A_window_partly_past_an_edge_comes_fully_back_on_screen()
    {
        var pastTheRight = new WindowPlacement { Left = 3200, Top = 200, Width = 360, Height = 320 };
        var pastTheBottom = new WindowPlacement { Left = 400, Top = 1300, Width = 360, Height = 320 };

        AssertPlacement(3080, 200, 360, 320, WindowPlacementMath.SoundboardWindow(pastTheRight, HerScreens));
        AssertPlacement(400, 1120, 360, 320, WindowPlacementMath.SoundboardWindow(pastTheBottom, HerScreens));
    }

    [Fact]
    public void A_window_bigger_than_its_screen_shrinks_to_fit()
    {
        var huge = new WindowPlacement { Left = 0, Top = 0, Width = 5000, Height = 3000, Maximized = true };

        var placement = WindowPlacementMath.SoundboardWindow(huge, [Main]);

        AssertPlacement(0, 0, 3440, 1440, placement);
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void A_window_too_small_to_use_gets_the_first_size_where_it_was()
    {
        var tiny = new WindowPlacement { Left = 100, Top = 100, Width = 200, Height = 100 };

        AssertPlacement(100, 100, 360, 320, WindowPlacementMath.SoundboardWindow(tiny, HerScreens));
    }

    [Fact]
    public void The_smallest_size_she_can_make_it_is_kept()
    {
        var smallest = new WindowPlacement { Left = 100, Top = 100, Width = WindowPlacementMath.SoundboardWindowMinWidth, Height = WindowPlacementMath.SoundboardWindowMinHeight };

        AssertPlacement(100, 100, 220, 150, WindowPlacementMath.SoundboardWindow(smallest, HerScreens));
    }

    [Fact]
    public void When_the_screen_it_was_on_is_gone_it_opens_in_the_first_spot()
    {
        // It was on the screen above, which is now unplugged.
        var onTheScreenAbove = new WindowPlacement { Left = 500, Top = -1500, Width = 540, Height = 480 };

        AssertPlacement(72, 560, 360, 320, WindowPlacementMath.SoundboardWindow(onTheScreenAbove, [Main]));
    }

    [Fact]
    public void A_spot_far_off_every_screen_opens_in_the_first_spot()
    {
        var lost = new WindowPlacement { Left = -5000, Top = -5000, Width = 360, Height = 320 };
        var barelyOn = new WindowPlacement { Left = 3400, Top = 600, Width = 360, Height = 320 };

        AssertPlacement(72, 560, 360, 320, WindowPlacementMath.SoundboardWindow(lost, HerScreens));
        // Only 40 pixels showing isn't enough to find it again.
        AssertPlacement(72, 560, 360, 320, WindowPlacementMath.SoundboardWindow(barelyOn, HerScreens));
    }

    [Theory]
    [InlineData(double.NaN, 0d, 360d, 320d)]
    [InlineData(0d, double.NegativeInfinity, 360d, 320d)]
    [InlineData(0d, 0d, double.PositiveInfinity, 320d)]
    [InlineData(0d, 0d, 360d, double.NaN)]
    [InlineData(0d, 0d, 0d, 320d)]
    [InlineData(0d, 0d, 360d, -10d)]
    public void A_damaged_spot_opens_in_the_first_spot(double left, double top, double width, double height)
    {
        var damaged = new WindowPlacement { Left = left, Top = top, Width = width, Height = height };

        AssertPlacement(72, 560, 360, 320, WindowPlacementMath.SoundboardWindow(damaged, HerScreens));
    }

    [Fact]
    public void Wherever_it_was_saved_it_opens_fully_on_one_of_her_screens_at_a_usable_size()
    {
        foreach (var left in new double[] { -100000, -5000, -400, -169, 0, 1000, 3080, 3400, 3671, 100000 })
        {
            foreach (var top in new double[] { -100000, -2400, -2160, -400, -100, 0, 1120, 1400, 100000 })
            {
                foreach (var (width, height) in new[] { (360d, 320d), (540d, 480d), (200d, 100d), (5000d, 3000d) })
                {
                    var placement = WindowPlacementMath.SoundboardWindow(new WindowPlacement { Left = left, Top = top, Width = width, Height = height }, HerScreens);

                    Assert.Contains(HerScreens, s => placement.Left >= s.Left && placement.Top >= s.Top && placement.Left + placement.Width <= s.Right && placement.Top + placement.Height <= s.Bottom);
                    Assert.True(placement.Width >= WindowPlacementMath.SoundboardWindowMinWidth && placement.Height >= WindowPlacementMath.SoundboardWindowMinHeight);
                }
            }
        }
    }

    [Fact]
    public void A_size_saved_on_the_150_percent_screen_is_kept_in_pixels()
    {
        // Sized on the 150% screen, which is then unplugged: it opens in the first spot, at the main screen's size.
        var sizedAbove = new WindowPlacement { Left = 300, Top = -1000, Width = 540, Height = 480 };
        AssertPlacement(72, 560, 360, 320, WindowPlacementMath.SoundboardWindow(sizedAbove, [Main]));

        // Saved at the 150% screen's size but now mostly on the main screen (say, after her screens were rearranged in
        // Windows): it keeps its size in pixels and moves up just enough to be fully on the main screen.
        var nowOnMain = new WindowPlacement { Left = 300, Top = 1000, Width = 540, Height = 480 };
        AssertPlacement(300, 960, 540, 480, WindowPlacementMath.SoundboardWindow(nowOnMain, HerScreens));
    }

    [Fact]
    public void Dragged_between_her_screens_it_stays_under_the_mouse_at_each_screens_size()
    {
        // Up onto the 150% screen: Windows makes it half as big again, and the spot she grabbed stays under the mouse.
        var width = ChatWindowDrag.Rescale(360, 96, 144);
        var height = ChatWindowDrag.Rescale(320, 96, 144);
        Assert.Equal((540, 480), (width, height));
        Assert.Equal((865, -548), ChatWindowDrag.Follow(1000, -500, 0.25, 0.1, width, height, Above));

        // And back down onto the main screen at its usual size.
        width = ChatWindowDrag.Rescale(width, 144, 96);
        height = ChatWindowDrag.Rescale(height, 144, 96);
        Assert.Equal((360, 320), (width, height));
        Assert.Equal((1110, 268), ChatWindowDrag.Follow(1200, 300, 0.25, 0.1, width, height, Main));

        // Its middle stays on the screen under the mouse, so Windows doesn't flip its size back and forth at the edge.
        Assert.Equal((910, -159), ChatWindowDrag.Follow(1000, 2, 0.25, 0.9, 360, 320, Main));
    }

    private static void AssertPlacement(double left, double top, double width, double height, WindowPlacement actual)
    {
        Assert.Equal((left, top, width, height), (actual.Left, actual.Top, actual.Width, actual.Height));
    }
}
