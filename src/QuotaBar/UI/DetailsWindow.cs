using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using QuotaBar.Clients;
using QuotaBar.Core;

namespace QuotaBar.UI;

internal sealed record Palette(bool Light)
{
    public Color Background => Light ? QuotaStyle.Hex("#f3f3f3") : QuotaStyle.Hex("#202020");
    public Color Card => Light ? QuotaStyle.Hex("#ffffff") : QuotaStyle.Hex("#2b2b2b");
    public Color Primary => Light ? QuotaStyle.Hex("#1b1b1b") : QuotaStyle.Hex("#ffffff");
    public Color Secondary => Light ? QuotaStyle.Hex("#616161") : QuotaStyle.Hex("#c5c5c5");
    public Color Border => Light ? Color.FromArgb(20, 0, 0, 0) : Color.FromArgb(28, 255, 255, 255);
    public Color Accent => Light ? QuotaStyle.Hex("#005fb8") : QuotaStyle.Hex("#60cdff");
    public Color Orange => Light ? QuotaStyle.Hex("#c25e00") : QuotaStyle.Hex("#ffa348");
    public Brush B(Color c, double opacity = 1) => QuotaStyle.Brush(c, opacity);
}

/// <summary>The details panel: the same contents as the macOS PopoverView.</summary>
public sealed class DetailsWindow : Window
{
    private const double PanelWidth = 390;
    private const double ShadowMargin = 12;
    private const double CardGap = 17;
    private readonly UsageModel _model;
    private readonly List<Action> _updaters = [];
    private readonly Dictionary<Provider, Border> _cardByProvider = [];
    private Palette _palette = new(true);
    private ScrollViewer _scroll = new();
    private StackPanel _root = new();
    private StackPanel _cardsPanel = new();
    private bool _updating;
    private TaskbarBand? _band;
    private Border? _dragCard;
    private Border? _dragHandle;
    private Provider _dragProvider;
    private bool _dragActive;
    private Point _dragDownPoint;
    private double _dragGrabOffset;
    private List<Provider>? _dragOriginalOrder;
    public DateTime LastHidden { get; private set; }

