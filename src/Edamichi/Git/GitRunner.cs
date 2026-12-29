using System.Diagnostics;
using System.Text;

namespace Edamichi.Git;

public sealed class GitResult
{
    public GitResult(int exitCode, byte[] stdout, string stderr)
    {
        ExitCode = exitCode;
        StdoutBytes = stdout;
        Stderr = stderr;
    }

    public int ExitCode { get; }
    public byte[] StdoutBytes { get; }
    public string Stderr { get; }
    public bool Ok => ExitCode == 0;

    private string? _stdout;
    public string Stdout => _stdout ??= Encoding.UTF8.GetString(StdoutBytes);

    /// <summary>エラー表示用。stderr が空なら stdout を返す。</summary>
    public string Message
    {
        get
        {
            var s = string.IsNullOrWhiteSpace(Stderr) ? Stdout : Stderr;
            return s.Trim();
        }
    }
}

public sealed class GitException : Exception
{
    public GitException(string command, GitResult result)
        : base(result.Message.Length > 0 ? result.Message : L($"git {command} が失敗しました (exit {result.ExitCode})"))
    {
        Command = command;
        Result = result;
    }

    public string Command { get; }
    public GitResult Result { get; }
}

/// <summary>git をウィンドウなしで起動して結果を受け取る薄いラッパー。WSL の中のフォルダでは、WSL の中の git を動かす (<see cref="WslGit"/>)。</summary>
public static class GitRunner
{
    private static string s_gitExe = "git";

    /// <summary>git の実行ファイル。名前 (既定) か絶対パスを入れると、起動に使う絶対パスを返す (見つからなければ空)。</summary>
    public static string GitExe { get => ToolPath.Resolve(s_gitExe); set => s_gitExe = value; }

    /// <summary>バックグラウンド処理用: 資格情報のダイアログを出さない。</summary>
    public static readonly IReadOnlyDictionary<string, string> NonInteractiveEnv = new Dictionary<string, string>
    {
        ["GCM_INTERACTIVE"] = "never",
        ["GIT_ASKPASS"] = "",
        ["SSH_ASKPASS"] = "",
    };

    /// <summary>
    /// git の認証で使うユーザー名を指定する -c の並び (credential.https://ホスト.username=ユーザー)。
    /// Git Credential Manager はユーザー名ごとに資格情報を持つので、これでアカウントを選べる。
    /// </summary>
    public static string[] CredentialArgs(IEnumerable<KeyValuePair<string, string>> hostUsers) =>
        hostUsers.SelectMany(kv => new[] { "-c", $"credential.https://{kv.Key}.username={kv.Value}" }).ToArray();

    /// <summary>git の起動のしかた。WSL の中のフォルダなら wsl.exe で、WSL の中の git を動かす。</summary>
    public static ProcessStartInfo CreateStartInfo(string workDir, IReadOnlyList<string> args, bool stdin = false, IReadOnlyDictionary<string, string>? env = null)
    {
        var wsl = WslPath.Parse(workDir);
        var psi = new ProcessStartInfo(wsl != null ? ToolPath.Wsl : GitExe)
        {
            WorkingDirectory = wsl != null ? Environment.SystemDirectory : workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin || wsl != null,   // wsl.exe に、このアプリの標準入力を引き継がせない (使わなければすぐ閉じる)
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        var all = new[] { "-c", "core.quotepath=false", "-c", "color.ui=false" }.Concat(args);
        var vars = new Dictionary<string, string>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_OPTIONAL_LOCKS"] = "0",
            // エディタが起動して固まらないように
            ["GIT_EDITOR"] = "true",
            ["GIT_SEQUENCE_EDITOR"] = "true",
            // エラー内容から解決策を推測するため、git のメッセージは英語に固定
            ["LANGUAGE"] = "en",
        };
        if (env != null)
            foreach (var kv in env) vars[kv.Key] = kv.Value;

        if (wsl != null) WslGit.Fill(psi, wsl, all, vars);
        else
        {
            foreach (var a in all) psi.ArgumentList.Add(a);
            foreach (var kv in vars) psi.Environment[kv.Key] = kv.Value;
        }
        return psi;
    }

    /// <summary>git が動くか (入っていない・壊れているときは false)。開けない理由が、リポジトリの側か git の側かを見分ける。</summary>
    public static async Task<bool> IsUsableAsync() =>
        (await RunAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), new[] { "--version" }).ConfigureAwait(false)).Ok;

    public static async Task<GitResult> RunAsync(string workDir, IReadOnlyList<string> args, byte[]? stdin = null,
        CancellationToken ct = default, IReadOnlyDictionary<string, string>? env = null)
    {
        // WSL の git に資格情報の設定がなければ、Windows の Git Credential Manager を使う
        // (設定があるときに足すと、GCM の資格情報が WSL の側 (平文の store など) にも保存されてしまう)
        if (WslPath.IsWsl(workDir) && WslGit.UsesNetwork(args) && await WslGit.FindCredentialManagerAsync().ConfigureAwait(false) is { } gcm
            && (await RunAsync(workDir, new[] { "config", "--get-regexp", @"^credential\.(.*\.)?helper$" }, ct: ct).ConfigureAwait(false)).ExitCode == 1)
            args = WslGit.CredentialHelperArgs(gcm).Concat(args).ToArray();

        var psi = CreateStartInfo(workDir, args, stdin != null, env);
        using var p = new Process { StartInfo = psi };
        try
        {
            // 起動は UI のスレッドでしない (環境によっては 1 回に 0.1〜0.3 秒かかり、続けて起動すると画面が固まる)
            await Task.Run(() => ToolPath.Start(p)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new GitResult(-1, Array.Empty<byte>(), L("git を起動できませんでした: ") + ex.Message);
        }

        var outTask = ReadAllAsync(p.StandardOutput.BaseStream);
        var errTask = p.StandardError.ReadToEndAsync();

        if (stdin != null)
        {
            try
            {
                await p.StandardInput.BaseStream.WriteAsync(stdin, ct).ConfigureAwait(false);
                await p.StandardInput.BaseStream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (IOException) { /* プロセスが先に終了した */ }
            finally { p.StandardInput.Close(); }
        }
        else if (psi.RedirectStandardInput) p.StandardInput.Close();

        try
        {
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw;
        }

        var stdout = await outTask.ConfigureAwait(false);
        var stderr = await errTask.ConfigureAwait(false);
        return new GitResult(p.ExitCode, stdout, stderr);
    }

    private static async Task<byte[]> ReadAllAsync(Stream s)
    {
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms).ConfigureAwait(false);
        return ms.ToArray();
    }

    public static string Display(IReadOnlyList<string> args)
    {
        var sb = new StringBuilder("git");
        foreach (var a in args)
        {
            sb.Append(' ');
            sb.Append(a.Contains(' ') ? "\"" + a + "\"" : a);
        }
        return sb.ToString();
    }
}
