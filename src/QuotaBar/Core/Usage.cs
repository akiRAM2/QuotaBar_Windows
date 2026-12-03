using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace QuotaBar.Core;

[JsonConverter(typeof(JsonStringEnumConverter<Provider>))]
public enum Provider { Codex, Claude, Antigravity }

public static class ProviderInfo
{
    public static readonly Provider[] All = [Provider.Codex, Provider.Claude, Provider.Antigravity];

    public static string Title(this Provider provider) => provider switch
    {
        Provider.Codex => "Codex",
        Provider.Claude => "Claude Code",
        _ => "Antigravity",
    };

    public static string Abbreviation(this Provider provider) => provider switch
    {
        Provider.Codex => "CX",
        Provider.Claude => "CL",
        _ => "AG",
    };

    public static string Key(this Provider provider) => provider.ToString().ToLowerInvariant();

    public static bool TryParseKey(string? key, out Provider provider)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.Key(), key, StringComparison.OrdinalIgnoreCase))
            {
                provider = candidate;
                return true;
            }
        }
        provider = default;
        return false;
    }
}

public sealed record UsageWindow(double UsedPercent, DateTimeOffset? ResetsAt)
{
    public bool IsExpired(DateTimeOffset now) => ResetsAt is { } reset && reset <= now;

    /// <summary>Expired windows are unknown, never assumed to be 0%.</summary>
    public int? Percent(bool remaining, DateTimeOffset now)
    {
        if (IsExpired(now)) return null;
        return (int)Math.Round(remaining ? 100 - UsedPercent : UsedPercent, MidpointRounding.AwayFromZero);
    }

    public static UsageWindow? Parse(JsonNode? value, string percentKey, string resetKey)
    {
        if (value is not JsonObject obj) return null;
        if (!TryNumber(obj[percentKey], out var percent) || !double.IsFinite(percent) || percent < 0) return null;
        DateTimeOffset? reset = null;
        if (TryNumber(obj[resetKey], out var seconds) && double.IsFinite(seconds) && seconds > 0)
            reset = DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000));
        return new UsageWindow(Math.Min(100, percent), reset);
    }

    /// <summary>Only JSON numbers are accepted. Booleans and strings are rejected.</summary>
    internal static bool TryNumber(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return false;
        return v.TryGetValue(out value);
    }
}

public sealed record UsageQuotaGroup(string Name)
{
    public UsageWindow? FiveHour { get; set; }
    public UsageWindow? Weekly { get; set; }
}

public sealed record UsageSnapshot(Provider Provider, DateTimeOffset UpdatedAt)
{
    public UsageWindow? FiveHour { get; set; }
    public UsageWindow? Weekly { get; set; }
    public List<UsageQuotaGroup>? Groups { get; set; }

    public UsageSnapshot SelectingGroup(string name)
    {
        var group = Groups?.FirstOrDefault(g => g.Name == name) ?? Groups?.FirstOrDefault();
        if (group is null) return this;
        return this with { FiveHour = group.FiveHour, Weekly = group.Weekly };
    }

    public static UsageSnapshot Codex(JsonObject result, DateTimeOffset? now = null)
    {
        // Prefer the Codex bucket. Never mistake another model's quota for Codex.
        var limits = (result["rateLimitsByLimitId"] as JsonObject)?["codex"] as JsonObject
                     ?? result["rateLimits"] as JsonObject
                     ?? throw new UsageException("Codexの使用枠データがありません。ログイン状態を確認してください。");
        var snapshot = new UsageSnapshot(Provider.Codex, now ?? DateTimeOffset.Now);
        foreach (var key in new[] { "primary", "secondary" })
        {
            if (limits[key] is not JsonObject window) continue;
            if (!UsageWindow.TryNumber(window["windowDurationMins"], out var minutes)) continue;
            var parsed = UsageWindow.Parse(window, "usedPercent", "resetsAt");
            if (parsed is null) continue;
            if (minutes == 300) snapshot.FiveHour = parsed;
            if (minutes == 10_080) snapshot.Weekly = parsed;
        }
        if (snapshot.FiveHour is null && snapshot.Weekly is null)
            throw new UsageException("5時間・週間の使用枠が返されませんでした。このアカウントのプランを確認してください。");
        return snapshot;
    }
}

public sealed class UsageException(string message) : Exception(message);

/// <summary>Stores only percentages, reset times, fetch times and Antigravity group names.</summary>
public sealed class UsageStore
{
    public static readonly string DefaultDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaBar");

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Directory { get; }

    public UsageStore(string? directory = null) => Directory = directory ?? DefaultDirectory;

    public UsageSnapshot? Read(Provider provider)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<UsageSnapshot>(File.ReadAllText(FilePath(provider)), Json);
            if (snapshot is null || snapshot.Provider != provider) return null;
            if (snapshot.UpdatedAt > DateTimeOffset.Now.AddSeconds(60)) return null;
            return snapshot;
        }
        catch { return null; }
    }

    public void Write(UsageSnapshot snapshot)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = FilePath(snapshot.Provider);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, Json));
        File.Move(temp, path, overwrite: true);
    }

    private string FilePath(Provider provider) => Path.Combine(Directory, provider.Key() + ".json");
}

public static class UsageFormatting
{
    public static string Percentage(UsageWindow? window, bool remaining, DateTimeOffset now) =>
        window?.Percent(remaining, now) is { } value ? $"{value}%" : "—";

    /// <summary>Time remaining until a window resets, for the taskbar tooltip.</summary>
    public static string ResetTime(UsageWindow? window, DateTimeOffset now)
    {
        if (window is null) return "未取得";
        if (window.ResetsAt is not { } reset) return "リセット時刻は未提供";
        var seconds = (reset - now).TotalSeconds;
        if (seconds <= 0) return "リセット済み・更新待ち";
        var minutes = Math.Max(1, (int)Math.Ceiling(seconds / 60));
        int days = minutes / 1440, hours = minutes % 1440 / 60, mins = minutes % 60;
        if (days > 0) return $"あと{days}日{hours}時間{mins}分でリセット";
        if (hours > 0) return $"あと{hours}時間{mins}分でリセット";
        return $"あと{mins}分でリセット";
    }

    public static string Countdown(DateTimeOffset? date, DateTimeOffset now)
    {
        if (date is null) return "リセット時刻は未提供";
        var seconds = (date.Value - now).TotalSeconds;
        if (seconds <= 0) return "リセット済み・更新待ち";
        var minutes = Math.Max(1, (int)Math.Ceiling(seconds / 60));
        int days = minutes / 1440, hours = minutes % 1440 / 60, mins = minutes % 60;
        if (days > 0) return $"あと{days}日{hours}時間";
        if (hours > 0) return $"あと{hours}時間{mins}分";
        return $"あと{mins}分";
    }
}
