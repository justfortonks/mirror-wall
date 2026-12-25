using System.Windows.Media;

namespace MirrorWall;

/// <summary>The colors the Stage draws with, as on the Mac (Theme.swift). A new look goes here
/// rather than as colors hard-coded in windows.</summary>
internal static class Themes
{
    /// <summary>Recording dots and buttons, and trouble.</summary>
    public static Brush RedBrush() => Brushes.Red;

    /// <summary>A slot's status color, as on the Mac: green live; yellow on the way (connecting)
    /// or about to drop (screen off); orange gone; red a problem; gray idle (waiting for a phone,
    /// or stopped). The one place these colors are set, for the wall, the Stage and the strip.</summary>
    public static Brush StatusBrush(SlotState state, bool pictureStuck = false) => pictureStuck ? RedBrush() : state switch
    {
        SlotState.Live => Brushes.LimeGreen,
        SlotState.Connecting or SlotState.Paused => Brushes.Gold,
        SlotState.Disconnected => Brushes.Orange,
        SlotState.Waiting or SlotState.Stopped => Brushes.Gray,
        _ => Brushes.Red,
    };

    /// <summary>Colors a status dot: filled, or a ring while the slot waits for a phone.</summary>
    public static void PaintStatusDot(System.Windows.Shapes.Ellipse dot, SlotState state, bool pictureStuck = false)
    {
        var brush = StatusBrush(state, pictureStuck);
        if (state == SlotState.Waiting)
        {
            dot.Fill = Brushes.Transparent;
            dot.Stroke = brush;
            dot.StrokeThickness = 1.6;
        }
        else
        {
            dot.Fill = brush;
            dot.Stroke = null;
            dot.StrokeThickness = 0;
        }
    }

    // MARK: Stage

    public static Brush StageBackground() => Brushes.Black;

    /// <summary>The Stage's control bar, pills and "Ready for phones" panel.</summary>
    public static Color Panel() => Rgb(0x1A1A1A);

    /// <summary>Text on the control bar's buttons.</summary>
    public static Brush ControlText() => Frozen(Color.FromArgb(217, 255, 255, 255));

    public static Color Rgb(uint hex) => Color.FromRgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);

    public static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
