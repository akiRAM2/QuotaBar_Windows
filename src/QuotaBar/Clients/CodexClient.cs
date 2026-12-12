using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using QuotaBar.Core;

namespace QuotaBar.Clients;

public sealed class CodexClient
{
    public static CliCommand? Executable()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var preferred = new List<string>
        {
            CliLocator.UserPath(".local", "bin", "codex.exe"),
            Path.Combine(local, "Programs", "codex", "codex.exe"),
        };
        preferred.AddRange(DesktopExecutables(local));
        // npm installs a node shim; prefer the bundled native binary to avoid an extra node process.
        var shim = CliLocator.Find("codex", []);
        if (shim is not null && shim.IsBatch)
        {
            var root = Path.Combine(Path.GetDirectoryName(shim.Path)!, "node_modules", "@openai");
            foreach (var arch in new[] { ("codex-win32-x64", "x86_64-pc-windows-msvc"), ("codex-win32-arm64", "aarch64-pc-windows-msvc") })
            {
                preferred.Add(Path.Combine(root, "codex", "node_modules", "@openai", arch.Item1, "vendor", arch.Item2, "bin", "codex.exe"));
                preferred.Add(Path.Combine(root, arch.Item1, "vendor", arch.Item2, "bin", "codex.exe"));
                preferred.Add(Path.Combine(root, "codex", "vendor", arch.Item2, "codex", "codex.exe"));
            }
        }
        var executable = CliLocator.Find("codex", preferred);
        // A batch shim can launch PowerShell and other console children despite CreateNoWindow.
        return executable is { IsBatch: false } ? executable : null;
    }

    private static IEnumerable<string> DesktopExecutables(string local)
    {
        var packaged = new List<(Version Version, string Path)>();
        try
        {
            using var packages = Registry.CurrentUser.OpenSubKey(
                @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            foreach (var name in packages?.GetSubKeyNames() ?? [])
            {
                if (!name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)) continue;
                using var package = packages!.OpenSubKey(name);
                if (package?.GetValue("PackageRootFolder") is not string root) continue;
                var executable = Path.Combine(root, "app", "resources", "codex.exe");
                if (!File.Exists(executable)) continue;
                var version = Version.TryParse(name.Split('_')[1], out var parsed) ? parsed : new Version();
                packaged.Add((version, executable));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }

        var candidates = packaged.OrderByDescending(p => p.Version).Select(p => p.Path).ToList();
        // Older desktop releases keep their native CLI in a per-user versioned directory.
        var desktopBin = Path.Combine(local, "OpenAI", "Codex", "bin");
        try
        {
            if (Directory.Exists(desktopBin))
                candidates.AddRange(new DirectoryInfo(desktopBin).EnumerateDirectories()
                    .OrderByDescending(d => d.LastWriteTimeUtc)
                    .Select(d => Path.Combine(d.FullName, "codex.exe")));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return candidates;
    }

    /// <summary>Only initialize and read quota; never create a thread or start inference.</summary>
    public UsageSnapshot Fetch(TimeSpan? timeout = null, CliCommand? executable = null)
    {
        var command = executable ?? Executable()
            ?? throw new UsageException("Codexの実行ファイル（codex.exe）が見つかりません。CodexアプリまたはCLIをインストールしてログインしてください。");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        using var process = new Process { StartInfo = command.StartInfo(["app-server", "--stdio"], home) };
        process.ErrorDataReceived += (_, _) => { };
        process.Start();
        process.BeginErrorReadLine();
        var input = process.StandardInput;
        input.AutoFlush = true;
        input.NewLine = "\n";
        void Send(JsonObject message) => input.WriteLine(message.ToJsonString());

        try
        {
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(25));
            var reading = Task.Run(async () =>
            {
                Send(new JsonObject
                {
                    ["id"] = 1, ["method"] = "initialize",
                    ["params"] = new JsonObject
                    {
                        ["clientInfo"] = new JsonObject { ["name"] = "quota_bar", ["title"] = "QuotaBar", ["version"] = "1.0.0" }
                    }
                });
                long total = 0;
                while (true)
                {
                    var line = await process.StandardOutput.ReadLineAsync(cts.Token)
                        ?? throw new UsageException("Codexとの接続が終了しました。CLIのログイン・設定を確認してください。");
                    total += line.Length;
                    if (total > 4_194_304) throw new UsageException("Codexの応答サイズが上限を超えました。");
                    JsonObject? message;
                    try { message = JsonNode.Parse(line) as JsonObject; } catch { continue; }
                    if (message?["id"] is not JsonValue idValue || !idValue.TryGetValue(out int id) || id is not (1 or 2)) continue;
                    if (message["error"] is not null)
                        throw new UsageException("使用枠を取得できませんでした。ターミナルで codex login の状態を確認してください。");
                    if (id == 1)
                    {
                        Send(new JsonObject { ["method"] = "initialized" });
                        Send(new JsonObject { ["id"] = 2, ["method"] = "account/rateLimits/read", ["params"] = new JsonObject() });
                    }
                    else if (message["result"] is JsonObject result)
                    {
                        return UsageSnapshot.Codex(result);
                    }
                }
            }, cts.Token);
            try { return reading.GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                throw new UsageException("Codexの取得がタイムアウトしました。接続を確認して再更新してください。");
            }
            catch (IOException)
            {
                throw new UsageException("Codexとの接続が終了しました。CLIのログイン・設定を確認してください。");
            }
        }
        finally
        {
            try { input.Close(); } catch { }
            if (!process.WaitForExit(1000)) CliProcess.KillTree(process);
        }
    }
}
