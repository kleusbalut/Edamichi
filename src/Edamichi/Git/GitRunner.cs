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

/// <summary>git.exe をウィンドウなしで起動して結果を受け取る薄いラッパー。</summary>
public static class GitRunner
{
    public static string GitExe { get; set; } = "git";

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

    public static async Task<GitResult> RunAsync(string workDir, IReadOnlyList<string> args, byte[]? stdin = null,
        CancellationToken ct = default, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(GitExe)
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin != null,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.quotepath=false");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("color.ui=false");
        foreach (var a in args) psi.ArgumentList.Add(a);

        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        // エディタが起動して固まらないように
        psi.Environment["GIT_EDITOR"] = "true";
        psi.Environment["GIT_SEQUENCE_EDITOR"] = "true";
        // エラー内容から解決策を推測するため、git のメッセージは英語に固定
        psi.Environment["LANGUAGE"] = "en";
        if (env != null)
            foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        WslPath.AddGitConfig(psi.Environment, workDir);

        using var p = new Process { StartInfo = psi };
        try
        {
            // 起動は UI のスレッドでしない (環境によっては 1 回に 0.1〜0.3 秒かかり、続けて起動すると画面が固まる)
            await Task.Run(() => p.Start()).ConfigureAwait(false);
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
