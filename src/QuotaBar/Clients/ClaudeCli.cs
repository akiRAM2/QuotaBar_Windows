using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using QuotaBar.Core;

namespace QuotaBar.Clients;

public enum ClaudeAuthentication { LoggedIn, LoggedOut, Unavailable }

public static class ClaudeCli
{
    public static CliCommand? Executable() =>
        CliLocator.Find("claude", [CliLocator.UserPath(".local", "bin", "claude.exe")]);

    public static UsageSnapshot FetchUsage()
    {
        var command = Executable() ?? throw new UsageException("Claude CLIが見つかりません。");
        var output = CliProcess.Run(command, ["--safe-mode", "--tools", "", "--print", "/usage"],
            environment: new Dictionary<string, string>
            {
                ["DISABLE_AUTOUPDATER"] = "1",
                ["FORCE_AUTOUPDATE_PLUGINS"] = "0",
            });
        return ClaudeUsageParser.Parse(output);
    }

    public static ClaudeAuthentication ParseAuthentication(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject json && json["loggedIn"] is JsonValue value && value.TryGetValue(out bool loggedIn))
                return loggedIn ? ClaudeAuthentication.LoggedIn : ClaudeAuthentication.LoggedOut;
        }
        catch { }
        return ClaudeAuthentication.Unavailable;
    }

    /// <summary>Use the official CLI's local auth status. Never read or export credentials.</summary>
    public static ClaudeAuthentication Authentication()
    {
        var command = Executable();
        if (command is null) return ClaudeAuthentication.Unavailable;
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            using var process = new Process { StartInfo = command.StartInfo(["auth", "status"], home) };
            process.ErrorDataReceived += (_, _) => { };
            process.Start();
            process.StandardInput.Close();
            process.BeginErrorReadLine();
            var reading = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(8000)) { CliProcess.KillTree(process); return ClaudeAuthentication.Unavailable; }
            return ParseAuthentication(reading.GetAwaiter().GetResult());
        }
        catch { return ClaudeAuthentication.Unavailable; }
    }

    /// <summary>Opens a console window that runs the official login flow.</summary>
    public static void OpenLogin()
    {
        var command = Executable();
        var script = command is null
            ? "echo Claude CLIが見つかりません。ターミナルで claude auth login を実行してください。& pause"
            : $"echo Claude CLIへのログイン後、QuotaBarの更新ボタンで使用枠を表示できます。& \"{command.Path}\" auth login & echo ログイン処理が終了しました。& pause";
        Process.Start(new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            Arguments = $"/d /s /c \"chcp 65001 >nul & {script}\"",
            UseShellExecute = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        });
    }
}

public static partial class ClaudeUsageParser
{
    [GeneratedRegex(@"^Current (session|week \(all models\)):\s*([0-9]+(?:\.[0-9]+)?)% used(.*)$", RegexOptions.Multiline)]
    private static partial Regex UsageLine();

    [GeneratedRegex(@"(?:^|[·•|])\s*resets\s+([^·•|]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ResetSegment();

    [GeneratedRegex(@"^(?:(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) (\d{1,2})(?:, (?<year>[0-9]{4}))?(?:,| at) )?(\d{1,2})(?::(\d{2}))?\s?(am|pm)(?: \(([^)]+)\))?$", RegexOptions.IgnoreCase)]
    private static partial Regex ResetText();

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    public static UsageSnapshot Parse(string output, DateTimeOffset? nowValue = null, TimeZoneInfo? fallbackZone = null)
    {
        var now = nowValue ?? DateTimeOffset.Now;
        UsageWindow? five = null, week = null;
        foreach (Match match in UsageLine().Matches(output.Replace("\r", "")))
        {
            if (!double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
                || percent is < 0 or > 100) continue;
            var resetMatch = ResetSegment().Match(match.Groups[3].Value);
            var resetText = resetMatch.Success ? resetMatch.Groups[1].Value.Trim() : null;
            var window = new UsageWindow(percent, resetText is null ? null : ResetDate(resetText, now, fallbackZone));
            if (match.Groups[1].Value == "session") five = window; else week = window;
        }
        if (five is null && week is null)
            throw new UsageException("Claudeの使用枠が返されませんでした。CLIを更新し、claude auth login を確認してください。");
        return new UsageSnapshot(Provider.Claude, now) { FiveHour = five, Weekly = week };
    }

    /// <summary>
    /// /usage may include the year for resets across New Year, e.g. "Jan 1, 2027, 7am (Asia/Tokyo)".
    /// Without a zone name the CLI uses the machine's local time.
    /// </summary>
    public static DateTimeOffset? ResetDate(string text, DateTimeOffset now, TimeZoneInfo? fallbackZone = null)
    {
        var match = ResetText().Match(text);
        if (!match.Success) return null;
        var zone = fallbackZone ?? TimeZoneInfo.Local;
        if (match.Groups[6].Success)
        {
            try { zone = TimeZoneInfo.FindSystemTimeZoneById(match.Groups[6].Value); }
            catch { /* Unknown zone: keep the fallback. */ }
        }
        var local = TimeZoneInfo.ConvertTime(now, zone);
        int year = local.Year, month = local.Month, day = local.Day;
        var explicitDay = match.Groups[1].Success;
        var explicitYear = match.Groups["year"];
        if (explicitYear.Success)
        {
            year = int.Parse(explicitYear.Value, CultureInfo.InvariantCulture);
            if (year == 0) return null;
        }
        if (explicitDay)
        {
            month = Array.IndexOf(Months, match.Groups[1].Value.ToLowerInvariant()) + 1;
            day = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        }
        var hour = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        if (hour is < 1 or > 12) return null;
        var minute = match.Groups[4].Success ? int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
        if (minute is < 0 or > 59) return null;
        hour = hour % 12 + (match.Groups[5].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        if (day < 1 || day > DateTime.DaysInMonth(year, month)) return null;

        DateTimeOffset Build(DateTime wall) => new(wall, zone.GetUtcOffset(wall));
        var result = Build(new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified));
        if (explicitDay && !explicitYear.Success && result < now.AddDays(-31))
            result = Build(result.DateTime.AddYears(1));
        else if (!explicitDay && result < now.AddSeconds(-120))
            result = Build(result.DateTime.AddDays(1));
        if (result < now.AddDays(-1) || result > now.AddDays(8)) return null;
        return result;
    }
}
