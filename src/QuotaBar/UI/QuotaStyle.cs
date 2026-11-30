using System.Windows;
using System.Windows.Media;
using QuotaBar.Core;

namespace QuotaBar.UI;

public enum QuotaLevel { Green, Yellow, Red }

public static class QuotaStyle
{
    /// <summary>Warning colors are always based on the remaining quota. Boundaries are inclusive.</summary>
    public static QuotaLevel ForRemaining(double percent, WarningThresholds? thresholds = null)
    {
        var t = thresholds ?? new WarningThresholds();
        return percent <= t.Red ? QuotaLevel.Red : percent <= t.Yellow ? QuotaLevel.Yellow : QuotaLevel.Green;
    }

    public static Color ColorOf(QuotaLevel level) => level switch
    {
        QuotaLevel.Green => Color.FromRgb(38, 194, 87),
        QuotaLevel.Yellow => Color.FromRgb(250, 196, 15),
        _ => Color.FromRgb(247, 61, 61),
    };

    public static SolidColorBrush Brush(Color color, double opacity = 1)
    {
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(color.A * opacity), color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    public static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => $"{c}{c}"));
        return Color.FromRgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }
}
