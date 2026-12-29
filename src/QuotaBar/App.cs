using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuotaBar.Clients;
using QuotaBar.Core;
using QuotaBar.UI;

namespace QuotaBar;

public sealed class App : Application
{
    private UsageModel _model = null!;
    private TaskbarBand _band = null!;
    private DetailsWindow _details = null!;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--diagnose")) { Native.AttachConsole(-1); return Diagnose(); }
        if (Option(args, "--render-status-preview") is { } statusPath) { Native.AttachConsole(-1); return RenderStatusPreview(statusPath, args); }
        if (Option(args, "--render-preview") is { } panelPath) { Native.AttachConsole(-1); return RenderPanelPreview(panelPath, args); }

        using var single = new Mutex(true, @"Local\QuotaBar.Windows", out var first);
        if (!first) return 0;
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { e.Handled = true; };
        app.Startup += (_, _) => app.Launch(args.Contains("--show"));
        return app.Run();
    }

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private void Launch(bool show)
    {
        _model = new UsageModel();
        _band = new TaskbarBand(_model);
        _details = new DetailsWindow(_model);
        _band.LeftClicked += ToggleDetails;
        _band.OpenDetailsRequested += OpenDetails;
        _band.QuitRequested += Shutdown;
        _details.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Q && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
                Shutdown();
        };
        _band.Show();
        _model.Start();
        if (show) Dispatcher.BeginInvoke(OpenDetails, DispatcherPriority.ApplicationIdle);
    }

    private void ToggleDetails()
    {
        if (_details.IsVisible) { _details.HidePanel(); return; }
        // The click that deactivated (and so closed) the panel must not reopen it.
        if ((DateTime.UtcNow - _details.LastHidden).TotalMilliseconds < 250) return;
        OpenDetails();
    }

    private void OpenDetails() => _details.ShowNear(_band);

    protected override void OnExit(ExitEventArgs e)
    {
        _model?.Stop();
        base.OnExit(e);
    }

    // ---- Command-line tools ---------------------------------------------------------------

    private static int Diagnose()
    {
        var options = new JsonSerializerOptions(UsageStore.Json);
        var clients = new (Provider, Func<UsageSnapshot>)[]
        {
            (Provider.Codex, () => new CodexClient().Fetch()),
            (Provider.Claude, ClaudeCli.FetchUsage),
            (Provider.Antigravity, AntigravityCli.FetchUsage),
        };
        var failed = false;
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        foreach (var (provider, fetch) in clients)
        {
            try { Console.WriteLine(JsonSerializer.Serialize(fetch(), options)); }
            catch (Exception e)
            {
                failed = true;
                Console.Error.WriteLine($"{provider.Title()}: {e.Message}");
            }
        }
        return failed ? 1 : 0;
    }

    private static UsageModel PreviewModel(string[] args)
    {
        var model = new UsageModel(preview: true)
        {
            ShowsRemaining = !args.Contains("--usage-view"),
            WarningSettingsExpanded = args.Contains("--expanded-settings"),
        };
        if (args.Contains("--exhausted-preview"))
        {
            var now = DateTimeOffset.Now;
            model.ReplacePreviewSnapshot(new UsageSnapshot(Provider.Claude, now)
            { FiveHour = new(100, now.AddSeconds(3780)), Weekly = new(99.7, now.AddSeconds(142_200)) });
        }
        if (args.Contains("--update-preview"))
            model.SetPreviewUpdate(new AvailableUpdate("v9.99", new Uri($"https://github.com/{UpdateCheck.Repository}/releases/latest")));
        if (args.Contains("--hide-all"))
            foreach (var provider in ProviderInfo.All)
                model.SetConfiguration(provider, new PollingConfiguration { IsEnabled = false });
        else if (args.Contains("--polling-preview"))
        {
            model.SetConfiguration(Provider.Codex, new PollingConfiguration { IntervalMinutes = 15 });
            model.SetConfiguration(Provider.Antigravity, new PollingConfiguration { IsEnabled = false, IntervalMinutes = 30 });
        }
        return model;
    }

    private static void SavePng(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        Console.WriteLine(Path.GetFullPath(path));
    }

    /// <summary>Renders the taskbar artwork at 3x over a taskbar-colored background.</summary>
    private static int RenderStatusPreview(string path, string[] args)
    {
        var dark = !args.Contains("--light");
        var model = PreviewModel(args);
        var size = BandArtwork.Size(model);

        // --with-tooltip: also draw the hover tooltip (reset times) above the band, like Windows 11 shows it.
        FormattedText? tip = null;
        var tipBox = Size.Empty;
        if (args.Contains("--with-tooltip"))
        {
            tip = new FormattedText(model.ResetTooltip, System.Globalization.CultureInfo.GetCultureInfo("ja-JP"),
                FlowDirection.LeftToRight, new Typeface("Segoe UI Variable Text, Segoe UI, Yu Gothic UI"), 12,
                new SolidColorBrush(dark ? Colors.White : Color.FromRgb(27, 27, 27)), 3);
            tipBox = new Size(tip.Width + 18, tip.Height + 12);
        }
        var tipHeight = tip is null ? 0 : tipBox.Height + 6;
        var width = Math.Max(size.Width, tipBox.IsEmpty ? 0 : tipBox.Width) + 16;
        var height = tipHeight + size.Height + 12;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(3, 3));
            var background = new SolidColorBrush(dark ? Color.FromRgb(28, 28, 28) : Color.FromRgb(238, 238, 238));
            dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
            if (tip is not null)
            {
                var box = new Rect(8, 6, tipBox.Width, tipBox.Height);
                var fill = new SolidColorBrush(dark ? Color.FromRgb(43, 43, 43) : Color.FromRgb(249, 249, 249));
                var border = new Pen(new SolidColorBrush(dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0)), 1);
                dc.DrawRoundedRectangle(fill, border, box, 6, 6);
                dc.DrawText(tip, new Point(box.X + 9, box.Y + 6));
            }
            dc.PushTransform(new TranslateTransform(8, 6 + tipHeight));
            BandArtwork.Draw(dc, model, !dark, 3);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * 3), (int)Math.Ceiling(height * 3), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        SavePng(bitmap, path);
        return 0;
    }

    private static int RenderPanelPreview(string path, string[] args)
    {
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var result = 0;
        app.Startup += (_, _) =>
        {
            var model = PreviewModel(args);
            var window = new DetailsWindow(model) { ShowActivated = false, Left = -4000, Top = 0, Width = 414, Height = 1200 };
            window.ShowPreview();
            app.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var content = (FrameworkElement)window.Content;
                    var bitmap = new RenderTargetBitmap((int)(content.ActualWidth + 24) * 2, (int)(content.ActualHeight + 24) * 2, 192, 192, PixelFormats.Pbgra32);
                    bitmap.Render(content);
                    SavePng(bitmap, path);
                }
                catch (Exception e) { Console.Error.WriteLine(e); result = 1; }
                app.Shutdown();
            }, DispatcherPriority.ApplicationIdle);
        };
        app.Run();
        return result;
    }
}