    public DetailsWindow(UsageModel model)
    {
        _model = model;
        Title = "QuotaBar";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Manual;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Yu Gothic UI");
        Deactivated += (_, _) => { if (IsVisible) HidePanel(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (_dragCard is not null) { FinishDrag(commit: false); e.Handled = true; return; }
            HidePanel();
        };
        SourceInitialized += (_, _) =>
            Native.AddExStyle(new WindowInteropHelper(this).Handle, Native.WS_EX_TOOLWINDOW, Native.WS_EX_APPWINDOW);
        model.Changed += () =>
        {
            if (!IsVisible) return;
            Update();
            // Collapsing or expanding a card changes the content height; shrink or grow the panel to fit.
            if (_band is { } band) Dispatcher.BeginInvoke(() => { if (IsVisible) Position(band); });
        };
    }

    public void HidePanel()
    {
        LastHidden = DateTime.UtcNow;
        Hide();
    }

    public void ShowNear(TaskbarBand band)
    {
        _band = band;
        _model.Now = DateTimeOffset.Now;
        _model.ReloadClaudeFromStore();
        Build();
        Update();
        Opacity = 0;
        Show();
        Position(band);
        Opacity = 1;
        Activate();
        Native.SetForegroundWindow(new WindowInteropHelper(this).Handle);
    }

    /// <summary>Off-screen render for --render-preview.</summary>
    public void ShowPreview()
    {
        Build();
        Update();
        SizeToContent = SizeToContent.Height;
        Width = PanelWidth + 2 * ShadowMargin;
        Show();
        UpdateLayout();
        Update();
    }

    // ---- Placement ------------------------------------------------------------------------

    /// <summary>All rectangles are physical screen pixels, including negative origins on secondary displays.</summary>
    public static Native.RECT Placement(Native.RECT anchor, int desiredWidth, int desiredHeight, Native.RECT work,
                                        bool below, int margin, int gap)
    {
        var inset = Math.Max(0, Math.Min(margin, Math.Min(work.Width, work.Height) / 4));
        int left = work.Left + inset, right = work.Right - inset, top = work.Top + inset, bottom = work.Bottom - inset;
        var width = Math.Max(1, Math.Min(desiredWidth, right - left));
        var x = Math.Min(Math.Max(anchor.Left + anchor.Width / 2 - width / 2, left), right - width);
        if (below)
        {
            var start = Math.Min(bottom - 1, Math.Max(top, anchor.Bottom + gap));
            var height = Math.Max(1, Math.Min(desiredHeight, bottom - start));
            return new Native.RECT { Left = x, Top = start, Right = x + width, Bottom = start + height };
        }
        var end = Math.Max(top + 1, Math.Min(bottom, anchor.Top - gap));
        var h = Math.Max(1, Math.Min(desiredHeight, end - top));
        return new Native.RECT { Left = x, Top = end - h, Right = x + width, Bottom = end };
    }

    private void Position(TaskbarBand band)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var bandHwnd = new WindowInteropHelper(band).Handle;
        var scale = Native.GetDpiForWindow(bandHwnd) / 96.0;
        if (scale <= 0) scale = 1;
        _root.Measure(new Size(PanelWidth - 2, double.PositiveInfinity));
        var desiredDip = _root.DesiredSize.Height + 2 * ShadowMargin;
        var work = Native.Monitor(bandHwnd).rcWork;
        var shadow = (int)Math.Round(ShadowMargin * scale);
        var frame = Placement(band.ScreenRect, (int)Math.Ceiling((PanelWidth + 2 * ShadowMargin) * scale),
            (int)Math.Ceiling(desiredDip * scale), work, band.TaskbarAtTop, Math.Max(0, (int)(8 * scale) - shadow), Math.Max(0, (int)(6 * scale) - shadow));
        if (Native.GetWindowRect(hwnd, out var current) && current.Left == frame.Left && current.Top == frame.Top
            && current.Width == frame.Width && current.Height == frame.Height) return;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, frame.Left, frame.Top, frame.Width, frame.Height, Native.SWP_SHOWWINDOW);
    }

    // ---- Content --------------------------------------------------------------------------

    private void Build()
    {
        _palette = new Palette(Native.AppsUseLightTheme);
        _updaters.Clear();
        _cardByProvider.Clear();
        _dragCard = null;
        _dragHandle = null;
        _dragActive = false;
        _dragOriginalOrder = null;
        var p = _palette;
        Foreground = p.B(p.Primary);

        _root = new StackPanel { Margin = new Thickness(19) };
        _root.Children.Add(Header());
        _root.Children.Add(UpdateNotice());
        _root.Children.Add(Gap(CardGap));
        _root.Children.Add(ModePicker());
        _root.Children.Add(Gap(CardGap));
        _cardsPanel = new StackPanel();
        foreach (var provider in _model.ProviderOrder)
        {
            var card = ProviderCard(provider);
            _cardByProvider[provider] = card;
            _cardsPanel.Children.Add(card);
        }
        ApplyCardMargins();
        _root.Children.Add(_cardsPanel);
        _root.Children.Add(Gap(CardGap));
        var general = Small("", 11, p.Orange, wrap: true);
        _updaters.Add(() =>
        {
            general.Text = _model.GeneralError ?? "";
            general.Visibility = _model.GeneralError is null ? Visibility.Collapsed : Visibility.Visible;
        });
        _root.Children.Add(general);
        _root.Children.Add(new Border { Height = 1, Background = p.B(p.Border) });
        _root.Children.Add(Gap(10));
        _root.Children.Add(WarningSettings());
        _root.Children.Add(Gap(10));
        _root.Children.Add(new Border { Height = 1, Background = p.B(p.Border) });
        _root.Children.Add(Gap(10));
        _root.Children.Add(Footer());

        _scroll = new ScrollViewer
        {
            Content = _root,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        Content = new Border
        {
            Margin = new Thickness(ShadowMargin),
            CornerRadius = new CornerRadius(14),
            Background = p.B(p.Background),
            BorderBrush = p.B(p.Border),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = p.Light ? 0.22 : 0.5, Direction = 270 },
            Child = new Border { CornerRadius = new CornerRadius(14), ClipToBounds = true, Child = _scroll },
        };
    }

    private void Update()
    {
        _updating = true;
        try
        {
            if (!_dragActive) SyncCardOrder();
            foreach (var update in _updaters) update();
        }
        finally { _updating = false; }
    }

    private static FrameworkElement Gap(double height) => new Border { Height = height };

    private TextBlock Small(string text, double size, Color color, bool wrap = false, FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = _palette.B(color),
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        FontWeight = weight ?? FontWeights.Normal,
    };

    private FrameworkElement Header()
    {
        var p = _palette;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titles = new StackPanel();
        titles.Children.Add(Small("QuotaBar", 21, p.Primary, weight: FontWeights.SemiBold));
        titles.Children.Add(Small("AIサービスの使用量と残量を確認", 11, p.Secondary));
        grid.Children.Add(titles);

        var refresh = IconButton("", "表示中のサービスを今すぐ更新");
        refresh.Click += (_, _) => _model.Refresh();
        _updaters.Add(() =>
        {
            refresh.IsEnabled = !_model.Refreshing && _model.VisibleProviders.Count > 0;
            refresh.Content = Glyph(_model.Refreshing ? "" : "", refresh.IsEnabled ? p.Primary : p.Secondary);
        });
        Grid.SetColumn(refresh, 1);
        grid.Children.Add(refresh);

        var options = IconButton("", "オプション");
        options.Click += (_, _) => OptionsMenu(options);
        Grid.SetColumn(options, 2);
        grid.Children.Add(options);
        return grid;
    }

    /// <summary>Shown only when GitHub has a newer release than this build.</summary>
    private FrameworkElement UpdateNotice()
    {
        var p = _palette;
        var text = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = p.B(p.Primary) };
        var box = new Border
        {
            Margin = new Thickness(0, CardGap, 0, 0), Padding = new Thickness(12, 9, 12, 9), CornerRadius = new CornerRadius(10),
            Background = p.B(p.Accent, 0.12), BorderBrush = p.B(p.Accent, 0.45), BorderThickness = new Thickness(1),
            Child = text,
        };
        _updaters.Add(() =>
        {
            var update = _model.AvailableUpdate;
            box.Visibility = update is null ? Visibility.Collapsed : Visibility.Visible;
            if (update is null) return;
            text.Inlines.Clear();
            text.Inlines.Add(new System.Windows.Documents.Run($"新しい版 {update.Tag} があります（いまは {UpdateCheck.Tag(UpdateCheck.Current)}）") { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new System.Windows.Documents.LineBreak());
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("リリースページを開く ↗"))
            {
                NavigateUri = update.Page, Foreground = p.B(p.Accent), TextDecorations = null,
            };
            link.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            text.Inlines.Add(link);
        });
        return box;
    }

    private void OptionsMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var login = new MenuItem { Header = "ログイン時に起動", IsCheckable = true, IsChecked = LaunchAtLogin.IsEnabled };
        login.Click += (_, _) =>
        {
            try { LaunchAtLogin.Set(login.IsChecked); _model.GeneralError = null; }
            catch { _model.GeneralError = "ログイン時の起動を設定できませんでした。Windowsの設定 > アプリ > スタートアップで確認してください。"; }
            _model.Notify();
        };
        var quit = new MenuItem { Header = "アプリを終了", InputGestureText = "Ctrl+Q" };
        quit.Click += (_, _) => Application.Current.Shutdown();
        menu.Items.Add(login);
        menu.Items.Add(new Separator());
        menu.Items.Add(quit);
        menu.IsOpen = true;
    }

    private Button IconButton(string glyph, string tip) => new()
    {
        Content = Glyph(glyph, _palette.Primary),
        ToolTip = tip,
        Width = 32, Height = 32,
        Margin = new Thickness(4, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
        Cursor = Cursors.Hand,
        Template = FlatTemplate(),
    };

    private TextBlock Glyph(string glyph, Color color) => new()
    {
        Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15,
        Foreground = _palette.B(color), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    };

    private ControlTemplate FlatTemplate()
    {
        var template = new ControlTemplate(typeof(ButtonBase));
        var border = new FrameworkElementFactory(typeof(Border), "bg");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        template.VisualTree = border;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, _palette.B(_palette.Primary, 0.07), "bg"));
        template.Triggers.Add(hover);
        return template;
    }

    /// <summary>Segmented control: 使用量 / 残量. Switches both the taskbar and this panel.</summary>
    private FrameworkElement ModePicker()
    {
        var p = _palette;
        var outer = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(3),
            Background = p.B(p.Primary, 0.06), BorderBrush = p.B(p.Border), BorderThickness = new Thickness(1),
            ToolTip = "タスクバーと詳細画面の数値・バーを、使用量と残量で切り替えます",
        };
        var grid = new UniformGrid { Columns = 2 };
        foreach (var (label, remaining) in new[] { ("使用量", false), ("残量", true) })
        {
            var text = Small(label, 12, p.Primary);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            var segment = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(0, 4, 0, 4), Child = text, Cursor = Cursors.Hand };
            segment.MouseLeftButtonUp += (_, _) => _model.ShowsRemaining = remaining;
            _updaters.Add(() =>
            {
                var selected = _model.ShowsRemaining == remaining;
                segment.Background = selected ? p.B(p.Card) : Brushes.Transparent;
                segment.Effect = selected ? new DropShadowEffect { BlurRadius = 3, ShadowDepth = 0.5, Opacity = 0.15, Direction = 270 } : null;
                text.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            });
            grid.Children.Add(segment);
        }
        outer.Child = grid;
        return outer;
    }

    private Border ProviderCard(Provider provider)
    {
        var p = _palette;
        var stack = new StackPanel();
        var card = new Border
        {
            Padding = new Thickness(15), CornerRadius = new CornerRadius(14),
            Background = p.B(p.Card, 0.85), BorderBrush = p.B(p.Border), BorderThickness = new Thickness(1),
            RenderTransform = new TranslateTransform(),
            Tag = provider,
            Child = stack,
        };

        // Heading: grip -> icon & name -> toggle -> interval -> last update
        var head = new DockPanel { LastChildFill = true, Background = Brushes.Transparent };
        var updated = Small("未取得", 10, p.Secondary);
        updated.VerticalAlignment = VerticalAlignment.Center;
        updated.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(updated, Dock.Right);

        var interval = new ComboBox
        {
            Width = 70, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
            ToolTip = $"{provider.Title()}の更新間隔",
        };
        foreach (var minutes in PollingConfiguration.AllowedMinutes)
            interval.Items.Add(new ComboBoxItem { Content = $"{minutes}分", Tag = minutes });
        interval.SelectionChanged += (_, _) =>
        {
            if (_updating || interval.SelectedItem is not ComboBoxItem { Tag: int minutes }) return;
            _model.SetConfiguration(provider, _model.Configuration(provider) with { IntervalMinutes = minutes });
        };
        DockPanel.SetDock(interval, Dock.Right);

        var toggle = Switch($"ONでタスクバー表示と自動更新を開始 OFFで停止して詳細を折りたたみ");
        System.Windows.Automation.AutomationProperties.SetName(toggle, $"{provider.Title()}の表示と自動更新");
        toggle.Click += (_, _) =>
            _model.SetConfiguration(provider, _model.Configuration(provider) with { IsEnabled = toggle.IsChecked == true });
        DockPanel.SetDock(toggle, Dock.Right);

        var handle = DragHandle();
        var name = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = "ドラッグで表示順を変更（タスクバーにも連動）",
        };
        name.Children.Add(handle);
        name.Children.Add(new Image { Source = QuotaBar.Artwork.ServiceArtwork.Icon(provider), Width = 30, Height = 30 });
        var title = Small(provider.Title(), 14, p.Primary, weight: FontWeights.SemiBold);
        title.Margin = new Thickness(7, 0, 0, 0);
        title.VerticalAlignment = VerticalAlignment.Center;
        name.Children.Add(title);

        card.MouseEnter += (_, _) => handle.Opacity = 0.85;
        card.MouseLeave += (_, _) => { if (!ReferenceEquals(_dragCard, card)) handle.Opacity = 0.4; };
        head.MouseLeftButtonDown += (_, e) => OnCardHeaderMouseDown(provider, card, handle, head, e);
        head.MouseMove += (_, e) => OnCardHeaderMouseMove(e);
        head.MouseLeftButtonUp += (_, e) =>
        {
            if (!ReferenceEquals(_dragCard, card)) return;
            e.Handled = true;
            FinishDrag(commit: true);
        };
        head.LostMouseCapture += (_, _) => { if (ReferenceEquals(_dragCard, card)) FinishDrag(commit: true); };
        head.MouseRightButtonUp += (_, e) =>
        {
            if (IsInteractiveControl(e.OriginalSource as DependencyObject)) return;
            e.Handled = true;
            ShowCardOrderMenu(provider);
        };

        head.Children.Add(updated);
        head.Children.Add(interval);
        head.Children.Add(toggle);
        head.Children.Add(name);
        stack.Children.Add(head);
        // Disabled services collapse to icon, name and switch.
        var details = new StackPanel();
        stack.Children.Add(details);

        _updaters.Add(() =>
        {
            var configuration = _model.Configuration(provider);
            toggle.IsChecked = configuration.IsEnabled;
            var shown = configuration.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            interval.Visibility = updated.Visibility = details.Visibility = shown;
            interval.SelectedItem = interval.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == configuration.IntervalMinutes);
            if (_model.Snapshot(provider)?.UpdatedAt is { } at)
            {
                var local = at.ToLocalTime();
                updated.Text = local.ToString("H:mm");
                updated.Foreground = p.B(_model.IsStale(provider) ? p.Orange : p.Secondary);
                updated.ToolTip = "最終更新 " + local.ToString("yyyy年M月d日(ddd) H:mm:ss");
            }
            else { updated.Text = "未取得"; updated.Foreground = p.B(p.Secondary); updated.ToolTip = null; }
        });

        if (provider == Provider.Antigravity)
        {
            var groupPicker = new ComboBox { FontSize = 11, Margin = new Thickness(0, 14, 0, 0), ToolTip = "モデル枠" };
            groupPicker.SelectionChanged += (_, _) =>
            {
                if (!_updating && groupPicker.SelectedItem is string name) _model.AntigravityGroup = name;
            };
            details.Children.Add(groupPicker);
            _updaters.Add(() =>
            {
                var groups = _model.AntigravityGroups.Select(g => g.Name).ToList();
                groupPicker.Visibility = groups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                if (!groupPicker.Items.Cast<string>().SequenceEqual(groups))
                {
                    groupPicker.Items.Clear();
                    foreach (var g in groups) groupPicker.Items.Add(g);
                }
                groupPicker.SelectedItem = groups.Contains(_model.AntigravityGroup) ? _model.AntigravityGroup : groups.FirstOrDefault();
            });
        }

        details.Children.Add(WindowRow(provider, "5時間", s => s?.FiveHour));
        details.Children.Add(WindowRow(provider, "週間", s => s?.Weekly));

        var error = Small("", 10, p.Orange, wrap: true);
        error.Margin = new Thickness(0, 14, 0, 0);
        details.Children.Add(error);
        _updaters.Add(() =>
        {
            var message = _model.Error(provider);
            error.Text = message is null ? "" : "ⓘ " + message;
            error.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        });

        if (provider == Provider.Claude)
        {
            var note = Small("", 10, p.Secondary, wrap: true);
            note.Margin = new Thickness(0, 14, 0, 0);
            var login = new Button
            {
                Content = "Claude CLIにログイン…", FontSize = 11, Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            };
            login.Click += (_, _) =>
            {
                try { ClaudeCli.OpenLogin(); }
                catch { _model.GeneralError = "ターミナルで claude auth login を実行してください。"; _model.Notify(); }
            };
            details.Children.Add(note);
            details.Children.Add(login);
            _updaters.Add(() =>
            {
                var snapshot = _model.Snapshot(provider);
                login.Visibility = Visibility.Collapsed;
                note.Visibility = Visibility.Visible;
                if (_model.ClaudeAuthentication == ClaudeAuthentication.LoggedOut)
                {
                    note.Text = "Claude CLIは未ログインです。ログイン後、更新ボタンで最新の使用量を取得できます。";
                    note.Foreground = p.B(p.Orange);
                    login.Visibility = Visibility.Visible;
                }
                else if (snapshot is null)
                {
                    note.Text = "公式CLIから使用量を取得しています。対応する定額プランとCLIが必要です。";
                    note.Foreground = p.B(p.Secondary);
                }
                else if (_model.IsStale(provider))
                {
                    note.Text = "前回取得時の値です。更新ボタンから再取得できます。";
                    note.Foreground = p.B(p.Orange);
                }
                else note.Visibility = Visibility.Collapsed;
            });
        }
        return card;
    }

    // ---- Card reordering ------------------------------------------------------------------

    private Border DragHandle()
    {
        var p = _palette;
        var grid = new UniformGrid
        {
            Columns = 2,
            Rows = 3,
            Width = 7,
            Height = 11,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var dotBrush = p.B(p.Secondary);
        for (var i = 0; i < 6; i++)
        {
            grid.Children.Add(new Ellipse
            {
                Width = 2.2,
                Height = 2.2,
                Fill = dotBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        return new Border
        {
            Width = 12,
            Height = 28,
            Margin = new Thickness(-4, 0, 4, 0),
            Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.4,
            Child = grid,
        };
    }

    private void ApplyCardMargins()
    {
        for (var i = 0; i < _cardsPanel.Children.Count; i++)
            ((FrameworkElement)_cardsPanel.Children[i]).Margin = new Thickness(0, i == 0 ? 0 : CardGap, 0, 0);
    }

    private void SyncCardOrder()
    {
        var desired = _model.ProviderOrder;
        if (_cardsPanel.Children.Count != desired.Count) return;
        var matches = true;
        for (var i = 0; i < desired.Count; i++)
        {
            if (!_cardByProvider.TryGetValue(desired[i], out var expected) || !ReferenceEquals(_cardsPanel.Children[i], expected))
            {
                matches = false;
                break;
            }
        }
        if (matches) return;
        _cardsPanel.Children.Clear();
        foreach (var provider in desired)
        {
            if (_cardByProvider.TryGetValue(provider, out var card))
                _cardsPanel.Children.Add(card);
        }
        ApplyCardMargins();
    }

    private static bool IsInteractiveControl(DependencyObject? source)
    {
        for (var current = source; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is ButtonBase or ComboBox or ComboBoxItem or TextBoxBase)
                return true;
        }
        return false;
    }

    private double CardLayoutTop(Border target)
    {
        double y = 0;
        for (var i = 0; i < _cardsPanel.Children.Count; i++)
        {
            var child = (FrameworkElement)_cardsPanel.Children[i];
            if (i > 0) y += CardGap;
            if (ReferenceEquals(child, target)) return y;
            y += child.ActualHeight;
        }
        return y;
    }

    private double TotalCardsHeight()
    {
        double h = 0;
        for (var i = 0; i < _cardsPanel.Children.Count; i++)
        {
            if (i > 0) h += CardGap;
            h += ((FrameworkElement)_cardsPanel.Children[i]).ActualHeight;
        }
        return h;
    }

    private void OnCardHeaderMouseDown(Provider provider, Border card, Border handle, UIElement captureTarget, MouseButtonEventArgs e)
    {
        if (IsInteractiveControl(e.OriginalSource as DependencyObject) || _cardsPanel.Children.Count < 2) return;
        if (card.RenderTransform is TranslateTransform transform)
        {
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            transform.Y = 0;
        }
        _dragCard = card;
        _dragHandle = handle;
        _dragProvider = provider;
        _dragActive = false;
        _dragDownPoint = e.GetPosition(_cardsPanel);
        _dragGrabOffset = _dragDownPoint.Y - CardLayoutTop(card);
        _dragOriginalOrder = _model.ProviderOrder.ToList();
        captureTarget.CaptureMouse();
        e.Handled = true;
    }

    private void OnCardHeaderMouseMove(MouseEventArgs e)
    {
        if (_dragCard is null || e.LeftButton != MouseButtonState.Pressed) return;
        var pos = e.GetPosition(_cardsPanel);
        if (!_dragActive)
        {
            if (Math.Abs(pos.Y - _dragDownPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _dragActive = true;
            Panel.SetZIndex(_dragCard, 100);
            _dragCard.Opacity = 0.94;
            _dragCard.BorderBrush = _palette.B(_palette.Accent, 0.75);
            _dragCard.Effect = new DropShadowEffect
            {
                BlurRadius = 16, ShadowDepth = 4, Opacity = _palette.Light ? 0.18 : 0.45, Direction = 270,
            };
            Mouse.OverrideCursor = Cursors.SizeNS;
        }

        // Swap live whenever the pointer crosses a neighboring card's midpoint.
        while (true)
        {
            var index = _cardsPanel.Children.IndexOf(_dragCard);
            if (index > 0)
            {
                var prev = (Border)_cardsPanel.Children[index - 1];
                if (pos.Y < CardLayoutTop(prev) + prev.ActualHeight / 2)
                {
                    SwapCardInPanel(_dragCard, index, index - 1);
                    continue;
                }
            }
            if (index >= 0 && index < _cardsPanel.Children.Count - 1)
            {
                var next = (Border)_cardsPanel.Children[index + 1];
                if (pos.Y > CardLayoutTop(next) + next.ActualHeight / 2)
                {
                    SwapCardInPanel(_dragCard, index, index + 1);
                    continue;
                }
            }
            break;
        }

        var layoutTop = CardLayoutTop(_dragCard);
        var maxTop = Math.Max(0, TotalCardsHeight() - _dragCard.ActualHeight) + 8;
        var visualTop = Math.Clamp(pos.Y - _dragGrabOffset, -8, maxTop);
        ((TranslateTransform)_dragCard.RenderTransform).Y = visualTop - layoutTop;
    }

    private static void AnimateCardToRest(Border card, double startY, int milliseconds, Action? onCompleted = null)
    {
        if (card.RenderTransform is not TranslateTransform transform) { onCompleted?.Invoke(); return; }
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.Y = 0;
        var slide = new DoubleAnimation(startY, 0, TimeSpan.FromMilliseconds(milliseconds))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        if (onCompleted is not null) slide.Completed += (_, _) => onCompleted();
        transform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void SwapCardInPanel(Border dragged, int oldIndex, int newIndex)
    {
        var oldTops = new Dictionary<Border, double>(_cardsPanel.Children.Count);
        foreach (Border child in _cardsPanel.Children)
            oldTops[child] = CardLayoutTop(child);

        _cardsPanel.Children.RemoveAt(oldIndex);
        _cardsPanel.Children.Insert(newIndex, dragged);
        ApplyCardMargins();

        foreach (Border child in _cardsPanel.Children)
        {
            if (ReferenceEquals(child, dragged)) continue;
            var newTop = CardLayoutTop(child);
            var delta = oldTops[child] - newTop;
            if (Math.Abs(delta) < 0.5 || child.RenderTransform is not TranslateTransform transform) continue;
            AnimateCardToRest(child, transform.Y + delta, 140);
        }

        _model.MoveProvider(_dragProvider, newIndex);
    }

    private void FinishDrag(bool commit)
    {
        var card = _dragCard;
        var handle = _dragHandle;
        var wasActive = _dragActive;
        var original = _dragOriginalOrder;
        _dragCard = null;
        _dragHandle = null;
        _dragActive = false;
        _dragOriginalOrder = null;
        Mouse.OverrideCursor = null;
        if (Mouse.Captured is not null) Mouse.Capture(null);
        if (card is null) return;

        if (!commit && wasActive && original is not null)
        {
            _model.SetProviderOrder(original);
            SyncCardOrder();
        }

        card.BorderBrush = _palette.B(_palette.Border);
        card.Effect = null;
        card.Opacity = 1;
        if (handle is not null) handle.Opacity = card.IsMouseOver ? 0.85 : 0.4;

        if (card.RenderTransform is TranslateTransform transform)
        {
            var currentY = transform.Y;
            if (wasActive && commit && Math.Abs(currentY) > 0.5)
            {
                AnimateCardToRest(card, currentY, 130, () =>
                {
                    if (!ReferenceEquals(_dragCard, card)) Panel.SetZIndex(card, 0);
                });
                return;
            }
            transform.BeginAnimation(TranslateTransform.YProperty, null);
            transform.Y = 0;
        }
        Panel.SetZIndex(card, 0);
    }

    private void ShowCardOrderMenu(Provider provider)
    {
        var order = _model.ProviderOrder;
        var index = -1;
        for (var i = 0; i < order.Count; i++)
            if (order[i] == provider) { index = i; break; }
        if (index < 0) return;

        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        var up = new MenuItem { Header = "上へ移動（タスクバーでは左へ）", IsEnabled = index > 0 };
        up.Click += (_, _) => MoveCardWithAnimation(provider, index - 1);
        var down = new MenuItem { Header = "下へ移動（タスクバーでは右へ）", IsEnabled = index < order.Count - 1 };
        down.Click += (_, _) => MoveCardWithAnimation(provider, index + 1);
        menu.Items.Add(up);
        menu.Items.Add(down);
        menu.IsOpen = true;
    }

    private void MoveCardWithAnimation(Provider provider, int targetIndex)
    {
        if (!_cardByProvider.TryGetValue(provider, out var card))
        {
            _model.MoveProvider(provider, targetIndex);
            return;
        }
        var oldIndex = _cardsPanel.Children.IndexOf(card);
        if (oldIndex < 0 || oldIndex == targetIndex) return;

        var oldTops = new Dictionary<Border, double>(_cardsPanel.Children.Count);
        foreach (Border child in _cardsPanel.Children)
            oldTops[child] = CardLayoutTop(child);

        _cardsPanel.Children.RemoveAt(oldIndex);
        _cardsPanel.Children.Insert(targetIndex, card);
        ApplyCardMargins();

        foreach (Border child in _cardsPanel.Children)
        {
            var delta = oldTops[child] - CardLayoutTop(child);
            if (Math.Abs(delta) < 0.5 || child.RenderTransform is not TranslateTransform transform) continue;
            AnimateCardToRest(child, transform.Y + delta, 160);
        }

        _model.MoveProvider(provider, targetIndex);
    }

    private FrameworkElement WindowRow(Provider provider, string title, Func<UsageSnapshot?, UsageWindow?> select)
    {
        var p = _palette;
        var stack = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };

        var top = new DockPanel();
        var unit = Small("残り", 10, p.Secondary);
        unit.VerticalAlignment = VerticalAlignment.Bottom;
        unit.Margin = new Thickness(4, 0, 0, 4);
        DockPanel.SetDock(unit, Dock.Right);
        var value = Small("—", 20, p.Primary, weight: FontWeights.SemiBold);
        value.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
        value.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
        DockPanel.SetDock(value, Dock.Right);
        var label = Small(title, 11, p.Primary, weight: FontWeights.Medium);
        label.VerticalAlignment = VerticalAlignment.Bottom;
        label.Margin = new Thickness(0, 0, 0, 4);
        top.Children.Add(unit);
        top.Children.Add(value);
        top.Children.Add(label);
        stack.Children.Add(top);

        var track = new Grid { Height = 5, Margin = new Thickness(0, 6, 0, 6) };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = p.B(p.Primary, 0.07) });
        var fill = new Border { CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left };
        track.Children.Add(fill);
        stack.Children.Add(track);

        var bottom = new DockPanel();
        var resetAt = Small("", 10, p.Secondary);
        DockPanel.SetDock(resetAt, Dock.Right);
        var countdown = Small("", 10, p.Secondary);
        bottom.Children.Add(resetAt);
        bottom.Children.Add(countdown);
        stack.Children.Add(bottom);

        void Layout()
        {
            var window = select(_model.Snapshot(provider));
            var valid = window is not null && !window.IsExpired(_model.Now) ? window : null;
            var usage = valid?.UsedPercent ?? 0;
            var remaining = 100 - usage;
            var fraction = valid is null ? 0 : QuotaStyle.BarFraction(usage, _model.ShowsRemaining);
            value.Text = UsageFormatting.Percentage(window, _model.ShowsRemaining, _model.Now);
            value.Foreground = valid is not null && QuotaStyle.IsExhausted(valid.UsedPercent)
                ? p.B(QuotaStyle.ColorOf(QuotaLevel.Red)) : p.B(p.Primary);
            unit.Text = _model.ShowsRemaining ? "残り" : "使用";
            fill.Background = p.B(QuotaStyle.ColorOf(QuotaStyle.LevelFor(usage, _model.WarningThresholds)));
            fill.Width = Math.Max(0, track.ActualWidth > 0 ? track.ActualWidth : PanelWidth - 72) * fraction;
            fill.Visibility = fraction <= 0 ? Visibility.Collapsed : Visibility.Visible;
            countdown.Text = window is null ? "使用枠の受信待ち" : UsageFormatting.Countdown(window.ResetsAt, _model.Now);
            resetAt.Text = valid?.ResetsAt is { } reset ? reset.ToLocalTime().ToString("M月d日 H:mm") : "";
        }
        track.SizeChanged += (_, _) => Layout();
        _updaters.Add(Layout);
        return stack;
    }

    private ToggleButton Switch(string tip)
    {
        var p = _palette;
        var template = new ControlTemplate(typeof(ToggleButton));
        var trackFactory = new FrameworkElementFactory(typeof(Border), "track");
        trackFactory.SetValue(WidthProperty, 34.0);
        trackFactory.SetValue(HeightProperty, 18.0);
        trackFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        trackFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        trackFactory.SetValue(Border.BorderBrushProperty, p.B(p.Secondary));
        trackFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var knob = new FrameworkElementFactory(typeof(Ellipse), "knob");
        knob.SetValue(WidthProperty, 10.0);
        knob.SetValue(HeightProperty, 10.0);
        knob.SetValue(Shape.FillProperty, p.B(p.Secondary));
        knob.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
        knob.SetValue(MarginProperty, new Thickness(3, 0, 0, 0));
        trackFactory.AppendChild(knob);
        template.VisualTree = trackFactory;
        var on = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        on.Setters.Add(new Setter(Border.BackgroundProperty, p.B(p.Accent), "track"));
        on.Setters.Add(new Setter(Border.BorderBrushProperty, p.B(p.Accent), "track"));
        on.Setters.Add(new Setter(Shape.FillProperty, p.Light ? Brushes.White : p.B(QuotaStyle.Hex("#000000")), "knob"));
        on.Setters.Add(new Setter(HorizontalAlignmentProperty, HorizontalAlignment.Right, "knob"));
        on.Setters.Add(new Setter(MarginProperty, new Thickness(0, 0, 3, 0), "knob"));
        template.Triggers.Add(on);
        return new ToggleButton
        {
            Template = template, ToolTip = tip, Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
        };
    }

    /// <summary>"警告色の設定" disclosure above the credits. Applies to both the taskbar and this panel.</summary>
    private FrameworkElement WarningSettings()
    {
        var p = _palette;
        var stack = new StackPanel();
        var chevron = Glyph("", p.Secondary);
        chevron.FontSize = 10;
        chevron.Margin = new Thickness(0, 0, 6, 0);
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        heading.Children.Add(chevron);
        heading.Children.Add(Small("警告色の設定", 11, p.Primary, weight: FontWeights.SemiBold));
        stack.Children.Add(heading);

        var body = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        body.Children.Add(Small("タスクバーと詳細画面に共通で適用", 10, p.Secondary));
        body.Children.Add(ThresholdRow("黄色", QuotaLevel.Yellow, () => _model.WarningThresholds.Yellow, _model.SetYellowThreshold));
        body.Children.Add(ThresholdRow("赤色", QuotaLevel.Red, () => _model.WarningThresholds.Red, _model.SetRedThreshold));
        stack.Children.Add(body);

        heading.MouseLeftButtonUp += (_, _) =>
        {
            _model.WarningSettingsExpanded = !_model.WarningSettingsExpanded;
            Update();
            if (_band is not null && IsVisible) Dispatcher.BeginInvoke(() => Position(_band));
        };
        _updaters.Add(() =>
        {
            body.Visibility = _model.WarningSettingsExpanded ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = _model.WarningSettingsExpanded ? "" : "";
        });
        return stack;
    }

    private FrameworkElement ThresholdRow(string title, QuotaLevel level, Func<int> get, Action<int> set)
    {
        var p = _palette;
        var dock = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var dot = new Ellipse { Width = 7, Height = 7, Fill = p.B(QuotaStyle.ColorOf(level)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        dock.Children.Add(dot);
        var label = Small(title, 11, p.Primary);
        label.VerticalAlignment = VerticalAlignment.Center;
        dock.Children.Add(label);

        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var before = Small("残り", 11, p.Primary);
        before.VerticalAlignment = VerticalAlignment.Center;
        var box = new TextBox
        {
            Width = 40, FontSize = 11, Margin = new Thickness(6, 0, 4, 0), TextAlignment = TextAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 1, 2, 1),
        };
        System.Windows.Automation.AutomationProperties.SetName(box, $"{title}になる残量の割合");
        var after = Small("%以下", 11, p.Primary);
        after.VerticalAlignment = VerticalAlignment.Center;
        void Commit()
        {
            if (int.TryParse(box.Text.Trim(), out var value)) set(value);
            box.Text = get().ToString();
        }
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };

        var stepper = new StackPanel { Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var (glyph, delta) in new[] { ("", 1), ("", -1) })
        {
            var button = new RepeatButton
            {
                Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 8, Foreground = p.B(p.Primary) },
                Width = 18, Height = 11, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Template = FlatTemplate(), Cursor = Cursors.Hand, Interval = 120,
            };
            System.Windows.Automation.AutomationProperties.SetName(button, $"{title}になる残量の割合を{(delta > 0 ? "上げる" : "下げる")}");
            button.Click += (_, _) => set(get() + delta);
            stepper.Children.Add(button);
        }
        right.Children.Add(before);
        right.Children.Add(box);
        right.Children.Add(after);
        right.Children.Add(stepper);
        dock.Children.Add(right);
        _updaters.Add(() => { if (!box.IsKeyboardFocused) box.Text = get().ToString(); });
        return dock;
    }

    private FrameworkElement Footer()
    {
        var p = _palette;
        var dock = new DockPanel();
        var quit = new Button
        {
            Content = Small("アプリを終了", 11, p.Secondary), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 2, 6, 2), Cursor = Cursors.Hand, Template = FlatTemplate(),
        };
        quit.Click += (_, _) => Application.Current.Shutdown();
        DockPanel.SetDock(quit, Dock.Right);
        dock.Children.Add(quit);

        var link = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, ToolTip = "GitHubリポジトリを開く" };
        var hyperlink = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("akiRAM2 / QuotaBar_Windows ↗"))
        {
            NavigateUri = new Uri("https://github.com/akiRAM2/QuotaBar_Windows"), Foreground = p.B(p.Secondary), TextDecorations = null,
        };
        hyperlink.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        link.Inlines.Add(hyperlink);
        link.Inlines.Add(new System.Windows.Documents.Run($"  {UpdateCheck.Tag(UpdateCheck.Current)}") { Foreground = p.B(p.Secondary) });
        dock.Children.Add(link);
        return dock;
    }
}
