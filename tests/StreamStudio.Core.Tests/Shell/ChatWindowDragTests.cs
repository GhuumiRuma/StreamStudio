using StreamStudio.Core.Shell;

namespace StreamStudio.Core.Tests.Shell;

/// <summary>
/// Where the chat window goes while she drags it. Her screens (synthetic copies of the real layout): the main screen,
/// 3440×1440 at 100% where WoW runs, and a 3840×2160 screen at 150% above it, so everything on it has negative Top.
/// Everything is in screen pixels: the window is 380×520 at 100% and 570×780 at 150%.
/// </summary>
public sealed class ChatWindowDragTests
{
    private static readonly ScreenBounds Main = new(0, 0, 3440, 1440);
    private static readonly ScreenBounds Above = new(-200, -2160, 3840, 2160);

    [Fact]
    public void The_spot_she_grabbed_stays_under_the_mouse()
    {
        Assert.Equal((886, 466), ChatWindowDrag.Follow(1000, 700, 0.3, 0.45, 380, 520, Main));
        Assert.Equal((1664, -1323), ChatWindowDrag.Follow(1835, -972, 0.3, 0.45, 570, 780, Above));
    }

    [Fact]
    public void The_spot_she_grabbed_is_where_she_pressed_even_when_the_mouse_has_moved_on()
    {
        // The on-screen check's first drag: pressed at 2854,484 in the 380×520 window at 2740,250, let go 200,100 further.
        var (x, y) = ChatWindowDrag.Grab(2854, 484, 2740, 250, 380, 520);

        Assert.Equal(0.3, x, 9);
        Assert.Equal(0.45, y, 9);
        Assert.Equal((2940, 350), ChatWindowDrag.Follow(2854 + 200, 484 + 100, x, y, 380, 520, Main));

        // Taken from where the mouse had got to when the press was handled (here 17,8 further), the window ends up
        // short of the mouse by that much: what the on-screen check saw before the press point was used.
        var (lateX, lateY) = ChatWindowDrag.Grab(2871, 492, 2740, 250, 380, 520);
        Assert.Equal((2923, 342), ChatWindowDrag.Follow(2854 + 200, 484 + 100, lateX, lateY, 380, 520, Main));
    }

    [Fact]
    public void Grabbing_works_on_the_screen_above_and_stays_inside_the_window()
    {
        var (x, y) = ChatWindowDrag.Grab(1835, -972, 1664, -1323, 570, 780);
        Assert.Equal(0.3, x, 9);
        Assert.Equal(0.45, y, 9);

        Assert.Equal((0.0, 1.0), ChatWindowDrag.Grab(2700, 900, 2740, 250, 380, 520));
        Assert.Equal((1.0, 0.0), ChatWindowDrag.Grab(3200, 100, 2740, 250, 380, 520));
        Assert.Equal((0.5, 0.5), ChatWindowDrag.Grab(10, 10, 0, 0, 0, 520));
    }

    [Fact]
    public void Dragged_down_from_the_150_percent_screen_it_lands_under_the_mouse_at_its_usual_size()
    {
        // The drag the on-screen check does: grabbed 171,351 into the 570×780 window on the screen above, and let go at
        // 2854,484 on the main screen. Where it lands depends only on where she let go, not on where Windows put it
        // when its scaling changed on the way down.
        var width = ChatWindowDrag.Rescale(570, 144, 96);
        var height = ChatWindowDrag.Rescale(780, 144, 96);

        Assert.Equal((380, 520), (width, height));
        Assert.Equal((2740, 250), ChatWindowDrag.Follow(2854, 484, 171.0 / 570, 351.0 / 780, width, height, Main));
    }

    [Fact]
    public void Its_middle_stays_on_the_screen_under_the_mouse()
    {
        // Just inside the main screen's top edge, grabbed near its bottom: it would be mostly on the screen above.
        Assert.Equal((886, -259), ChatWindowDrag.Follow(1000, 2, 0.3, 0.9, 380, 520, Main));

        // Just inside the screen above, grabbed near its top: it would be mostly on the main screen.
        Assert.Equal((886, -261), ChatWindowDrag.Follow(1000, -2, 0.3, 0.1, 380, 520, Above));
    }

    [Fact]
    public void On_the_screen_above_negative_coordinates_work()
    {
        Assert.Equal((-385, -1890), ChatWindowDrag.Follow(-100, -1500, 0.5, 0.5, 570, 780, Above));

        // Past its left edge, the middle stops one pixel inside it.
        Assert.Equal((-484, -1390), ChatWindowDrag.Follow(-199, -1000, 0.9, 0.5, 570, 780, Above));
    }

    [Fact]
    public void Without_a_screen_it_just_follows_the_mouse()
    {
        Assert.Equal((4810, 4740), ChatWindowDrag.Follow(5000, 5000, 0.5, 0.5, 380, 520, null));
    }

    [Fact]
    public void A_screen_too_small_to_make_sense_does_not_throw()
    {
        Assert.Equal((-190, -260), ChatWindowDrag.Follow(0, 0, 0.5, 0.5, 380, 520, new ScreenBounds(0, 0, 1, 1)));
    }

    [Theory]
    [InlineData(570, 144u, 96u, 380)]
    [InlineData(780, 144u, 96u, 520)]
    [InlineData(380, 96u, 144u, 570)]
    [InlineData(520, 96u, 144u, 780)]
    [InlineData(381, 96u, 144u, 572)]
    [InlineData(1, 144u, 96u, 1)]
    [InlineData(3, 144u, 96u, 2)]
    [InlineData(380, 96u, 96u, 380)]
    [InlineData(380, 0u, 144u, 380)]
    [InlineData(380, 96u, 0u, 380)]
    public void A_size_is_rescaled_the_way_Windows_does(int size, uint fromDpi, uint toDpi, int expected)
    {
        Assert.Equal(expected, ChatWindowDrag.Rescale(size, fromDpi, toDpi));
    }
}
