using System.Text.Json;
using System.Text.RegularExpressions;

namespace Edamichi.Git;

/// <summary>GitHub CLI (gh) にログインしているアカウント 1 件。</summary>
public sealed record GhAccount(string Host, string User, bool Active, bool Ok, string? TokenSource, string? Protocol, string? Error);

/// <summary>
/// GitHub CLI のアカウント (gh auth status / switch / logout / login)。
/// gh はホスト (github.com や GitHub Enterprise) ごとに複数のアカウントにログインでき、そのうち 1 つが「使用中」になる。
/// Edamichi の GitHub 連携 (PR / Issue) とリモートの作成は、使用中のアカウントを使う。
/// ログインはブラウザでの認証が必要なので、ターミナルで gh auth login を実行してもらう (Edamichi は資格情報を扱わない)。
/// </summary>
public static class GhAuth
{
    /// <summary>ログインしているアカウントの一覧 (ホスト順、使用中を先に)。</summary>
    public static async Task<(List<GhAccount> Accounts, string? Error)> StatusAsync(string workDir)
    {
        var r = await GhCli.RunAsync(workDir, new[] { "auth", "status", "--json", "hosts" });
        if (r.ExitCode == -1) return (new(), r.Stderr);   // gh がない
        if (r.Ok && r.Stdout.TrimStart().StartsWith('{')) return (ParseJson(r.Stdout), null);
        // 古い gh (--json がない): 文字の出力を読む (stdout / stderr のどちらにも出ることがある)
        var text = await GhCli.RunAsync(workDir, new[] { "auth", "status" });
        var list = ParseText(text.Stdout + "\n" + text.Stderr);
        return (list, list.Count == 0 && !text.Ok ? FirstLine(text.Stderr + text.Stdout) : null);
    }

    /// <summary>gh auth status --json hosts の出力: { "hosts": { "github.com": [ { login, active, state, tokenSource, gitProtocol, error } ] } }</summary>
    public static List<GhAccount> ParseJson(string json)
    {
        var list = new List<GhAccount>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("hosts", out var hosts) || hosts.ValueKind != JsonValueKind.Object) return list;
        foreach (var h in hosts.EnumerateObject())
        {
            if (h.Value.ValueKind != JsonValueKind.Array) continue;
            foreach (var a in h.Value.EnumerateArray())
            {
                string? S(string name) => a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                bool active = a.TryGetProperty("active", out var act) && act.ValueKind == JsonValueKind.True;
                var state = S("state") ?? "success";
                var login = S("login") ?? "";
                if (login.Length == 0) continue;
                list.Add(new GhAccount(S("host") ?? h.Name, login, active, state == "success", S("tokenSource"), S("gitProtocol"), S("error")));
            }
        }
        return Sort(list);
    }

    private static readonly Regex AccountLine = new(@"^\s*(?<mark>✓|X|x|×)\s+(?<what>Logged in|Failed to log in) to (?<host>\S+) (?:account|as) (?<user>[^\s(]+)\s*(?:\((?<src>[^)]*)\))?", RegexOptions.Compiled);

    /// <summary>gh auth status の文字の出力 (古い gh・--json が使えないとき)。</summary>
    public static List<GhAccount> ParseText(string text)
    {
        var list = new List<GhAccount>();
        GhAccount? cur = null;
        bool sawActiveLine = false;
        void Flush() { if (cur != null) list.Add(cur); cur = null; }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var m = AccountLine.Match(raw);
            if (m.Success)
            {
                Flush();
                cur = new GhAccount(m.Groups["host"].Value, m.Groups["user"].Value, Active: false, Ok: m.Groups["what"].Value == "Logged in",
                    m.Groups["src"].Success ? m.Groups["src"].Value : null, null, null);
                continue;
            }
            if (cur == null) continue;
            var line = raw.Trim().TrimStart('-').Trim();
            if (line.StartsWith("Active account:", StringComparison.OrdinalIgnoreCase))
            {
                sawActiveLine = true;
                cur = cur with { Active = line.EndsWith("true", StringComparison.OrdinalIgnoreCase) };
            }
            else if (line.StartsWith("Git operations protocol:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("Git operations for", StringComparison.OrdinalIgnoreCase))
                cur = cur with { Protocol = line.Split(':').Last().Trim() };
            else if (!cur.Ok && cur.Error == null && line.Length > 0 && !line.StartsWith("Token", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("To ", StringComparison.Ordinal))
                cur = cur with { Error = line };
        }
        Flush();
        // とても古い gh は「Active account」の行がない (ホストに 1 アカウントだけ) → そのアカウントが使用中
        if (!sawActiveLine) list = list.Select(a => a with { Active = true }).ToList();
        return Sort(list);
    }

    private static List<GhAccount> Sort(List<GhAccount> list) =>
        list.OrderBy(a => a.Host == "github.com" ? 0 : 1).ThenBy(a => a.Host).ThenByDescending(a => a.Active).ThenBy(a => a.User, StringComparer.OrdinalIgnoreCase).ToList();

    public static List<string> SwitchArgs(string host, string user) => new() { "auth", "switch", "--hostname", host, "--user", user };
    public static List<string> LogoutArgs(string host, string user) => new() { "auth", "logout", "--hostname", host, "--user", user };
    /// <summary>ターミナルで実行するログインのコマンド (ブラウザで認証する)。</summary>
    public static List<string> LoginArgs(string host) => new() { "auth", "login", "--hostname", host, "--git-protocol", "https", "--web" };

    /// <summary>
    /// 指定したアカウントで gh を動かすための環境変数 (そのアカウントのトークンを GH_TOKEN に)。
    /// gh の「使用中」を切り替えずに、リポジトリごとのアカウントで GitHub を操作するために使う。
    /// </summary>
    public static async Task<Dictionary<string, string>?> EnvForAsync(string workDir, string host, string? user)
    {
        if (string.IsNullOrEmpty(user)) return null;
        if (GhCli.Fake != null) return new() { ["EDAMICHI_GH_USER"] = user };
        var r = await GhCli.RunAsync(workDir, new[] { "auth", "token", "--hostname", host, "--user", user });
        var token = r.Ok ? r.Stdout.Trim() : "";
        if (token.Length == 0) return null;
        return host == "github.com"
            ? new() { ["GH_TOKEN"] = token, ["GH_HOST"] = host }
            : new() { ["GH_ENTERPRISE_TOKEN"] = token, ["GH_HOST"] = host };
    }

    public static async Task<GitResult> SwitchAsync(string workDir, string host, string user) => await GhCli.RunAsync(workDir, SwitchArgs(host, user));
    public static async Task<GitResult> LogoutAsync(string workDir, string host, string user) => await GhCli.RunAsync(workDir, LogoutArgs(host, user));

    /// <summary>トークンの保存場所を分かる言葉に (keyring = OS の資格情報の保管場所、パス = gh の設定ファイル)。</summary>
    public static string? SourceText(string? source) => source switch
    {
        null or "" => null,
        "keyring" => OperatingSystem.IsWindows() ? L("Windows の資格情報マネージャー") : OperatingSystem.IsMacOS() ? L("キーチェーン") : L("キーリング"),
        "GH_TOKEN" or "GITHUB_TOKEN" or "GH_ENTERPRISE_TOKEN" or "GITHUB_ENTERPRISE_TOKEN" => L("環境変数 ") + source,
        _ when source.Contains('\\') || source.Contains('/') => L("gh の設定ファイル (") + Path.GetFileName(source) + ")",
        _ => source,
    };

    private static string FirstLine(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
}
