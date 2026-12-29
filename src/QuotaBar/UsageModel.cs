using System.Net.NetworkInformation;
using System.Windows.Threading;
using Microsoft.Win32;
using QuotaBar.Clients;
using QuotaBar.Core;

namespace QuotaBar;

/// <summary>Main-thread state shared by the taskbar band and the details panel.</summary>
public sealed class UsageModel
{
    private readonly Dictionary<Provider, UsageSnapshot?> _snapshots = [];
    private readonly Dictionary<Provider, string?> _errors = [];
    private readonly HashSet<Provider> _refreshing = [];
    private readonly PollingSchedule _schedule = new();
    private readonly AppSettings _settings;
    private readonly bool _isPreview;
    private DispatcherTimer? _timer;
    private bool _started;

    public event Action? Changed;

    public UsageStore Store { get; } = new();
    public DateTimeOffset Now { get; set; } = DateTimeOffset.Now;
    public ClaudeAuthentication ClaudeAuthentication { get; private set; } = ClaudeAuthentication.Unavailable;
    public string? GeneralError { get; set; }
    public bool Refreshing => _refreshing.Count > 0;
    public bool IsRefreshing(Provider provider) => _refreshing.Contains(provider);

    public UsageModel(bool preview = false)
    {
        _isPreview = preview;
        _settings = preview ? new AppSettings() : AppSettings.Load(Store.Directory);
        if (preview)
        {
            var now = DateTimeOffset.Now;
            _snapshots[Provider.Codex] = new UsageSnapshot(Provider.Codex, now)
            { FiveHour = new(24, now.AddSeconds(8640)), Weekly = new(62, now.AddSeconds(286_200)) };
            _snapshots[Provider.Claude] = new UsageSnapshot(Provider.Claude, now)
            { FiveHour = new(75, now.AddSeconds(3780)), Weekly = new(90, now.AddSeconds(142_200)) };
            var group = new UsageQuotaGroup("Gemini Models") { FiveHour = new(16, now.AddSeconds(7200)), Weekly = new(34, now.AddSeconds(400_000)) };
            _snapshots[Provider.Antigravity] = new UsageSnapshot(Provider.Antigravity, now)
            { FiveHour = group.FiveHour, Weekly = group.Weekly, Groups = [group] };
            ClaudeAuthentication = ClaudeAuthentication.LoggedIn;
        }
        else
        {
            foreach (var provider in ProviderInfo.All) _snapshots[provider] = Store.Read(provider);
        }
    }

    // ---- Preferences ----------------------------------------------------------------------

    public bool ShowsRemaining
    {
        get => _settings.ShowsRemaining;
        set { if (_settings.ShowsRemaining == value) return; _settings.ShowsRemaining = value; Save(); Notify(); }
    }

    public string AntigravityGroup
    {
        get => _settings.AntigravityGroup;
        set { if (_settings.AntigravityGroup == value) return; _settings.AntigravityGroup = value; Save(); Notify(); }
    }

    public WarningThresholds WarningThresholds => _settings.WarningThresholds;
    public bool WarningSettingsExpanded { get; set; }

    public void SetYellowThreshold(int percent) => SetWarningThresholds(WarningThresholds.SettingYellow(percent));
    public void SetRedThreshold(int percent) => SetWarningThresholds(WarningThresholds.SettingRed(percent));

    private void SetWarningThresholds(WarningThresholds thresholds)
    {
        if (thresholds == WarningThresholds) return;
        _settings.WarningThresholds = thresholds;
        Save();
        Notify();
    }

    public PollingConfiguration Configuration(Provider provider) => _settings.Configuration(provider);

    public void SetConfiguration(Provider provider, PollingConfiguration configuration)
    {
        var wasAutomatic = Configuration(provider).CanAutomaticallyRefresh;
        _settings.Set(provider, configuration);
        Save();
        Notify();
        if (!_started) return;
        if (!wasAutomatic && Configuration(provider).CanAutomaticallyRefresh) Refresh(provider);
        else RefreshDueProviders();
    }

    public IReadOnlyList<Provider> ProviderOrder => _settings.OrderedProviders();

