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
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(3, 3));
            dc.DrawRectangle(new SolidColorBrush(dark ? Color.FromRgb(28, 28, 28) : Color.FromRgb(238, 238, 238)), null,
                new Rect(-8, -6, size.Width + 16, size.Height + 12));
            dc.PushTransform(new TranslateTransform(8, 6));
            BandArtwork.Draw(dc, model, !dark, 3);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling((size.Width + 16) * 3), (int)Math.Ceiling((size.Height + 12) * 3), 96, 96, PixelFormats.Pbgra32);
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
