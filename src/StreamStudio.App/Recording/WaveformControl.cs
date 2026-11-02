using System.Windows;
using System.Windows.Media;

namespace StreamStudio.App.Recording;

/// <summary>
/// The picture of what was recorded: bars mirrored about the middle, with the part she trimmed away dimmed. It draws
/// only what it is given, and only when that changes.
/// </summary>
internal sealed class WaveformControl : FrameworkElement
{
    /// <summary>How far in from each side the picture starts: half the knob of the sliders under it, so a knob sits on its bar.</summary>
    internal const double SideInset = 9;

    private const double Pad = 8;

    public static readonly DependencyProperty BarsProperty = DependencyProperty.Register(
        nameof(Bars),
        typeof(float[]),
        typeof(WaveformControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StartProperty = DependencyProperty.Register(
        nameof(Start),
        typeof(double),
        typeof(WaveformControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EndProperty = DependencyProperty.Register(
        nameof(End),
        typeof(double),
        typeof(WaveformControl),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush Back = Frozen(0x1B, 0x16, 0x26);
    private static readonly Brush Kept = Frozen(0xA7, 0x8B, 0xFA);
    private static readonly Brush Dimmed = Frozen(0x4B, 0x44, 0x66);
    private static readonly Brush Marker = Frozen(0xE9, 0xE3, 0xFF);
    private static readonly Pen Outline = new(Frozen(0x3A, 0x33, 0x50), 1);

    static WaveformControl()
    {
        Outline.Freeze();
    }

    /// <summary>One value from 0 to 1 for each bar.</summary>
    public float[]? Bars
    {
        get => (float[]?)GetValue(BarsProperty);
        set => SetValue(BarsProperty, value);
    }

    /// <summary>Where the part she keeps starts, from 0 to 1.</summary>
    public double Start
    {
        get => (double)GetValue(StartProperty);
        set => SetValue(StartProperty, value);
    }

    /// <summary>Where the part she keeps ends, from 0 to 1.</summary>
    public double End
    {
        get => (double)GetValue(EndProperty);
        set => SetValue(EndProperty, value);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 2 * SideInset || height <= 2 * Pad)
        {
            return;
        }

        drawing.DrawRoundedRectangle(Back, Outline, new Rect(0.5, 0.5, width - 1, height - 1), 8, 8);
        var bars = Bars;
        if (bars is null || bars.Length == 0)
        {
            return;
        }

        var start = Math.Clamp(Start, 0, 1);
        var end = Math.Clamp(End, start, 1);
        var left = SideInset;
        var span = width - 2 * SideInset;
        var slot = span / bars.Length;
        var barWidth = Math.Max(1, slot * 0.68);
        var middle = height / 2;
        var half = height / 2 - Pad;

        var kept = new StreamGeometry();
        var dimmed = new StreamGeometry();
        using (var keptContext = kept.Open())
        using (var dimmedContext = dimmed.Open())
        {
            for (var i = 0; i < bars.Length; i++)
            {
                var value = float.IsFinite(bars[i]) ? Math.Clamp(bars[i], 0f, 1f) : 0f;

                // A quiet stretch is still drawn, as a thin line, so the picture always shows how long it is.
                var reach = Math.Max(1, value * half);
                var centre = (i + 0.5) / bars.Length;
                AddBar(
                    centre >= start && centre <= end ? keptContext : dimmedContext,
                    left + i * slot + (slot - barWidth) / 2,
                    middle - reach,
                    barWidth,
                    reach * 2);
            }
        }

        kept.Freeze();
        dimmed.Freeze();
        drawing.DrawGeometry(Dimmed, null, dimmed);
        drawing.DrawGeometry(Kept, null, kept);

        if (start > 0 || end < 1)
        {
            drawing.DrawRectangle(Marker, null, new Rect(left + start * span - 1, 4, 2, height - 8));
            drawing.DrawRectangle(Marker, null, new Rect(left + end * span - 1, 4, 2, height - 8));
        }
    }

    private static void AddBar(StreamGeometryContext context, double x, double y, double width, double height)
    {
        context.BeginFigure(new Point(x, y), isFilled: true, isClosed: true);
        context.LineTo(new Point(x + width, y), false, false);
        context.LineTo(new Point(x + width, y + height), false, false);
        context.LineTo(new Point(x, y + height), false, false);
    }

    private static SolidColorBrush Frozen(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
