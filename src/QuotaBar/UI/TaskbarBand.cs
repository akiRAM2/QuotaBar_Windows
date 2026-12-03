using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using QuotaBar.Core;

namespace QuotaBar.UI;

/// <summary>
/// The same artwork as the macOS menu bar item: service icon, then "5h" and "W" rows with a short bar
/// and a percentage. Coordinates are in macOS points (24pt tall, 82pt per service) times <see cref="Unit"/>.
/// </summary>
public static class BandArtwork
{
    public const double Unit = 1.5;
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    private static readonly Typeface Ui = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public static Size Size(UsageModel model)
    {
        var count = model.VisibleProviders.Count;
        return new Size((count == 0 ? 26 : count * 82) * Unit, 24 * Unit);
    }

    public static void Draw(DrawingContext dc, UsageModel model, bool lightTaskbar, double pixelsPerDip)
    {
        const double u = Unit;
        var label = lightTaskbar ? Colors.Black : Colors.White;
        var visible = model.VisibleProviders;
        if (visible.Count == 0)
        {
            var qb = Text("QB", Ui, 10 * u, QuotaStyle.Brush(label), pixelsPerDip);
            dc.DrawText(qb, new Point((26 * u - qb.Width) / 2, (24 * u - qb.Height) / 2));
            return;
        }
        for (var index = 0; index < visible.Count; index++)
        {
            var provider = visible[index];
            var offset = index * 82 * u;
            var snapshot = model.Snapshot(provider);
            dc.DrawImage(QuotaBar.Artwork.ServiceArtwork.Icon(provider), new Rect(offset, 3 * u, 18 * u, 18 * u));
            var dim = model.IsStale(provider) || model.Error(provider) is not null;
            var textBrush = QuotaStyle.Brush(label, dim ? 0.55 : 1);
            var rows = new (string title, UsageWindow? window, double barTop)[]
            {
                ("5h", snapshot?.FiveHour, 4.5), ("W", snapshot?.Weekly, 15.5),
            };
            foreach (var (title, entry, barTop) in rows)
            {
                var window = entry is not null && !entry.IsExpired(model.Now) ? entry : null;
                double? remaining = window is null ? null : 100 - window.UsedPercent;
                double? displayed = window is null ? null : model.ShowsRemaining ? 100 - window.UsedPercent : window.UsedPercent;
                var center = (barTop + 2) * u;

                var titleText = Text(title, Mono, 8 * u, textBrush, pixelsPerDip);
                dc.DrawText(titleText, new Point(offset + 25 * u - titleText.Width / 2, center - titleText.Height / 2));

                var track = new Rect(offset + 32 * u, barTop * u, 18 * u, 4 * u);
                dc.DrawRoundedRectangle(QuotaStyle.Brush(label, 0.16), null, track, 2 * u, 2 * u);
                var fraction = window is null ? 0 : QuotaStyle.BarFraction(window.UsedPercent, model.ShowsRemaining);
                if (remaining is { } r && fraction > 0)
                {
                    var fill = QuotaStyle.Brush(QuotaStyle.ColorOf(QuotaStyle.LevelFor(100 - r, model.WarningThresholds)), dim ? 0.5 : 1);
                    dc.DrawRoundedRectangle(fill, null, new Rect(track.X, track.Y, track.Width * fraction, track.Height), 2 * u, 2 * u);
                }

                var value = (displayed is { } shown ? $"{(int)Math.Round(shown, MidpointRounding.AwayFromZero)}%" : "—") + (dim ? "*" : "");
                // A used-up quota also shows its number in red.
                var valueBrush = window is not null && QuotaStyle.IsExhausted(window.UsedPercent)
                    ? QuotaStyle.Brush(QuotaStyle.ColorOf(QuotaLevel.Red), dim ? 0.55 : 1) : textBrush;
                var valueText = Text(value, Mono, 8 * u, valueBrush, pixelsPerDip);
                dc.DrawText(valueText, new Point(offset + 53 * u, center - valueText.Height / 2));
            }
        }
    }