    public void MoveProvider(Provider provider, int targetIndex)
    {
        var order = ProviderOrder.ToList();
        var currentIndex = order.IndexOf(provider);
        if (currentIndex < 0) return;
        targetIndex = Math.Clamp(targetIndex, 0, order.Count - 1);
        if (currentIndex == targetIndex) return;
        order.RemoveAt(currentIndex);
        order.Insert(targetIndex, provider);
        SetProviderOrder(order);
    }

    public void SetProviderOrder(IEnumerable<Provider> order)
    {
        var next = new List<Provider>(ProviderInfo.All.Length);
        foreach (var provider in order)
            if (ProviderInfo.All.Contains(provider) && !next.Contains(provider))
                next.Add(provider);
        foreach (var provider in ProviderInfo.All)
            if (!next.Contains(provider))
                next.Add(provider);
        if (next.SequenceEqual(ProviderOrder)) return;
        _settings.SetOrder(next);
        Save();
        Notify();
    }

    public IReadOnlyList<Provider> VisibleProviders => ProviderOrder.Where(p => Configuration(p).IsVisible).ToList();

    private void Save() { if (!_isPreview) _settings.Save(Store.Directory); }

    // ---- Polling --------------------------------------------------------------------------

    public void Start()
    {
        if (_started) return;
        _started = true;
        RefreshDueProviders();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _timer.Tick += (_, _) => { Now = DateTimeOffset.Now; RefreshDueProviders(); Notify(); };
        _timer.Start();
        CheckForUpdate();
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
    }

    public void Stop()
    {
        _started = false;
        _timer?.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
    }

    /// <summary>A newer GitHub release than this build, if one was found.</summary>
    public AvailableUpdate? AvailableUpdate { get; private set; }

    /// <summary>Runs once, when the app starts.</summary>
    private async void CheckForUpdate()
    {
        if (_isPreview) return;
        try
        {
            var update = await UpdateCheck.FetchAsync();
            if (update != AvailableUpdate) { AvailableUpdate = update; Notify(); }
        }
        catch { /* Offline or rate-limited: the next start checks again. */ }
    }

