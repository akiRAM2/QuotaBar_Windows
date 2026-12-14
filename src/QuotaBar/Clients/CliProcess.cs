using System.Diagnostics;
using System.IO;
using System.Text;
using QuotaBar.Core;

namespace QuotaBar.Clients;

/// <summary>A resolved CLI. Batch shims (npm .cmd) are launched through cmd.exe.</summary>
public sealed record CliCommand(string Path)
{
    public bool IsBatch => Path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                           || Path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    public ProcessStartInfo StartInfo(IEnumerable<string> arguments, string workingDirectory)
    {
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        if (IsBatch)
        {
            info.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            var line = string.Join(" ", new[] { Path }.Concat(arguments).Select(QuoteForCmd));
            info.Arguments = $"/d /s /c \"{line}\"";
        }
        else
        {
            info.FileName = Path;
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
        }
        return info;
    }

    private static string QuoteForCmd(string value) =>
        value.Length > 0 && value.All(c => char.IsLetterOrDigit(c) || "-_/.:\\".Contains(c)) ? value : $"\"{value}\"";
}

public static class CliLocator
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Fixed well-known locations first, then PATH (exe before batch shims).</summary>
    public static CliCommand? Find(string name, IEnumerable<string> preferred) =>
        FindAll(name, preferred).FirstOrDefault();

    public static IReadOnlyList<CliCommand> FindAll(string name, IEnumerable<string> preferred)
    {
        var found = new List<CliCommand>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddIfExists(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            try
            {
                var full = System.IO.Path.GetFullPath(candidate);
                if (seen.Add(full) && File.Exists(full)) found.Add(new CliCommand(full));
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        foreach (var candidate in preferred) AddIfExists(candidate);
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var extension in new[] { ".exe", ".cmd", ".bat" })
            foreach (var directory in directories)
            {
                try { AddIfExists(System.IO.Path.Combine(directory.Trim('"'), name + extension)); }
                catch (ArgumentException) { }
            }
        return found;
    }

    public static string UserPath(params string[] parts) => System.IO.Path.Combine([Home, .. parts]);
}

public static class CliProcess
{
    private const int MaxOutput = 4_194_304;

    public static string WorkspaceDirectory => Path.Combine(UsageStore.DefaultDirectory, "PollingWorkspace");

    /// <summary>Only fixed built-in quota commands are passed here. Output stays in memory.</summary>
    public static string Run(CliCommand command, IEnumerable<string> arguments, TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        Directory.CreateDirectory(WorkspaceDirectory);
        var startInfo = command.StartInfo(arguments, WorkspaceDirectory);
        if (environment is not null)
            foreach (var (key, value) in environment) startInfo.Environment[key] = value;
        using var process = new Process { StartInfo = startInfo };
        var output = new StringBuilder();
        var gate = new object();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (gate) { if (output.Length < MaxOutput) output.AppendLine(e.Data); }
        };
        process.ErrorDataReceived += (_, _) => { };
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            if (!process.WaitForExit(timeout ?? TimeSpan.FromSeconds(35)))
                throw new UsageException("使用量の取得がタイムアウトしました。CLIのログイン状態と接続を確認してください。");
            process.WaitForExit(); // flush async readers
            if (process.ExitCode != 0)
                throw new UsageException("公式CLIから使用量を取得できませんでした。ログイン状態を確認してください。");
            lock (gate) return output.ToString();
        }
        finally { KillTree(process); }
    }

    public static void KillTree(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
    }
}
