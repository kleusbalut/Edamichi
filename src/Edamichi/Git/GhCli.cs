using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Edamichi.Git;

/// <summary>GitHub CLI の repo list の 1 件。</summary>
public sealed class GhRepoEntry
{
    public string Name { get; set; } = "";
    public string NameWithOwner { get; set; } = "";
    public string Url { get; set; } = "";
    public string SshUrl { get; set; } = "";
    public bool IsPrivate { get; set; }
    public string? Description { get; set; }
}

/// <summary>
/// GitHub CLI (gh) の呼び出し。リモートの設定 (GitHub にリポジトリを作る・既存のリポジトリを選ぶ) に使う。
/// ログインは gh auth login のものを使い、Edamichi は資格情報を扱わない。
/// テストでは <see cref="Fake"/> に差し替え、本物の GitHub には触らない。
/// </summary>
public static class GhCli
{
    private static string s_exe = "gh";

    /// <summary>gh の実行ファイル。名前 (既定) か絶対パスを入れると、起動に使う絶対パスを返す (見つからなければ空)。</summary>
    public static string Exe { get => ToolPath.Resolve(s_exe); set => s_exe = value; }
    /// <summary>テスト用の偽の gh (null = 本物を呼ぶ)。</summary>
    public static Func<string, IReadOnlyList<string>, Task<GitResult>>? Fake { get; set; }

    /// <summary>env: 追加の環境変数 (リポジトリごとのアカウントで動かすときの GH_TOKEN など)。</summary>
    public static async Task<GitResult> RunAsync(string workDir, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env = null)
    {
        if (Fake != null) return await Fake(workDir, env?.TryGetValue("EDAMICHI_GH_USER", out var fu) == true ? args.Append("--as:" + fu).ToList() : args);
        var psi = CreateStartInfo(workDir, args, env);
        using var p = new Process { StartInfo = psi };
        try { await Task.Run(() => ToolPath.Start(p)).ConfigureAwait(false); }   // 起動は UI のスレッドでしない (GitRunner と同じ)
        catch (Exception ex) { return new GitResult(-1, Array.Empty<byte>(), L("GitHub CLI (gh) を起動できませんでした: ") + ex.Message); }
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        return new GitResult(p.ExitCode, Encoding.UTF8.GetBytes(await outTask), await errTask);
    }

    /// <summary>gh の起動のしかた。</summary>
    public static ProcessStartInfo CreateStartInfo(string workDir, IReadOnlyList<string> args, IReadOnlyDictionary<string, string>? env = null)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GH_PROMPT_DISABLED"] = "1";      // 入力待ちで固まらないように
        psi.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        psi.Environment["GH_PAGER"] = "";
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (env != null)
            foreach (var kv in env.Where(kv => kv.Key != "EDAMICHI_GH_USER")) psi.Environment[kv.Key] = kv.Value;
        WslPath.AddGitConfig(psi.Environment, workDir);   // gh は中で git を動かす
        return psi;
    }

    public static string Display(IReadOnlyList<string> args) =>
        "gh " + string.Join(" ", args.Select(a => a.Length == 0 || a.Contains(' ') ? "\"" + a + "\"" : a));

    /// <summary>gh が使えるか。Installed = 起動できた、Login = ログイン中のアカウント (未ログインなら null)。</summary>
    public static async Task<(bool Installed, string? Login, string? Error)> StatusAsync(string workDir, IReadOnlyDictionary<string, string>? env = null)
    {
        var r = await RunAsync(workDir, new[] { "api", "user", "--jq", ".login" }, env);
        if (r.ExitCode == -1) return (false, null, r.Stderr);
        if (!r.Ok) return (true, null, FirstLine(r.Stderr));
        var login = r.Stdout.Trim();
        return (true, login.Length > 0 ? login : null, null);
    }

    /// <summary>所属している組織。</summary>
    public static async Task<List<string>> OrgsAsync(string workDir, IReadOnlyDictionary<string, string>? env = null)
    {
        var r = await RunAsync(workDir, new[] { "api", "user/orgs", "--paginate", "--jq", ".[].login" }, env);
        return r.Ok ? r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : new();
    }

    /// <summary>所有者 (自分または組織) のリポジトリ一覧。</summary>
    public static async Task<List<GhRepoEntry>> ReposAsync(string workDir, string owner, IReadOnlyDictionary<string, string>? env = null)
    {
        var r = await RunAsync(workDir, new[] { "repo", "list", owner, "--limit", "300", "--json", "name,nameWithOwner,url,sshUrl,isPrivate,description" }, env);
        if (!r.Ok) throw new GitException("gh repo list", r);
        return ParseRepos(r.Stdout);
    }

    public static List<GhRepoEntry> ParseRepos(string json) =>
        JsonSerializer.Deserialize<List<GhRepoEntry>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

    /// <summary>clone に使うプロトコル (gh config の git_protocol。既定は https)。</summary>
    public static async Task<string> GitProtocolAsync(string workDir)
    {
        var r = await RunAsync(workDir, new[] { "config", "get", "git_protocol" });
        return r.Ok && r.Stdout.Trim() == "ssh" ? "ssh" : "https";
    }

    /// <summary>gh repo create の引数 (今のフォルダをソースにして、リモートを登録する)。visibility: private / public / internal。</summary>
    public static List<string> CreateArgs(string owner, string name, string visibility, string? description, string remote, bool push)
    {
        var a = new List<string> { "repo", "create", $"{owner}/{name}", "--" + visibility, "--source", ".", "--remote", remote };
        if (!string.IsNullOrWhiteSpace(description)) { a.Add("--description"); a.Add(description.Trim()); }
        if (push) a.Add("--push");
        return a;
    }

    /// <summary>GitHub のリポジトリ名に使える文字か (英数字・ハイフン・アンダースコア・ピリオド)。</summary>
    public static bool IsValidRepoName(string name) =>
        name.Length is > 0 and <= 100 && name != "." && name != ".." && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>フォルダ名からリポジトリ名の候補を作る (使えない文字は - に)。</summary>
    public static string SuggestName(string folderName)
    {
        var sb = new StringBuilder();
        foreach (var c in folderName.Trim()) sb.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-');
        var s = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "-{2,}", "-").Trim('-');
        return s.Length > 0 ? s : "my-repository";
    }

    private static string FirstLine(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
}
