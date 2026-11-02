using System.Windows;
using System.Windows.Media;

namespace StreamStudio.App.Recording;

/// <summary>
/// How loud a source is right now, as a bar. It is for the eyes only: a screen reader isn't told about it, because a
/// number changing twenty times a second is noise, not help.
/// </summary>
internal sealed class LevelMeter : FrameworkElement
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level),
        typeof(int),
        typeof(LevelMeter),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Brush Track = Frozen(0x2A, 0x24, 0x38);
    private static readonly Brush Fill = Frozen(0x5E, 0xEA, 0xD4);

    /// <summary>From 0 (quiet) to 100 (as loud as it gets).</summary>
    public int Level
    {
        get => (int)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var radius = height / 2;
        drawing.DrawRoundedRectangle(Track, null, new Rect(0, 0, width, height), radius, radius);
        var filled = width * Math.Clamp(Level, 0, 100) / 100.0;
        if (filled >= 1)
        {
            drawing.DrawRoundedRectangle(Fill, null, new Rect(0, 0, filled, height), radius, radius);
        }
    }

    private static SolidColorBrush Frozen(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
