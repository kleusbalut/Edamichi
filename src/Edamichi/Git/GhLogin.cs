using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Edamichi.Git;

/// <summary>
/// ブラウザでの GitHub へのログイン (gh auth login --web のデバイス認証)。ターミナルは使わない。
/// gh が出すワンタイムコードと URL を読み取って知らせ (Edamichi が表示してブラウザを開く)、ブラウザで承認されると gh がトークンを保存して終わる。
/// Edamichi はトークンやパスワードを扱わない。
/// </summary>
public sealed class GhLogin
{
    private static readonly Regex CodeRx = new(@"\b([A-Z0-9]{4}-[A-Z0-9]{4})\b", RegexOptions.Compiled);
    private static readonly Regex UrlRx = new(@"https?://\S+/login/device\S*", RegexOptions.Compiled);
    private static readonly Regex UserRx = new(@"Logged in as (\S+)", RegexOptions.Compiled);

    /// <summary>ワンタイムコードと開く URL が分かった (別スレッドから呼ばれる)。</summary>
    public event Action<string, string>? CodeReady;

    public static List<string> Args(string host) => GhAuth.LoginArgs(host);

    /// <summary>gh の出力からワンタイムコードと URL を読む (新旧の gh の書き方に対応)。</summary>
    public static (string? Code, string? Url) ParseCode(string text)
    {
        var code = CodeRx.Match(text);
        var url = UrlRx.Match(text);
        return (code.Success ? code.Groups[1].Value : null, url.Success ? url.Value.TrimEnd('.', ',') : null);
    }

    public static string? ParseUser(string text) => UserRx.Match(text) is { Success: true } m ? m.Groups[1].Value.TrimEnd('.') : null;

    /// <summary>gh auth login の起動のしかた。</summary>
    public static ProcessStartInfo CreateStartInfo(string workDir, string host)
    {
        var psi = new ProcessStartInfo(GhCli.Exe)
        {
            WorkingDirectory = Directory.Exists(workDir) ? workDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in Args(host)) psi.ArgumentList.Add(a);
        psi.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        psi.Environment["NO_COLOR"] = "1";
        // 環境変数にトークンがあると、gh はログインを断る
        foreach (var name in GitHub.GitHubClient.TokensToHide(host)) psi.Environment.Remove(name);
        // ブラウザは Edamichi が開く (gh には開かせない)
        psi.Environment["GH_BROWSER"] = psi.Environment["BROWSER"] = OperatingSystem.IsWindows() ? "cmd /c rem" : "true";
        return psi;
    }

    /// <summary>ログインを実行して、終わるまで待つ。キャンセルすると gh を止める。</summary>
    public async Task<(bool Ok, string? User, string Output)> RunAsync(string workDir, string host, CancellationToken ct)
    {
        if (GhCli.Fake != null) return await RunFakeAsync(workDir, host, ct);

        var psi = CreateStartInfo(workDir, host);
        using var p = new Process { StartInfo = psi };
        try { ToolPath.Start(p); }
        catch (Exception ex) { return (false, null, L("GitHub CLI (gh) を起動できませんでした: ") + ex.Message); }

        var all = new StringBuilder();
        bool notified = false, pressed = false;
        void OnLine(string? line)
        {
            if (line == null) return;
            string text;
            lock (all) { all.AppendLine(line); text = all.ToString(); }
            // 古い gh は「Press Enter to open ...」で止まるので、Enter を送る (ブラウザは開かせない設定)
            if (!pressed && line.Contains("Press Enter", StringComparison.OrdinalIgnoreCase))
            {
                pressed = true;
                try { p.StandardInput.WriteLine(); p.StandardInput.Flush(); } catch { }
            }
            if (notified) return;
            var (code, url) = ParseCode(text);
            if (code != null && (url != null || line.Contains("Press Enter") || text.Contains("copied")))
            {
                notified = true;
                CodeReady?.Invoke(code, url ?? $"https://{host}/login/device");
            }
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            return (false, null, L("キャンセルしました"));
        }
        var output = all.ToString();
        return (p.ExitCode == 0, ParseUser(output), output);
    }

    private async Task<(bool, string?, string)> RunFakeAsync(string workDir, string host, CancellationToken ct)
    {
        void OnStarted(string code, string url) => CodeReady?.Invoke(code, url);
        GhCliFake.LoginStarted = OnStarted;
        try
        {
            var task = GhCli.RunAsync(workDir, Args(host));
            var done = await Task.WhenAny(task, Task.Delay(Timeout.Infinite, ct));
            if (done != task) return (false, null, L("キャンセルしました"));
            var r = await task;
            return (r.Ok, ParseUser(r.Stderr), r.Stderr);
        }
        finally { GhCliFake.LoginStarted = null; }
    }
}
