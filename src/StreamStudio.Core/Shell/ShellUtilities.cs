using System.Security.Cryptography;
using System.Text;
using StreamStudio.Core.Settings;

namespace StreamStudio.Core.Shell;

public static class SingleInstanceNames
{
    public static string ForRoamingRoot(string roamingRoot)
    {
        var normalized = Path.GetFullPath(roamingRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant()[..16];
        return "Local\\StreamStudio-" + hash;
    }

    public static string ShowEventForMutex(string mutexName) => mutexName + "-show";

    /// <summary>Set by the running copy right after it has shown its window for a second copy.</summary>
    public static string ShownEventForMutex(string mutexName) => mutexName + "-shown";

    /// <summary>Set (and kept set) by the running copy once it has started quitting.</summary>
    public static string ClosingEventForMutex(string mutexName) => mutexName + "-closing";

    /// <summary>Asks the running copy to quit without any questions because an update is being installed.</summary>
    public static string QuitEventForMutex(string mutexName) => mutexName + "-quit";

    /// <summary>Asks the running copy to quit without any questions because Stream Studio is being uninstalled.</summary>
    public static string UninstallEventForMutex(string mutexName) => mutexName + "-uninstall";

    /// <summary>
    /// Test copies only (STREAMSTUDIO_DATA_ROOT set): does what the tray icon's Quit does, for end-to-end tests that
    /// run where there's no taskbar to click.
    /// </summary>
    public static string TrayQuitTestEventForMutex(string mutexName) => mutexName + "-test-tray-quit";
}

public sealed record ScreenBounds(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>A window's edges in whole screen pixels, the way Windows gives them.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public static class WindowPlacementMath
{
    /// <summary>The chat window's size until she resizes it, in pixels at 100% scaling.</summary>
    public const double ChatWindowWidth = 380;
    public const double ChatWindowHeight = 520;

    /// <summary>The smallest chat window, in pixels at 100% scaling: room for the toolbar and a few lines of chat.</summary>
    public const double ChatWindowMinWidth = 260;
    public const double ChatWindowMinHeight = 160;

    /// <summary>The pop-out soundboard's size until she resizes it, in pixels at 100% scaling (0.10.0).</summary>
    public const double SoundboardWindowWidth = 360;
    public const double SoundboardWindowHeight = 320;

    /// <summary>The smallest pop-out soundboard, in pixels at 100% scaling: room for its top row and a row of sounds.</summary>
    public const double SoundboardWindowMinWidth = 220;
    public const double SoundboardWindowMinHeight = 150;

    /// <summary>
    /// The camera window's picture until she resizes it, in pixels at 100% scaling: 16:9 like most cameras, and
    /// big enough that another app capturing it gets a sharp picture.
    /// </summary>
    public const double CameraWindowPictureWidth = 1280;
    public const double CameraWindowPictureHeight = 720;

    /// <summary>
    /// The biggest picture the camera window starts with, in screen pixels: the most the engine draws into it, so at
    /// high scaling it isn't stretched bigger than the picture it gets.
    /// </summary>
    public const double CameraWindowPictureMaxWidth = 1920;
    public const double CameraWindowPictureMaxHeight = 1080;

    /// <summary>The smallest camera window, in screen pixels.</summary>
    public const double CameraWindowMinWidth = 240;
    public const double CameraWindowMinHeight = 160;

    /// <param name="minWidth">A saved width under this is replaced by <paramref name="defaultWidth"/>.</param>
    /// <param name="minHeight">A saved height under this is replaced by <paramref name="defaultHeight"/>.</param>
    public static WindowPlacement Clamp(WindowPlacement? saved, IReadOnlyList<ScreenBounds> screens, double defaultWidth = 1280, double defaultHeight = 820, double minWidth = 960, double minHeight = 640)
    {
        var primary = screens.Count > 0 ? screens[0] : new ScreenBounds(0, 0, 1920, 1080);
        var placement = saved is null ? new WindowPlacement { Width = defaultWidth, Height = defaultHeight } : new WindowPlacement { Left = saved.Left, Top = saved.Top, Width = saved.Width, Height = saved.Height, Maximized = saved.Maximized };
        if (placement.Width < minWidth) placement.Width = Math.Min(defaultWidth, primary.Width);
        if (placement.Height < minHeight) placement.Height = Math.Min(defaultHeight, primary.Height);
        var visible = screens.Any(s => Intersects(placement, s));
        if (!visible)
        {
            placement.Left = primary.Left + Math.Max(0, (primary.Width - placement.Width) / 2);
            placement.Top = primary.Top + Math.Max(0, (primary.Height - placement.Height) / 2);
            placement.Maximized = false;
        }
        return placement;
    }

    /// <summary>
    /// Where the chat window opens, in screen pixels (<paramref name="screens"/> are whole screens, main screen first).
    /// It goes back where she left it, moved fully onto the screen it's mostly on, so none of it is lost past an edge
    /// after a screen was moved or its scaling changed. When it was never moved, or its screen is gone, it goes to the
    /// right side of the main screen.
    /// </summary>
    /// <param name="scale">The main screen's scaling (1.5 for 150%), for the default size.</param>
    public static WindowPlacement ChatWindow(WindowPlacement? saved, IReadOnlyList<ScreenBounds> screens, double scale = 1)
    {
        scale = double.IsFinite(scale) ? Math.Clamp(scale, 1, 5) : 1;
        var primary = screens.Count > 0 ? screens[0] : new ScreenBounds(0, 0, 1920, 1080);
        var fallback = ChatWindowDefault(primary, scale);
        if (saved is null || !IsFinite(saved) || !screens.Any(s => Intersects(saved, s)))
        {
            return fallback;
        }

        var placement = Clamp(saved, screens, fallback.Width, fallback.Height, ChatWindowMinWidth, ChatWindowMinHeight);
        var screen = screens.MaxBy(s => OverlapArea(placement, s)) ?? primary;
        return FitInside(placement, screen);
    }

    /// <summary>
    /// Where the pop-out soundboard opens, in screen pixels (<paramref name="screens"/> are whole screens, main screen
    /// first). Like <see cref="ChatWindow"/>: back where she left it, fully on the screen it's mostly on. When it was never
    /// moved, or its screen is gone, it goes to the left side of the main screen, away from the chat window's spot.
    /// </summary>
    /// <param name="scale">The main screen's scaling (1.5 for 150%), for the default size.</param>
    public static WindowPlacement SoundboardWindow(WindowPlacement? saved, IReadOnlyList<ScreenBounds> screens, double scale = 1)
    {
        scale = double.IsFinite(scale) ? Math.Clamp(scale, 1, 5) : 1;
        var primary = screens.Count > 0 ? screens[0] : new ScreenBounds(0, 0, 1920, 1080);
        var fallback = SoundboardWindowDefault(primary, scale);
        if (saved is null || !IsFinite(saved) || !screens.Any(s => Intersects(saved, s)))
        {
            return fallback;
        }

        var placement = Clamp(saved, screens, fallback.Width, fallback.Height, SoundboardWindowMinWidth, SoundboardWindowMinHeight);
        var screen = screens.MaxBy(s => OverlapArea(placement, s)) ?? primary;
        return FitInside(placement, screen);
    }

    /// <summary>
    /// Where the camera window opens, in screen pixels (<paramref name="screens"/> are whole screens, main screen first).
    /// Like <see cref="ChatWindow"/>: back where she left it, fully on the screen it's mostly on. When it was never
    /// moved, or its screen is gone, it goes in the middle of the main screen with a 16:9 picture.
    /// </summary>
    /// <param name="scale">The main screen's scaling (1.5 for 150%), for the default size.</param>
    /// <param name="frameWidth">How much wider the window is than its picture (its borders), in screen pixels.</param>
    /// <param name="frameHeight">How much taller the window is than its picture (its title bar and borders).</param>
    public static WindowPlacement CameraWindow(WindowPlacement? saved, IReadOnlyList<ScreenBounds> screens, double scale = 1, double frameWidth = 0, double frameHeight = 0)
    {
        scale = double.IsFinite(scale) ? Math.Clamp(scale, 1, 5) : 1;
        frameWidth = double.IsFinite(frameWidth) ? Math.Clamp(frameWidth, 0, 200) : 0;
        frameHeight = double.IsFinite(frameHeight) ? Math.Clamp(frameHeight, 0, 200) : 0;
        var primary = screens.Count > 0 ? screens[0] : new ScreenBounds(0, 0, 1920, 1080);
        var fallback = CameraWindowDefault(primary, scale, frameWidth, frameHeight);
        if (saved is null || !IsFinite(saved) || !screens.Any(s => Intersects(saved, s)))
        {
            return fallback;
        }

        var placement = Clamp(saved, screens, fallback.Width, fallback.Height, CameraWindowMinWidth, CameraWindowMinHeight);
        var screen = screens.MaxBy(s => OverlapArea(placement, s)) ?? primary;
        return FitInside(placement, screen);
    }

    /// <summary>
    /// The window's size for a picture of <paramref name="pictureWidth"/> × <paramref name="pictureHeight"/> screen
    /// pixels, kept to <paramref name="screen"/> with the same shape, so the picture fills the window with no black bars.
    /// </summary>
    public static (double Width, double Height) CameraWindowSize(double pictureWidth, double pictureHeight, ScreenBounds screen, double frameWidth = 0, double frameHeight = 0)
    {
        if (!double.IsFinite(pictureWidth) || !double.IsFinite(pictureHeight) || pictureWidth <= 0 || pictureHeight <= 0)
        {
            pictureWidth = CameraWindowPictureWidth;
            pictureHeight = CameraWindowPictureHeight;
        }

        frameWidth = double.IsFinite(frameWidth) ? Math.Clamp(frameWidth, 0, 200) : 0;
        frameHeight = double.IsFinite(frameHeight) ? Math.Clamp(frameHeight, 0, 200) : 0;
        var room = Math.Min(1, Math.Min((screen.Width - frameWidth) / pictureWidth, (screen.Height - frameHeight) / pictureHeight));
        room = Math.Max(room, 0.01);
        var width = Math.Max(Math.Round(pictureWidth * room), CameraWindowMinWidth - frameWidth);
        var height = Math.Max(Math.Round(pictureHeight * room), CameraWindowMinHeight - frameHeight);
        return (width + frameWidth, height + frameHeight);
    }

    /// <summary>
    /// The same size and spot, moved (and shrunk if it's bigger than the screen) so all of it is on <paramref name="screen"/>.
    /// </summary>
    public static WindowPlacement FitInside(WindowPlacement placement, ScreenBounds screen)
    {
        var width = Math.Min(placement.Width, screen.Width);
        var height = Math.Min(placement.Height, screen.Height);
        return new WindowPlacement
        {
            Left = Math.Clamp(placement.Left, screen.Left, screen.Right - width),
            Top = Math.Clamp(placement.Top, screen.Top, screen.Bottom - height),
            Width = width,
            Height = height,
        };
    }

    /// <summary>
    /// Where the camera window goes while she drags one of its edges or corners to <paramref name="proposed"/> (the
    /// whole window, in screen pixels). Its picture keeps the shape of <paramref name="pictureWidth"/> ×
    /// <paramref name="pictureHeight"/>, so it never gets black bars; it stays between the smallest window and the
    /// biggest picture the engine draws; and the edge or corner opposite the one she holds stays put.
    /// </summary>
    /// <param name="edge">Which one she holds, as Windows numbers them (WMSZ_*: 1 left, 2 right, 3 top, 4 top left,
    /// 5 top right, 6 bottom, 7 bottom left, 8 bottom right). Anything else leaves the window as proposed.</param>
    /// <param name="frameWidth">How much wider the window is than its picture (its borders).</param>
    /// <param name="frameHeight">How much taller the window is than its picture (its title bar and borders).</param>
    public static PixelRect CameraWindowSizing(int edge, PixelRect proposed, int frameWidth, int frameHeight, int pictureWidth, int pictureHeight)
    {
        if (edge is < 1 or > 8)
        {
            return proposed;
        }

        if (pictureWidth <= 0 || pictureHeight <= 0)
        {
            pictureWidth = (int)CameraWindowPictureWidth;
            pictureHeight = (int)CameraWindowPictureHeight;
        }

        frameWidth = Math.Clamp(frameWidth, 0, 200);
        frameHeight = Math.Clamp(frameHeight, 0, 200);

        // How big the picture is, as a share of its own size: dragging a side sets it from that side, a corner from
        // whichever way she dragged further.
        var byWidth = (double)(proposed.Width - frameWidth) / pictureWidth;
        var byHeight = (double)(proposed.Height - frameHeight) / pictureHeight;
        var scale = edge switch
        {
            1 or 2 => byWidth,
            3 or 6 => byHeight,
            _ => Math.Max(byWidth, byHeight),
        };

        var smallest = Math.Max((CameraWindowMinWidth - frameWidth) / pictureWidth, (CameraWindowMinHeight - frameHeight) / pictureHeight);
        smallest = Math.Max(smallest, 2.0 / Math.Min(pictureWidth, pictureHeight));
        var biggest = Math.Max(smallest, Math.Min(CameraWindowPictureMaxWidth / pictureWidth, CameraWindowPictureMaxHeight / pictureHeight));
        scale = Math.Clamp(double.IsFinite(scale) ? scale : smallest, smallest, biggest);

        var width = (int)Math.Round(pictureWidth * scale) + frameWidth;
        var height = (int)Math.Round(pictureHeight * scale) + frameHeight;
        var left = edge is 1 or 4 or 7 ? proposed.Right - width : proposed.Left;
        var top = edge is 3 or 4 or 5 ? proposed.Bottom - height : proposed.Top;
        return new PixelRect(left, top, left + width, top + height);
    }

    /// <summary>
    /// Where a <paramref name="pictureWidth"/> × <paramref name="pictureHeight"/> picture goes in the camera window's
    /// <paramref name="boxWidth"/> × <paramref name="boxHeight"/> picture area: as big as fits with its shape, in the
    /// middle, with black bars only where the shapes differ. Within 2 pixels of filling it, it fills it, since a bar that
    /// thin is only rounding. Empty when either has no size.
    /// </summary>
    public static PixelRect CameraPictureBox(int pictureWidth, int pictureHeight, int boxWidth, int boxHeight)
    {
        if (pictureWidth <= 0 || pictureHeight <= 0 || boxWidth <= 0 || boxHeight <= 0)
        {
            return default;
        }

        long width;
        long height;
        if ((long)pictureWidth * boxHeight >= (long)pictureHeight * boxWidth)
        {
            width = boxWidth;
            height = (((long)pictureHeight * boxWidth * 2) + pictureWidth) / (2L * pictureWidth);
        }
        else
        {
            height = boxHeight;
            width = (((long)pictureWidth * boxHeight * 2) + pictureHeight) / (2L * pictureHeight);
        }

        if (boxWidth - width <= 2 && boxHeight - height <= 2)
        {
            width = boxWidth;
            height = boxHeight;
        }

        width = Math.Clamp(width, 1, boxWidth);
        height = Math.Clamp(height, 1, boxHeight);
        var left = (int)((boxWidth - width) / 2);
        var top = (int)((boxHeight - height) / 2);
        return new PixelRect(left, top, left + (int)width, top + (int)height);
    }

    /// <summary>The right side of the main screen, halfway down, clear of the edge.</summary>
    private static WindowPlacement ChatWindowDefault(ScreenBounds primary, double scale)
    {
        var width = Math.Min(Math.Round(ChatWindowWidth * scale), primary.Width);
        var height = Math.Min(Math.Round(ChatWindowHeight * scale), primary.Height);
        var gap = Math.Round(Math.Max(48 * scale, width * 0.2));
        return new WindowPlacement
        {
            Left = Math.Max(primary.Left, primary.Right - width - gap),
            Top = primary.Top + Math.Round((primary.Height - height) / 2),
            Width = width,
            Height = height,
        };
    }

    /// <summary>The left side of the main screen, halfway down, clear of the edge.</summary>
    private static WindowPlacement SoundboardWindowDefault(ScreenBounds primary, double scale)
    {
        var width = Math.Min(Math.Round(SoundboardWindowWidth * scale), primary.Width);
        var height = Math.Min(Math.Round(SoundboardWindowHeight * scale), primary.Height);
        var gap = Math.Round(Math.Max(48 * scale, width * 0.2));
        return new WindowPlacement
        {
            Left = Math.Min(primary.Left + gap, primary.Right - width),
            Top = primary.Top + Math.Round((primary.Height - height) / 2),
            Width = width,
            Height = height,
        };
    }

    /// <summary>
    /// The middle of the main screen, with a 16:9 picture no bigger than two thirds of the screen, or than the engine draws.
    /// </summary>
    private static WindowPlacement CameraWindowDefault(ScreenBounds primary, double scale, double frameWidth, double frameHeight)
    {
        var room = new ScreenBounds(primary.Left, primary.Top, primary.Width * 2 / 3, primary.Height * 2 / 3);
        var pictureWidth = Math.Min(CameraWindowPictureWidth * scale, CameraWindowPictureMaxWidth);
        var pictureHeight = Math.Min(CameraWindowPictureHeight * scale, CameraWindowPictureMaxHeight);
        var (width, height) = CameraWindowSize(pictureWidth, pictureHeight, room, frameWidth, frameHeight);
        width = Math.Min(width, primary.Width);
        height = Math.Min(height, primary.Height);
        return new WindowPlacement
        {
            Left = primary.Left + Math.Round((primary.Width - width) / 2),
            Top = primary.Top + Math.Round((primary.Height - height) / 2),
            Width = width,
            Height = height,
        };
    }

    private static bool IsFinite(WindowPlacement p) => double.IsFinite(p.Left) && double.IsFinite(p.Top) && double.IsFinite(p.Width) && double.IsFinite(p.Height) && p.Width > 0 && p.Height > 0;

    private static double OverlapArea(WindowPlacement p, ScreenBounds s)
    {
        var width = Math.Min(p.Left + p.Width, s.Right) - Math.Max(p.Left, s.Left);
        var height = Math.Min(p.Top + p.Height, s.Bottom) - Math.Max(p.Top, s.Top);
        return width > 0 && height > 0 ? width * height : 0;
    }

    private static bool Intersects(WindowPlacement p, ScreenBounds s)
    {
        var width = Math.Min(p.Width, s.Width);
        var height = Math.Min(p.Height, s.Height);
        var left = Math.Max(p.Left, s.Left);
        var top = Math.Max(p.Top, s.Top);
        var right = Math.Min(p.Left + width, s.Right);
        var bottom = Math.Min(p.Top + height, s.Bottom);
        return right - left >= 80 && bottom - top >= 80;
    }
}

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

public static class RunKeyCommand
{
    public const string ValueName = "StreamStudio";

    public static string Format(string exePath) => $"\"{exePath}\" --minimized";

    // Velopack installs a small launcher next to current\ that always starts the newest version. It is
    // named after the package title ("Stream Studio.exe"); the exe name is a fallback if the title changes.
    private static readonly string[] VelopackStubNames = ["Stream Studio.exe", "StreamStudio.exe"];

    public static string ResolveLaunchExe(string processPath)
    {
        if (InstallRootFor(processPath) is { } root)
        {
            foreach (var name in VelopackStubNames)
            {
                var stub = Path.Combine(root, name);
                if (File.Exists(stub)) return stub;
            }
        }
        return processPath;
    }

    /// <summary>The Velopack install folder (the parent of current\), or null when not running from an install.</summary>
    public static string? InstallRootFor(string processPath)
    {
        var current = new FileInfo(processPath).Directory;
        return current?.Name.Equals("current", StringComparison.OrdinalIgnoreCase) == true && current.Parent is not null
            ? current.Parent.FullName
            : null;
    }

    /// <summary>True when a Run-key command starts an exe inside <paramref name="installRoot"/>.</summary>
    public static bool PointsInto(string? command, string installRoot)
    {
        if (string.IsNullOrWhiteSpace(command) || string.IsNullOrWhiteSpace(installRoot)) return false;
        var text = command.Trim();
        string exe;
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end <= 1) return false;
            exe = text[1..end];
        }
        else
        {
            var space = text.IndexOf(' ');
            exe = space < 0 ? text : text[..space];
        }
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installRoot)) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(exe).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}

public static class WebViewRuntimeAvailability
{
    public static bool IsAvailable(Func<string?> getVersionString)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(getVersionString());
        }
        catch
        {
            return false;
        }
    }
}

public static class WebViewBrowserArguments
{
    public static string Build(bool isTestCopy, string? devToolsPort)
    {
        var args = "--autoplay-policy=no-user-gesture-required";
        if (!isTestCopy) return args;

        if (int.TryParse(devToolsPort, out var port) && port is > 1024 and < 65536)
            args += $" --remote-debugging-port={port}";
        return args + " --disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows";
    }
}

public static class ExternalUrlPolicy
{
    public static Uri? ParseAllowed(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        return uri.Scheme is "http" or "https" or "mailto" ? uri : null;
    }
}
