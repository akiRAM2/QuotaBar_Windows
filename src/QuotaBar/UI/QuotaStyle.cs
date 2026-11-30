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

    /// <summary>
    /// Fraction of the bar to fill (0–1). When the quota is used up (shown as 0% remaining), the whole bar
    /// is filled so the exhausted state stands out instead of looking like an empty track.
    /// </summary>
    public static double BarFraction(double usedPercent, bool showsRemaining)
    {
        if (IsExhausted(usedPercent)) return 1;
        return Math.Clamp((showsRemaining ? 100 - usedPercent : usedPercent) / 100, 0, 1);
    }

    /// <summary>The quota is used up: it is shown as 0% remaining (100% used).</summary>
    public static bool IsExhausted(double usedPercent) =>
        Math.Round(100 - usedPercent, MidpointRounding.AwayFromZero) <= 0;

    /// <summary>Bar color for a window. A used-up quota (shown as 0% remaining) is always red.</summary>
    public static QuotaLevel LevelFor(double usedPercent, WarningThresholds? thresholds = null)
    {
        return IsExhausted(usedPercent) ? QuotaLevel.Red : ForRemaining(100 - usedPercent, thresholds);
    }

    public static Color ColorOf(QuotaLevel level) => level switch
    {
        QuotaLevel.Green => Color.FromRgb(38, 194, 87),
        QuotaLevel.Yellow => Color.FromRgb(250, 196, 15),
        // Darker, orange-leaning red (#D84315) so it differs from green/yellow by lightness too (color-vision friendly).
        _ => Color.FromRgb(216, 67, 21),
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