    private static FormattedText Text(string text, Typeface typeface, double size, Brush brush, double pixelsPerDip) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush, pixelsPerDip);
}

internal sealed class BandView(UsageModel model) : FrameworkElement
{
    public bool LightTaskbar { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        // Nearly transparent fill so the whole band receives clicks.
        dc.DrawRectangle(QuotaStyle.Brush(Color.FromArgb(1, 0, 0, 0)), null, new Rect(RenderSize));
        BandArtwork.Draw(dc, model, LightTaskbar, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }
}

/// <summary>
/// Windows 11 has no deskbands, so the band is a borderless tool window owned by the taskbar
/// (Shell_TrayWnd) and kept just left of the notification area. Being owned keeps it above the taskbar.
/// </summary>
public sealed class TaskbarBand : Window
{
    private readonly UsageModel _model;
    private readonly BandView _view;
    private readonly DispatcherTimer _tracker;
    private readonly ToolTip _tip = new();
    private readonly DispatcherTimer _hoverDelay;

    private void HideTip()
    {
        _hoverDelay.Stop();
        _tip.IsOpen = false;
    }
    private IntPtr _hwnd;
    private Native.RECT _lastRect;
    private bool _hiddenForFullscreen;

    public event Action? LeftClicked;
    public event Action? OpenDetailsRequested;
    public event Action? QuitRequested;

    public Native.RECT ScreenRect => _lastRect;
    public bool TaskbarAtTop { get; private set; }

    public TaskbarBand(UsageModel model)
    {
        _model = model;
        _view = new BandView(model);
        Title = "QuotaBar 使用枠";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Content = _view;
        Width = BandArtwork.Size(model).Width;
        Height = BandArtwork.Size(model).Height;
        Left = -10000; Top = -10000;
        AutomationProperties_SetName("QuotaBar 使用枠");

        // The band never takes focus, so WPF's automatic tooltips may not appear. Open it on hover ourselves.
        _tip.PlacementTarget = _view;
        _hoverDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _hoverDelay.Tick += (_, _) =>
        {
            _hoverDelay.Stop();
            if (!_view.IsMouseOver) return;
            _model.Now = DateTimeOffset.Now;
            _tip.Content = _model.ResetTooltip;
            _tip.Placement = TaskbarAtTop ? System.Windows.Controls.Primitives.PlacementMode.Bottom
                                          : System.Windows.Controls.Primitives.PlacementMode.Top;
            _tip.IsOpen = true;
        };
        _view.MouseEnter += (_, _) => _hoverDelay.Start();
        _view.MouseLeave += (_, _) => HideTip();

        _view.MouseLeftButtonUp += (_, e) => { e.Handled = true; HideTip(); LeftClicked?.Invoke(); };
        _view.MouseRightButtonUp += (_, e) => { e.Handled = true; HideTip(); ShowMenu(); };

        _tracker = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _tracker.Tick += (_, _) => Reposition();
        SourceInitialized += (_, _) => Attach();
        model.Changed += Refresh;
    }

    private void AutomationProperties_SetName(string name) =>
        System.Windows.Automation.AutomationProperties.SetName(_view, name);

    private void Attach()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.AddExStyle(_hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE, Native.WS_EX_APPWINDOW);
        var taskbar = Native.FindWindow("Shell_TrayWnd", null);
        if (taskbar != IntPtr.Zero) Native.SetWindowLongPtr(_hwnd, Native.GWLP_HWNDPARENT, taskbar);
        Refresh();
        _tracker.Start();
    }

    public void Refresh()
    {
        _view.LightTaskbar = Native.TaskbarUsesLightTheme;
        _tip.Content = _model.ResetTooltip;
        _view.InvalidateVisual();
        Reposition();
    }

