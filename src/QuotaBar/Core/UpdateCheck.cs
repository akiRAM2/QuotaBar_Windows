using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace QuotaBar.Core;

/// <summary>A newer release published on GitHub.</summary>
public sealed record AvailableUpdate(string Tag, Uri Page);

/// <summary>Asks GitHub for the latest release. Only tells the user; never downloads or replaces anything.</summary>
public static class UpdateCheck
{
    public const string Repository = "akiRAM2/QuotaBar_Windows";

    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
        }
    }

    /// <summary>The project's own tag style: version 1.0.5 is tagged v1.05, 1.1.0 would be v1.10.</summary>
    public static string Tag(Version version) => $"v{version.Major}.{version.Minor}{Math.Max(0, version.Build)}";

    /// <summary>
    /// Reads a release tag as a version. "v1.05" → 1.0.5 and "v1.1" → 1.1.0 (digits after the dot are minor then build,
    /// as in <see cref="Tag"/>); a tag with two dots such as "v1.2.3" is read as written.
    /// </summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var text = tag.Trim().TrimStart('v', 'V');
        var parts = text.Split('.');
        if (parts.Length >= 3)
            return Version.TryParse(string.Join('.', parts.Take(3)), out var full) ? full : null;
        if (!int.TryParse(parts[0], out var major) || major < 0) return null;
        if (parts.Length == 1) return new Version(major, 0, 0);
        var digits = parts[1];
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit)) return null;
        if (digits.Length == 1) digits += "0";
        return new Version(major, digits[0] - '0', int.Parse(digits[1..]));
    }

    /// <summary>The update to show, or null when the release is not newer than the running build.</summary>
    public static AvailableUpdate? FromRelease(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
        var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
        if (ParseTag(tag) is not { } latest || latest <= current) return null;
        var page = root.TryGetProperty("html_url", out var u) && Uri.TryCreate(u.GetString(), UriKind.Absolute, out var uri)
                   && uri.Host == "github.com"
            ? uri
            : new Uri($"https://github.com/{Repository}/releases/latest");
        return new AvailableUpdate(tag!, page);
    }

    public static async Task<AvailableUpdate?> FetchAsync(CancellationToken cancel = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"QuotaBar-Windows/{Current}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        var json = await http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases/latest", cancel);
        return FromRelease(json, Current);
    }
}
