using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using QuotaBar.Core;

namespace QuotaBar.Clients;

public sealed class CodexClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromMilliseconds(1500);

    public static CliCommand? Executable() => Executables().FirstOrDefault();

    public static IReadOnlyList<CliCommand> Executables()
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
        // A batch shim can launch PowerShell and other console children despite CreateNoWindow.
        return CliLocator.FindAll("codex", preferred).Where(c => !c.IsBatch).ToList();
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
                var parts = name.Split('_');
                var version = parts.Length > 1 && Version.TryParse(parts[1], out var parsed) ? parsed : new Version();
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
        var candidates = executable is not null ? [executable] : Executables();
        if (candidates.Count == 0)
            throw new UsageException("Codexの実行ファイル（codex.exe）が見つかりません。CodexアプリまたはCLIをインストールしてログインしてください。");
        var limit = timeout ?? DefaultTimeout;
        return ExecuteWithRetry(candidates, command => FetchOnce(command, limit), DefaultRetryDelay);
    }

    internal static UsageSnapshot ExecuteWithRetry(
        IReadOnlyList<CliCommand> candidates,
        Func<CliCommand, UsageSnapshot> attempt,
        TimeSpan retryDelay,
        int maxAttemptsPerCandidate = 2)
    {
        Exception? lastError = null;
        foreach (var candidate in candidates)
        {
            for (var i = 0; i < maxAttemptsPerCandidate; i++)
            {
                try
                {
                    return attempt(candidate);
                }
                catch (CodexTransientException e)
                {
                    lastError = e;
                    // Launch errors (e.g. stale MSIX package during update) fall back to the next binary right away.
                    if (e.SkipRemainingAttemptsForCandidate) break;
                    if (i + 1 < maxAttemptsPerCandidate && retryDelay > TimeSpan.Zero)
                        Thread.Sleep(retryDelay);
                }
            }
        }
        throw lastError is CodexTransientException transient
            ? new UsageException(transient.Message)
            : new UsageException("Codexとの接続が終了しました。CLIのログイン・設定を確認してください。");
    }

    internal static bool TryParseRpcResponse(string line, out int id, out JsonObject? result, out JsonNode? error)
    {
        id = 0;
        result = null;
        error = null;
        JsonObject? message;
        try { message = JsonNode.Parse(line) as JsonObject; } catch { return false; }
        if (message is null) return false;
        // Ignore server-initiated notifications and requests even if they carry an integer id.
        if (message["method"] is not null) return false;
        if (message["id"] is not JsonValue idValue || idValue.GetValueKind() != JsonValueKind.Number) return false;
        if (!idValue.TryGetValue(out long rawId) || rawId is not (1 or 2)) return false;
        id = (int)rawId;
        result = message["result"] as JsonObject;
        error = message["error"];
        return result is not null || error is not null;
    }

    internal static bool IsAuthenticationError(JsonNode? error)
    {
        if (error is null) return false;
        var text = error.ToJsonString();
        return text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
            || text.Contains("unauthenticated", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
            || text.Contains("login required", StringComparison.OrdinalIgnoreCase)
            || text.Contains("sign in", StringComparison.OrdinalIgnoreCase)
            || text.Contains("signed out", StringComparison.OrdinalIgnoreCase)
            || text.Contains("auth required", StringComparison.OrdinalIgnoreCase)
            || text.Contains("invalid_token", StringComparison.OrdinalIgnoreCase)
            || text.Contains("token expired", StringComparison.OrdinalIgnoreCase);
    }

    private static UsageSnapshot FetchOnce(CliCommand command, TimeSpan timeout)
    {
        Directory.CreateDirectory(CliProcess.WorkspaceDirectory);
        using var process = new Process { StartInfo = command.StartInfo(["app-server", "--stdio"], CliProcess.WorkspaceDirectory) };
        process.ErrorDataReceived += (_, _) => { };
        try
        {
            process.Start();
        }
        catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new CodexTransientException(
                "Codexの起動に失敗しました。CodexアプリまたはCLIの状態を確認してください。",
                skipRemainingAttemptsForCandidate: true);
        }
        process.BeginErrorReadLine();
        var input = process.StandardInput;
        input.AutoFlush = true;
        input.NewLine = "\n";
        void Send(JsonObject message) => input.WriteLine(message.ToJsonString());

        try
        {
            using var cts = new CancellationTokenSource(timeout);
            var reading = Task.Run(async () =>
            {
                Send(new JsonObject
                {
                    ["id"] = 1, ["method"] = "initialize",
                    ["params"] = new JsonObject
                    {
                        ["clientInfo"] = new JsonObject { ["name"] = "quota_bar", ["title"] = "QuotaBar", ["version"] = "1.0.4" }
                    }
                });
                long total = 0;
                while (true)
                {
                    var line = await process.StandardOutput.ReadLineAsync(cts.Token)
                        ?? throw new CodexTransientException("Codexとの接続が終了しました。CLIのログイン・設定を確認してください。");
                    total += line.Length;
                    if (total > 4_194_304) throw new UsageException("Codexの応答サイズが上限を超えました。");
                    if (!TryParseRpcResponse(line, out var id, out var result, out var error)) continue;
                    if (error is not null)
                    {
                        if (IsAuthenticationError(error))
                            throw new UsageException("使用枠を取得できませんでした。ターミナルで codex login の状態を確認してください。");
                        throw new CodexTransientException("Codexから使用枠を取得できませんでした。接続やログイン状態を確認してください。");
                    }
                    if (id == 1)
                    {
                        Send(new JsonObject { ["method"] = "initialized" });
                        Send(new JsonObject { ["id"] = 2, ["method"] = "account/rateLimits/read", ["params"] = new JsonObject() });
                    }
                    else if (result is not null)
                    {
                        return UsageSnapshot.Codex(result);
                    }
                }
            }, cts.Token);
            try { return reading.GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                throw new CodexTransientException("Codexの取得がタイムアウトしました。接続を確認して再更新してください。");
            }
            catch (IOException)
            {
                throw new CodexTransientException("Codexとの接続が終了しました。CLIのログイン・設定を確認してください。");
            }
        }
        finally
        {
            try { input.Close(); } catch { }
            if (!process.WaitForExit(1000)) CliProcess.KillTree(process);
        }
    }

    internal sealed class CodexTransientException(string message, bool skipRemainingAttemptsForCandidate = false) : Exception(message)
    {
        public bool SkipRemainingAttemptsForCandidate { get; } = skipRemainingAttemptsForCandidate;
    }
}
