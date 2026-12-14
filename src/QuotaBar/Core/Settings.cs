using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace QuotaBar.Core;

public sealed record PollingConfiguration
{
    /// <summary>The former 1-minute option migrates to 10 minutes through <see cref="Validated"/>.</summary>
    public static readonly int[] AllowedMinutes = [5, 10, 15, 20, 30, 60];

    /// <summary>One switch controls both taskbar visibility and automatic refresh.</summary>
    public bool IsEnabled { get; init; } = true;
    public int IntervalMinutes { get; init; } = 10;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsVisible => IsEnabled;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanAutomaticallyRefresh => IsEnabled;
    [System.Text.Json.Serialization.JsonIgnore]
    public TimeSpan Interval => TimeSpan.FromMinutes(IntervalMinutes);

    [System.Text.Json.Serialization.JsonIgnore]
    public PollingConfiguration Validated =>
        AllowedMinutes.Contains(IntervalMinutes) ? this : this with { IntervalMinutes = 10 };
}

public sealed class PollingSchedule
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ExpiredRefreshCooldown = TimeSpan.FromSeconds(60);

    private readonly Dictionary<Provider, DateTimeOffset> _lastAttempts = [];
    private readonly Dictionary<Provider, int> _failures = [];

    public bool IsDue(Provider provider, PollingConfiguration configuration, ISet<Provider> inFlight, DateTimeOffset now,
        UsageSnapshot? snapshot = null)
    {
        if (!configuration.CanAutomaticallyRefresh || inFlight.Contains(provider)) return false;
        if (!_lastAttempts.TryGetValue(provider, out var last)) return true;
        var elapsed = now - last;
        if (elapsed >= NextInterval(provider, configuration)) return true;
        // Refresh once after a pre-reset snapshot passes its reset time; avoid repeated refreshes if the server still returns an old reset.
        if (_failures.GetValueOrDefault(provider) == 0 && HasNewlyExpiredWindow(snapshot, now) && elapsed >= ExpiredRefreshCooldown)
            return true;
        return false;
    }

    public void DidStart(Provider provider, DateTimeOffset date) => _lastAttempts[provider] = date;

    public void DidSucceed(Provider provider) => _failures.Remove(provider);

    public void DidFail(Provider provider) => _failures[provider] = _failures.GetValueOrDefault(provider) + 1;

    private TimeSpan NextInterval(Provider provider, PollingConfiguration configuration)
    {
        // Retry once after a transient failure; if it fails again, return to the normal polling interval.
        if (_failures.GetValueOrDefault(provider) == 1)
            return RetryDelay < configuration.Interval ? RetryDelay : configuration.Interval;
        return configuration.Interval;
    }

    private static bool HasNewlyExpiredWindow(UsageSnapshot? snapshot, DateTimeOffset now)
    {
        if (snapshot is null) return false;
        return IsNewlyExpired(snapshot.FiveHour, snapshot.UpdatedAt, now)
            || IsNewlyExpired(snapshot.Weekly, snapshot.UpdatedAt, now);
    }

    private static bool IsNewlyExpired(UsageWindow? window, DateTimeOffset updatedAt, DateTimeOffset now) =>
        window?.ResetsAt is { } reset && updatedAt < reset && reset <= now;
}

/// <summary>Remaining-percentage boundaries (inclusive) for yellow and red. Always 0 ≤ red &lt; yellow ≤ 100.</summary>
public sealed record WarningThresholds
{
    public int Yellow { get; }
    public int Red { get; }

    [System.Text.Json.Serialization.JsonConstructor]
    public WarningThresholds(int yellow = 25, int red = 10)
    {
        Yellow = Math.Min(100, Math.Max(1, yellow));
        Red = Math.Min(Yellow - 1, Math.Max(0, red));
    }

    public WarningThresholds SettingYellow(int percent) => new(Math.Max(Red + 1, percent), Red);
    public WarningThresholds SettingRed(int percent) => new(Yellow, percent);
}

public sealed class AppSettings
{
    public bool ShowsRemaining { get; set; } = true;
    public WarningThresholds WarningThresholds { get; set; } = new();
    public string AntigravityGroup { get; set; } = "Gemini Models";
    public Dictionary<string, PollingConfiguration> Services { get; set; } = [];
    public List<string> ServiceOrder { get; set; } = [];

    public PollingConfiguration Configuration(Provider provider) =>
        (Services.TryGetValue(provider.Key(), out var c) ? c : new PollingConfiguration()).Validated;

    public void Set(Provider provider, PollingConfiguration configuration) =>
        Services[provider.Key()] = configuration.Validated;

    public IReadOnlyList<Provider> OrderedProviders()
    {
        var result = new List<Provider>(ProviderInfo.All.Length);
        if (ServiceOrder is not null)
        {
            foreach (var key in ServiceOrder)
                if (ProviderInfo.TryParseKey(key, out var provider) && !result.Contains(provider))
                    result.Add(provider);
        }
        foreach (var provider in ProviderInfo.All)
            if (!result.Contains(provider))
                result.Add(provider);
        return result;
    }

    public void SetOrder(IEnumerable<Provider> order)
    {
        var normalized = new List<Provider>(ProviderInfo.All.Length);
        foreach (var provider in order)
            if (ProviderInfo.All.Contains(provider) && !normalized.Contains(provider))
                normalized.Add(provider);
        foreach (var provider in ProviderInfo.All)
            if (!normalized.Contains(provider))
                normalized.Add(provider);
        ServiceOrder = normalized.Select(p => p.Key()).ToList();
    }

    private static string FilePath(string directory) => Path.Combine(directory, "settings.json");

    public static AppSettings Load(string directory)
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath(directory)), UsageStore.Json) ?? new(); }
        catch { return new(); }
    }

    public void Save(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var path = FilePath(directory);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this, UsageStore.Json));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch { /* Settings are a convenience; never crash the taskbar display. */ }
    }
}

/// <summary>Launch at sign-in via the per-user Run key.</summary>
public static class LaunchAtLogin
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "QuotaBar";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) is string value &&
                   string.Equals(value, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled) key.SetValue(Name, Command);
        else key.DeleteValue(Name, throwOnMissingValue: false);
    }
}
