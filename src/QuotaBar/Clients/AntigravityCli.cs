using System.Globalization;
using System.IO;
using QuotaBar.Core;

namespace QuotaBar.Clients;

public static class AntigravityCli
{
    public static CliCommand? Executable()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return CliLocator.Find("agy",
        [
            CliLocator.UserPath(".local", "bin", "agy.exe"),
            Path.Combine(local, "Programs", "Antigravity", "bin", "agy.exe"),
            Path.Combine(local, "Programs", "agy", "agy.exe"),
        ]);
    }

    public static UsageSnapshot FetchUsage()
    {
        var command = Executable()
            ?? throw new UsageException("Antigravity CLIが見つかりません。公式CLI（agy）をインストールしてください。");
        // Quota reads must not launch the CLI's background updater or its version-check console.
        var output = CliProcess.Run(command, ["usage"], environment: new Dictionary<string, string>
        {
            // This CLI checks the literal string "true"; "1" does not disable its updater.
            ["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true",
        });
        return Parse(output);
    }

    /// <summary>The dedicated usage command returns four tab-separated columns.</summary>
    public static UsageSnapshot Parse(string output, DateTimeOffset? nowValue = null)
    {
        var now = nowValue ?? DateTimeOffset.Now;
        var groups = new List<UsageQuotaGroup>();
        foreach (var raw in output.Split('\n'))
        {
            var fields = raw.TrimEnd('\r').Split('\t');
            if (fields.Length != 4 || !fields[2].EndsWith('%')) continue;
            if (!double.TryParse(fields[2][..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var remaining)
                || !double.IsFinite(remaining) || remaining is < 0 or > 100) continue;
            var kind = fields[1];
            if (kind is not ("Weekly Limit Remaining" or "Five Hour Limit Remaining")) continue;
            DateTimeOffset? reset = DateTimeOffset.TryParse(fields[3], CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var parsed) && parsed.ToUnixTimeSeconds() > 0 ? parsed : null;
            var window = new UsageWindow(100 - remaining, reset);
            var group = groups.FirstOrDefault(g => g.Name == fields[0]);
            if (group is null) { group = new UsageQuotaGroup(fields[0]); groups.Add(group); }
            if (kind == "Weekly Limit Remaining") group.Weekly = window; else group.FiveHour = window;
        }
        var first = groups.FirstOrDefault()
            ?? throw new UsageException("Antigravityの使用枠が返されませんでした。agyでログイン・初回設定を確認してください。");
        return new UsageSnapshot(Provider.Antigravity, now) { FiveHour = first.FiveHour, Weekly = first.Weekly, Groups = groups };
    }
}
