using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Edamichi.Git;

namespace Edamichi.GitHub;

/// <summary>
/// GitHub のアカウントごとの、コミットに使う名前とメールアドレス。
/// 一度決めたものは Edamichi の設定に保存し、コミット欄の「名前とメールを変更…」で変えられる。
/// 最初に決めるとき: 既定のアカウントは git のグローバルの設定 (user.name / user.email) があればそれ (今までのコミットと同じ)、
/// それ以外は GitHub のプロフィール (公開メール、なければ noreply アドレス)。
/// </summary>
public static class AccountIdentities
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>アカウントの名前とメール (保存したもの、なければ決めて保存する)。決められなければ null。</summary>
    public static async Task<CommitIdentity?> ResolveAsync(Settings settings, string host, string user)
    {
        if (settings.IdentityFor(host, user) is { IsComplete: true } saved) return saved;
        await Gate.WaitAsync();
        try
        {
            if (settings.IdentityFor(host, user) is { IsComplete: true } again) return again;
            CommitIdentity? id = null;
            // 既定のアカウントは、今まで git が使っていた名前とメールを引き継ぐ (テストでは実際の設定を読まない)
            if (!AppEnv.TestMode && string.Equals(settings.DefaultAccountFor(host), user, StringComparison.OrdinalIgnoreCase))
                id = await FromGitGlobalAsync();
            id ??= await FromGitHubAsync(host, user);
            if (id == null) return null;
            settings.SetIdentity(host, user, id);
            settings.Save();
            return id;
        }
        finally { Gate.Release(); }
    }

    /// <summary>git のグローバルの設定の user.name / user.email (どちらもあるときだけ)。</summary>
    public static async Task<CommitIdentity?> FromGitGlobalAsync()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var n = await GitRunner.RunAsync(home, new[] { "config", "--global", "--get", "user.name" });
        var e = await GitRunner.RunAsync(home, new[] { "config", "--global", "--get", "user.email" });
        var id = new CommitIdentity { Name = n.Ok ? n.Stdout.Trim() : "", Email = e.Ok ? e.Stdout.Trim() : "", Source = L("git の設定") };
        return id.IsComplete ? id : null;
    }

    /// <summary>そのアカウントのトークン (gh から取得、保存しない) で GitHub のプロフィールを読む。</summary>
    public static async Task<CommitIdentity?> FromGitHubAsync(string host, string user)
    {
        if (AppEnv.GitHubApiOverride is { } api) return await FromApiAsync(host, api, "test-" + user);
        if (AppEnv.TestMode) return null;
        var r = await GhCli.RunAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            new[] { "auth", "token", "--hostname", host, "--user", user });
        var token = r.Ok ? r.Stdout.Trim() : "";
        return token.Length == 0 ? null : await FromApiAsync(host, GitHubNotificationClient.ApiBaseFor(host), token);
    }

    public static async Task<CommitIdentity?> FromApiAsync(string host, string apiBase, string token)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Edamichi", "0.4"));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var res = await http.GetAsync(apiBase.TrimEnd('/') + "/user");
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var u = doc.RootElement;
            string? S(string k) => u.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            long id = u.TryGetProperty("id", out var iv) && iv.ValueKind == JsonValueKind.Number ? iv.GetInt64() : 0;
            return CommitIdentity.FromGitHubUser(host, S("login") ?? "", id, S("name"), S("email"));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }
}
