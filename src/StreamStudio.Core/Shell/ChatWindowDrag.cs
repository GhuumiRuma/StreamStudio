namespace StreamStudio.Core.Shell;

/// <summary>Where the chat window goes while she drags it, in screen pixels.</summary>
public static class ChatWindowDrag
{
    /// <summary>
    /// The spot she grabbed, as fractions across and down the window (0 to 1). Give it where she pressed the button,
    /// not where the mouse is by the time the press is handled: if she's already moving, the spot would slip from
    /// under the pointer by however far the mouse had gone.
    /// </summary>
    public static (double X, double Y) Grab(double pressX, double pressY, double left, double top, double width, double height) =>
        width <= 0 || height <= 0
            ? (0.5, 0.5)
            : (Math.Clamp((pressX - left) / width, 0, 1), Math.Clamp((pressY - top) / height, 0, 1));

    /// <summary>
    /// Where its top-left corner goes so the spot she grabbed (<paramref name="fractionX"/> across and
    /// <paramref name="fractionY"/> down) stays under the mouse. With a <paramref name="screen"/>, its middle stays on
    /// that screen, so Windows doesn't flip its scaling back and forth.
    /// </summary>
    public static (int Left, int Top) Follow(double cursorX, double cursorY, double fractionX, double fractionY, double width, double height, ScreenBounds? screen)
    {
        var left = cursorX - fractionX * width;
        var top = cursorY - fractionY * height;
        if (screen is not null)
        {
            // Min of Max rather than Math.Clamp, which throws on a screen narrower than 2 pixels.
            left = Math.Min(Math.Max(left, screen.Left + 1 - width / 2), screen.Right - 1 - width / 2);
            top = Math.Min(Math.Max(top, screen.Top + 1 - height / 2), screen.Bottom - 1 - height / 2);
        }

        return ((int)Math.Round(left), (int)Math.Round(top));
    }

    /// <summary>A size in pixels at <paramref name="fromDpi"/>, at <paramref name="toDpi"/> instead, rounded the way Windows does (MulDiv).</summary>
    public static int Rescale(int size, uint fromDpi, uint toDpi) =>
        fromDpi == 0 || toDpi == 0 || fromDpi == toDpi
            ? size
            : (int)Math.Round(size * (double)toDpi / fromDpi, MidpointRounding.AwayFromZero);
}
