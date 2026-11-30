using System.Windows.Automation;

namespace QuotaBar.UI;

/// <summary>
/// Finds free horizontal space on the Windows 11 taskbar. The XAML taskbar has no child windows for its
/// buttons, so UI Automation is used to read where Start, search, app buttons, widgets and the tray are.
/// </summary>
public static class TaskbarLayout
{
    public readonly record struct Span(int Left, int Right)
    {
        public int Width => Right - Left;
    }

    /// <summary>Occupied x ranges (physical pixels) and the left edge of the notification area.</summary>
    public sealed record Snapshot(IReadOnlyList<Span> Occupied, int? TrayLeft);

    public static Snapshot? Scan(IntPtr taskbar)
    {
        try
        {
            var root = AutomationElement.FromHandle(taskbar);
            var occupied = new List<Span>();
            int? trayLeft = null;
            foreach (AutomationElement element in root.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                var current = element.Current;
                var rect = current.BoundingRectangle;
                if (rect.IsEmpty || rect.Width <= 0 || rect.Width > 1000) continue;
                var cls = current.ClassName ?? "";
                var span = new Span((int)Math.Floor(rect.Left), (int)Math.Ceiling(rect.Right));
                if (cls.StartsWith("SystemTray.", StringComparison.Ordinal) || cls == "TrayNotifyWnd")
                    trayLeft = Math.Min(trayLeft ?? int.MaxValue, span.Left);
                else if (cls == "ToggleButton" || cls == "Button"
                         || (cls.StartsWith("Taskbar.", StringComparison.Ordinal) && cls.Contains("Button", StringComparison.Ordinal)))
                    occupied.Add(span);
            }
            return new Snapshot(occupied, trayLeft);
        }
        catch { return null; }
    }

    /// <summary>
    /// Next to the tray when the band fits there (like the macOS menu bar); otherwise the widest free gap
    /// (left-aligned, so it does not jump while centered app icons come and go); otherwise next to the tray.
    /// </summary>
    public static int ChooseX(Snapshot? layout, int taskbarLeft, int fallbackTrayLeft, int width, int margin)
    {
        var trayLeft = layout?.TrayLeft ?? fallbackTrayLeft;
        var nextToTray = trayLeft - width - margin;
        if (layout is null) return nextToTray;
        var spans = layout.Occupied.Where(s => s.Right <= trayLeft + 1).OrderBy(s => s.Left).ToList();
        var gaps = new List<Span>();
        var cursor = taskbarLeft;
        foreach (var span in spans)
        {
            if (span.Left > cursor) gaps.Add(new Span(cursor, span.Left));
            cursor = Math.Max(cursor, span.Right);
        }
        if (trayLeft > cursor) gaps.Add(new Span(cursor, trayLeft));
        var needed = width + 2 * margin;
        var last = gaps.LastOrDefault();
        if (gaps.Count > 0 && last.Right >= trayLeft && last.Width >= needed) return nextToTray;
        var widest = gaps.Where(g => g.Width >= needed).OrderByDescending(g => g.Width).FirstOrDefault();
        return widest.Width >= needed ? widest.Left + margin : nextToTray;
    }
}