    /// <summary>Follows taskbar moves, DPI changes, tray width changes and full-screen apps.</summary>
    private void Reposition()
    {
        if (_hwnd == IntPtr.Zero) return;
        var light = Native.TaskbarUsesLightTheme;
        if (light != _view.LightTaskbar) { _view.LightTaskbar = light; _view.InvalidateVisual(); }

        var taskbar = Native.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero || !Native.GetWindowRect(taskbar, out var bar)) return;
        var monitor = Native.Monitor(taskbar).rcMonitor;
        var taskbarVisible = Math.Min(bar.Bottom, monitor.Bottom) - Math.Max(bar.Top, monitor.Top) > 4;
        var fullscreen = IsForegroundFullscreen();
        if (!taskbarVisible || fullscreen)
        {
            if (IsVisible) { Hide(); _hiddenForFullscreen = true; }
            return;
        }
        if (_hiddenForFullscreen) { _hiddenForFullscreen = false; Show(); }

        // Re-owning keeps working after Explorer restarts.
        if (Native.GetWindowLongPtr(_hwnd, Native.GWLP_HWNDPARENT) != taskbar)
            Native.SetWindowLongPtr(_hwnd, Native.GWLP_HWNDPARENT, taskbar);

        var scale = Native.GetDpiForWindow(taskbar) / 96.0;
        if (scale <= 0) scale = 1;
        var size = BandArtwork.Size(_model);
        var width = (int)Math.Ceiling(size.Width * scale);
        var height = (int)Math.Ceiling(size.Height * scale);
        var right = bar.Right;
        var tray = Native.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out var trayRect) && trayRect.Width > 0)
            right = trayRect.Left;
        ScanLayoutSoon(taskbar);
        var x = TaskbarLayout.ChooseX(_layout, bar.Left, right, width, (int)Math.Round(6 * scale));
        var y = bar.Top + (bar.Height - height) / 2;
        TaskbarAtTop = bar.Top <= monitor.Top && bar.Bottom < monitor.Bottom;
        var rect = new Native.RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
        _lastRect = rect;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, width, height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    private volatile TaskbarLayout.Snapshot? _layout;
    private int _scanning;
    private DateTime _lastScan;

    /// <summary>UI Automation scan (~70 ms) runs off the UI thread at most every 2 seconds.</summary>
    private void ScanLayoutSoon(IntPtr taskbar)
    {
        if ((DateTime.UtcNow - _lastScan).TotalSeconds < 2 || Interlocked.Exchange(ref _scanning, 1) == 1) return;
        _lastScan = DateTime.UtcNow;
        Task.Run(() =>
        {
            var layout = TaskbarLayout.Scan(taskbar);
            var changed = layout is not null && (_layout is null
                || !layout.Occupied.SequenceEqual(_layout.Occupied) || layout.TrayLeft != _layout.TrayLeft);
            if (layout is not null) _layout = layout;
            Interlocked.Exchange(ref _scanning, 0);
            if (changed) Dispatcher.BeginInvoke(Reposition);
        });
    }

    private static bool IsForegroundFullscreen()
    {
        var foreground = Native.GetForegroundWindow();
        if (foreground == IntPtr.Zero) return false;
        var cls = Native.ClassName(foreground);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        if (!Native.GetWindowRect(foreground, out var rect)) return false;
        var monitor = Native.Monitor(foreground).rcMonitor;
        return rect.Left <= monitor.Left && rect.Top <= monitor.Top && rect.Right >= monitor.Right && rect.Bottom >= monitor.Bottom;
    }

    private void ShowMenu()
    {
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        var open = new MenuItem { Header = "詳細画面を開く" };
        open.Click += (_, _) => OpenDetailsRequested?.Invoke();
        var quit = new MenuItem { Header = "アプリを終了" };
        quit.Click += (_, _) => QuitRequested?.Invoke();
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(quit);
        Native.SetForegroundWindow(_hwnd);
        menu.IsOpen = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _tracker.Stop();
        _model.Changed -= Refresh;
        base.OnClosed(e);
    }
}
