using System.Text;

namespace Edamichi.Git;

/// <summary>
/// テスト用の偽の GitHub CLI。テスト時 (EDAMICHI_TEST / --screenshot) は本物の gh を呼ばず、
/// 架空のアカウント (you-dev / sample-org) で答える。repo create は手元に git remote を登録するだけで、GitHub には何も作らない。
/// </summary>
public static class GhCliFake
{
    public static readonly List<string> Log = new();
    /// <summary>偽のログイン: ワンタイムコードと URL を知らせる (本物では gh の出力から読む)。</summary>
    public static Action<string, string>? LoginStarted { get; set; }
    public static int LoginDelayMs { get; set; } = 1500;

    /// <summary>偽のログイン状態 (ホスト, ユーザー, 使用中, 有効)。</summary>
    public static readonly List<(string Host, string User, bool Active, bool Ok)> Accounts = new()
    {
        ("github.com", "you-dev", true, true),
        ("github.com", "you-work", false, true),
        ("github.example.co.jp", "taro-ent", true, false),
    };

    private static string AuthJson()
    {
        var hosts = Accounts.GroupBy(a => a.Host).Select(g =>
            $"\"{g.Key}\":[" + string.Join(",", g.Select(a =>
                $"{{\"state\":\"{(a.Ok ? "success" : "error")}\",\"active\":{(a.Active ? "true" : "false")},\"host\":\"{a.Host}\",\"login\":\"{a.User}\",\"tokenSource\":\"keyring\",\"gitProtocol\":\"https\"" +
                (a.Ok ? "" : ",\"error\":\"The token in keyring is invalid.\"") + "}")) + "]");
        return "{\"hosts\":{" + string.Join(",", hosts) + "}}";
    }

    public static async Task<GitResult> RunAsync(string workDir, IReadOnlyList<string> args)
    {
        // リポジトリごとのアカウントで動かすとき (本物では GH_TOKEN): 最後に --as:ユーザー が付いてくる
        string? asUser = args.Count > 0 && args[^1].StartsWith("--as:", StringComparison.Ordinal) ? args[^1][5..] : null;
        if (asUser != null) args = args.Take(args.Count - 1).ToList();
        Log.Add(GhCli.Display(args) + (asUser != null ? $"  (as {asUser})" : ""));
        GitResult Out(string s) => new(0, Encoding.UTF8.GetBytes(s), "");
        if (args is ["auth", "status", "--json", "hosts"]) return Out(AuthJson());
        if (args is ["auth", "switch", "--hostname", var sh, "--user", var su])
        {
            if (!Accounts.Any(a => a.Host == sh && a.User == su)) return new GitResult(1, Array.Empty<byte>(), $"not logged in to {sh} account {su}");
            for (int i = 0; i < Accounts.Count; i++)
                if (Accounts[i].Host == sh) Accounts[i] = Accounts[i] with { Active = Accounts[i].User == su };
            return new GitResult(0, Array.Empty<byte>(), $"✓ Switched active account for {sh} to {su}");
        }
        if (args is ["auth", "logout", "--hostname", var lh, "--user", var lu])
        {
            var was = Accounts.FirstOrDefault(a => a.Host == lh && a.User == lu);
            Accounts.RemoveAll(a => a.Host == lh && a.User == lu);
            if (was.Active && Accounts.FirstOrDefault(a => a.Host == lh) is { User: not null } next)
                Accounts[Accounts.IndexOf(next)] = next with { Active = true };
            return new GitResult(0, Array.Empty<byte>(), $"✓ Logged out of {lh} account {lu}");
        }
        if (args is ["api", "user", ..])
            return Out((asUser ?? Accounts.FirstOrDefault(a => a.Host == "github.com" && a.Active).User ?? "you-dev") + "\n");
        if (args is ["auth", "token", "--hostname", var th, "--user", var tu])
            return Accounts.Any(a => a.Host == th && a.User == tu) ? Out($"fake-token-{tu}\n") : new GitResult(1, Array.Empty<byte>(), $"no token found for {tu}");
        // ブラウザでのログイン (デバイスコード)。テスト用に固定のコードを返し、少し待ってから成功にする
        if (args is ["auth", "login", "--hostname", var lgh, ..])
        {
            LoginStarted?.Invoke("ABCD-1234", "https://" + lgh + "/login/device");
            await Task.Delay(LoginDelayMs);
            if (!Accounts.Any(a => a.Host == lgh && a.User == "new-user"))
            {
                for (int i = 0; i < Accounts.Count; i++) if (Accounts[i].Host == lgh) Accounts[i] = Accounts[i] with { Active = false };
                Accounts.Add((lgh, "new-user", true, true));
            }
            return new GitResult(0, Array.Empty<byte>(), "✓ Authentication complete.\n✓ Logged in as new-user\n");
        }
        if (args is ["api", "user/orgs", ..]) return Out("sample-org\n");
        if (args is ["config", "get", "git_protocol"]) return Out("https\n");
        if (args is ["repo", "list", var owner, ..])
            return Out($$"""
                [
                  {"name":"sample-app","nameWithOwner":"{{owner}}/sample-app","url":"https://github.com/{{owner}}/sample-app","sshUrl":"git@github.com:{{owner}}/sample-app.git","isPrivate":true,"description":"サンプルのアプリ"},
                  {"name":"gh-demo","nameWithOwner":"{{owner}}/gh-demo","url":"https://github.com/{{owner}}/gh-demo","sshUrl":"git@github.com:{{owner}}/gh-demo.git","isPrivate":false,"description":""},
                  {"name":"docs","nameWithOwner":"{{owner}}/docs","url":"https://github.com/{{owner}}/docs","sshUrl":"git@github.com:{{owner}}/docs.git","isPrivate":true,"description":"社内向けの資料"}
                ]
                """);
        if (args is ["repo", "create", var full, ..])
        {
            if (full.EndsWith("/sample-app", StringComparison.Ordinal)) return new GitResult(1, Array.Empty<byte>(), "GraphQL: Name already exists on this account (createRepository)");
            int i = args.ToList().IndexOf("--remote");
            var remote = i >= 0 && i + 1 < args.Count ? args[i + 1] : "origin";
            var r = await GitRunner.RunAsync(workDir, new[] { "remote", "add", remote, $"https://github.com/{full}.git" });
            if (!r.Ok) return r;
            return Out($"https://github.com/{full}\n");
        }
        return new GitResult(1, Array.Empty<byte>(), "fake gh: unsupported " + GhCli.Display(args));
    }
}