    internal void SetPreviewUpdate(AvailableUpdate? update) => AvailableUpdate = update;

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        // Wait briefly after wake so Wi-Fi / network interfaces finish reconnecting.
        ScheduleDelayedRefresh(TimeSpan.FromSeconds(5), _ => true);
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!e.IsAvailable) return;
        ScheduleDelayedRefresh(TimeSpan.FromSeconds(3), provider => Error(provider) is not null || IsStale(provider));
    }

    private void ScheduleDelayedRefresh(TimeSpan delay, Func<Provider, bool> predicate)
    {
        _ = Task.Delay(delay).ContinueWith(_ =>
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (!_started) return;
                Now = DateTimeOffset.Now;
                foreach (var provider in ProviderInfo.All.Where(p => Configuration(p).CanAutomaticallyRefresh && predicate(p)))
                    Refresh(provider);
            });
        }, TaskScheduler.Default);
    }

    /// <summary>The refresh button updates only visible services.</summary>
    public void Refresh()
    {
        foreach (var provider in VisibleProviders) Refresh(provider);
    }

    public async void Refresh(Provider provider)
    {
        if (_isPreview || !_refreshing.Add(provider)) return;
        Now = DateTimeOffset.Now;
        _schedule.DidStart(provider, Now);
        Notify();
        var (result, error, authentication) = await Task.Run(() => Fetch(provider));
        if (authentication is { } auth)
        {
            ClaudeAuthentication = auth;
            if (auth == ClaudeAuthentication.LoggedOut) _snapshots[Provider.Claude] = null;
        }
        if (result is not null)
        {
            _snapshots[provider] = result;
            _errors[provider] = null;
            _schedule.DidSucceed(provider);
            if (provider == Provider.Antigravity && !(result.Groups ?? []).Any(g => g.Name == AntigravityGroup))
                _settings.AntigravityGroup = result.Groups?.FirstOrDefault()?.Name ?? AntigravityGroup;
            try { Store.Write(result); } catch { }
        }
        else
        {
            _errors[provider] = error;
            if (provider == Provider.Claude && authentication == ClaudeAuthentication.LoggedOut)
                _schedule.DidSucceed(provider);
            else
                _schedule.DidFail(provider);
        }
        _refreshing.Remove(provider);
        Now = DateTimeOffset.Now;
        Notify();
    }

    private static (UsageSnapshot?, string?, ClaudeAuthentication?) Fetch(Provider provider)
    {
        ClaudeAuthentication? authentication = provider == Provider.Claude ? ClaudeCli.Authentication() : null;
        try
        {
            var snapshot = provider switch
            {
                Provider.Codex => new CodexClient().Fetch(),
                Provider.Claude => ClaudeCli.FetchUsage(),
                _ => AntigravityCli.FetchUsage(),
            };
            return (snapshot, null, authentication);
        }
        catch (UsageException e) { return (null, e.Message, authentication); }
        catch (Exception e) { return (null, "使用量を取得できませんでした: " + e.Message, authentication); }
    }

    private void RefreshDueProviders()
    {
        var date = DateTimeOffset.Now;
        foreach (var provider in ProviderInfo.All)
            if (_schedule.IsDue(provider, Configuration(provider), _refreshing, date, Snapshot(provider))) Refresh(provider);
    }

    // ---- Derived state --------------------------------------------------------------------

    public UsageSnapshot? Snapshot(Provider provider)
    {
        var snapshot = _snapshots.GetValueOrDefault(provider);
        return provider == Provider.Antigravity ? snapshot?.SelectingGroup(AntigravityGroup) : snapshot;
    }

    public IReadOnlyList<UsageQuotaGroup> AntigravityGroups => _snapshots.GetValueOrDefault(Provider.Antigravity)?.Groups ?? [];

    public string? Error(Provider provider) => _errors.GetValueOrDefault(provider);

    /// <summary>Preview renders only.</summary>
    internal void ReplacePreviewSnapshot(UsageSnapshot snapshot)
    {
        if (_isPreview) _snapshots[snapshot.Provider] = snapshot;
    }

    public bool IsStale(Provider provider)
    {
        if (Snapshot(provider) is not { } snapshot) return false;
        return Now - snapshot.UpdatedAt > Configuration(provider).Interval + TimeSpan.FromSeconds(90);
    }

    public void ReloadClaudeFromStore()
    {
        if (!_isPreview) _snapshots[Provider.Claude] = Store.Read(Provider.Claude) ?? _snapshots.GetValueOrDefault(Provider.Claude);
    }

    /// <summary>Taskbar tooltip: only the time remaining until the 5-hour and weekly windows of visible services reset.</summary>
    public string ResetTooltip
    {
        get
        {
            var visible = VisibleProviders;
            if (visible.Count == 0) return "QuotaBar：全サービスを非表示中。クリックして表示設定を変更できます。";
            return string.Join("\n\n", visible.Select(provider =>
            {
                var snapshot = Snapshot(provider);
                var groups = AntigravityGroups;
                var title = provider == Provider.Antigravity && groups.Count > 0
                    ? $"{provider.Title()}（{(groups.Any(g => g.Name == AntigravityGroup) ? AntigravityGroup : groups[0].Name)}）"
                    : provider.Title();
                return $"{title}\n" +
                       $"  5時間  {UsageFormatting.ResetTime(snapshot?.FiveHour, Now)}\n" +
                       $"  週間  {UsageFormatting.ResetTime(snapshot?.Weekly, Now)}";
            }));
        }
    }

    public string StatusTitle
    {
        get
        {
            var visible = VisibleProviders;
            if (visible.Count == 0) return "QuotaBar：全サービスを非表示中。クリックして表示設定を変更できます。";
            return string.Join("\n", visible.Select(provider =>
            {
                var snapshot = Snapshot(provider);
                var marker = IsStale(provider) || Error(provider) is not null ? "*" : "";
                var mode = ShowsRemaining ? "残り" : "使用";
                var configuration = Configuration(provider);
                var polling = configuration.CanAutomaticallyRefresh ? $"{configuration.IntervalMinutes}分ごと" : "自動更新OFF";
                return $"{provider.Title()}{marker} {mode} 5h {UsageFormatting.Percentage(snapshot?.FiveHour, ShowsRemaining, Now)}" +
                       $" / 週間 {UsageFormatting.Percentage(snapshot?.Weekly, ShowsRemaining, Now)}（{polling}）";
            }));
        }
    }

    public void Notify() => Changed?.Invoke();
}
