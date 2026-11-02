using StreamStudio.Core.Settings;
using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

/// <summary>
/// Where the chat window over a game opens. Her screens (synthetic copies of the real layout): the main screen,
/// 3440×1440 at 100% where WoW runs, and a 3840×2160 screen at 150% above it, so everything on it has negative Top.
/// Placements are in screen pixels.
/// </summary>
public sealed class ChatWindowPlacementTests
{
    private static readonly ScreenBounds Main = new(0, 0, 3440, 1440);
    private static readonly ScreenBounds Above = new(-200, -2160, 3840, 2160);
    private static readonly ScreenBounds[] HerScreens = [Main, Above];

    [Fact]
    public void Until_she_moves_it_it_opens_on_the_right_of_the_main_screen_halfway_down()
    {
        var placement = WindowPlacementMath.ChatWindow(null, HerScreens);

        AssertPlacement(2984, 460, 380, 520, placement);
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void The_first_spot_is_bigger_on_a_scaled_main_screen()
    {
        var placement = WindowPlacementMath.ChatWindow(null, [new ScreenBounds(0, 0, 3840, 2160)], scale: 1.5);

        // 380×520 at 150%, with a gap of a fifth of its width from the right edge.
        AssertPlacement(3156, 690, 570, 780, placement);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0d)]
    [InlineData(0.5)]
    [InlineData(-2d)]
    public void A_scale_that_makes_no_sense_counts_as_100_percent(double scale)
    {
        AssertPlacement(2984, 460, 380, 520, WindowPlacementMath.ChatWindow(null, HerScreens, scale));
    }

    [Fact]
    public void A_screen_smaller_than_the_window_gets_a_window_that_fits()
    {
        var placement = WindowPlacementMath.ChatWindow(null, [new ScreenBounds(0, 0, 800, 480)], scale: 1.5);

        Assert.Equal(570, placement.Width);
        Assert.Equal(480, placement.Height);
        Assert.Equal(0, placement.Top);
        Assert.True(placement.Left >= 0 && placement.Left + placement.Width <= 800);
    }

    [Fact]
    public void Without_any_screen_it_uses_a_1080p_main_screen()
    {
        AssertPlacement(1464, 280, 380, 520, WindowPlacementMath.ChatWindow(null, []));
        AssertPlacement(1464, 280, 380, 520, WindowPlacementMath.ChatWindow(new WindowPlacement { Left = 10, Top = 10, Width = 400, Height = 500 }, []));
    }

    [Fact]
    public void Where_she_left_it_on_the_main_screen_it_opens_again()
    {
        var saved = new WindowPlacement { Left = 120, Top = 900, Width = 420, Height = 360 };

        var placement = WindowPlacementMath.ChatWindow(saved, HerScreens);

        AssertPlacement(120, 900, 420, 360, placement);
        Assert.NotSame(saved, placement);
    }

    [Fact]
    public void On_the_screen_above_negative_coordinates_are_kept()
    {
        // Dragged up onto the 150% screen, where it's bigger in pixels.
        var saved = new WindowPlacement { Left = 100, Top = -1800, Width = 570, Height = 780 };

        AssertPlacement(100, -1800, 570, 780, WindowPlacementMath.ChatWindow(saved, HerScreens));
    }

    [Fact]
    public void A_window_left_across_both_screens_moves_onto_the_one_it_is_mostly_on()
    {
        // 300 of its 520 pixels are on the screen above, 220 on the main screen.
        var mostlyAbove = new WindowPlacement { Left = 1000, Top = -300, Width = 380, Height = 520 };
        // 300 of its 520 pixels are on the main screen.
        var mostlyMain = new WindowPlacement { Left = 1000, Top = -220, Width = 380, Height = 520 };

        AssertPlacement(1000, -520, 380, 520, WindowPlacementMath.ChatWindow(mostlyAbove, HerScreens));
        AssertPlacement(1000, 0, 380, 520, WindowPlacementMath.ChatWindow(mostlyMain, HerScreens));
    }

    [Fact]
    public void A_window_partly_past_an_edge_comes_fully_back_on_screen()
    {
        var pastTheRight = new WindowPlacement { Left = 3200, Top = 200, Width = 380, Height = 520 };
        var pastTheBottom = new WindowPlacement { Left = 400, Top = 1200, Width = 380, Height = 520 };

        AssertPlacement(3060, 200, 380, 520, WindowPlacementMath.ChatWindow(pastTheRight, HerScreens));
        AssertPlacement(400, 920, 380, 520, WindowPlacementMath.ChatWindow(pastTheBottom, HerScreens));
    }

    [Fact]
    public void A_window_bigger_than_its_screen_shrinks_to_fit()
    {
        var huge = new WindowPlacement { Left = 0, Top = 0, Width = 5000, Height = 3000, Maximized = true };

        var placement = WindowPlacementMath.ChatWindow(huge, [Main]);

        AssertPlacement(0, 0, 3440, 1440, placement);
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void A_window_too_small_to_use_gets_the_first_size_where_it_was()
    {
        var tiny = new WindowPlacement { Left = 100, Top = 100, Width = 200, Height = 100 };

        AssertPlacement(100, 100, 380, 520, WindowPlacementMath.ChatWindow(tiny, HerScreens));
    }

    [Fact]
    public void When_the_screen_it_was_on_is_gone_it_opens_in_the_first_spot()
    {
        // It was on the screen above, which is now unplugged.
        var onTheScreenAbove = new WindowPlacement { Left = 500, Top = -1500, Width = 570, Height = 780 };

        AssertPlacement(2984, 460, 380, 520, WindowPlacementMath.ChatWindow(onTheScreenAbove, [Main]));
    }

    [Fact]
    public void A_spot_far_off_every_screen_opens_in_the_first_spot()
    {
        var lost = new WindowPlacement { Left = -5000, Top = -5000, Width = 380, Height = 520 };
        var barelyOn = new WindowPlacement { Left = 3400, Top = 600, Width = 380, Height = 520 };

        AssertPlacement(2984, 460, 380, 520, WindowPlacementMath.ChatWindow(lost, HerScreens));
        // Only 40 pixels showing isn't enough to find it again.
        AssertPlacement(2984, 460, 380, 520, WindowPlacementMath.ChatWindow(barelyOn, HerScreens));
    }

    [Theory]
    [InlineData(double.NaN, 0d, 380d, 520d)]
    [InlineData(0d, double.NegativeInfinity, 380d, 520d)]
    [InlineData(0d, 0d, double.PositiveInfinity, 520d)]
    [InlineData(0d, 0d, 380d, double.NaN)]
    [InlineData(0d, 0d, 0d, 520d)]
    [InlineData(0d, 0d, 380d, -10d)]
    public void A_damaged_spot_opens_in_the_first_spot(double left, double top, double width, double height)
    {
        var damaged = new WindowPlacement { Left = left, Top = top, Width = width, Height = height };

        AssertPlacement(2984, 460, 380, 520, WindowPlacementMath.ChatWindow(damaged, HerScreens));
    }

    [Fact]
    public void Mixed_scaling_keeps_the_size_in_pixels_when_it_moves_between_screens()
    {
        // Sized on the 150% screen, which is then unplugged: it opens in the first spot, at the main screen's size.
        var sizedAbove = new WindowPlacement { Left = 300, Top = -1000, Width = 570, Height = 780 };
        AssertPlacement(2984, 460, 380, 520, WindowPlacementMath.ChatWindow(sizedAbove, [Main]));

        // Sized on the 150% screen and dragged down onto the main screen: it keeps its pixels and fits on the main screen.
        var draggedDown = new WindowPlacement { Left = 300, Top = 1000, Width = 570, Height = 780 };
        AssertPlacement(300, 660, 570, 780, WindowPlacementMath.ChatWindow(draggedDown, HerScreens));
    }

    [Fact]
    public void FitInside_moves_and_shrinks_onto_one_screen()
    {
        var placement = WindowPlacementMath.FitInside(new WindowPlacement { Left = -500, Top = -2500, Width = 4000, Height = 600, Maximized = true }, Above);

        AssertPlacement(-200, -2160, 3840, 600, placement);
        Assert.False(placement.Maximized);
    }

    [Fact]
    public void The_main_window_keeps_its_own_sizes()
    {
        var screens = new[] { new ScreenBounds(0, 0, 1920, 1080) };

        var fresh = WindowPlacementMath.Clamp(null, screens);
        var tooSmall = WindowPlacementMath.Clamp(new WindowPlacement { Left = 10, Top = 10, Width = 900, Height = 600 }, screens);

        AssertPlacement(0, 0, 1280, 820, fresh);
        AssertPlacement(10, 10, 1280, 820, tooSmall);
    }

    private static void AssertPlacement(double left, double top, double width, double height, WindowPlacement actual)
    {
        Assert.Equal((left, top, width, height), (actual.Left, actual.Top, actual.Width, actual.Height));
    }
}
