using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Edamichi.Git;

/// <summary>コミットに使う名前とメールアドレス (GitHub のアカウントごとに Edamichi の設定に保存)。</summary>
public sealed class CommitIdentity
{
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    /// <summary>どこから決めたか (表示用): GitHub のプロフィール / noreply / git の設定 / 手で入力。</summary>
    public string Source { get; set; } = "";

    [JsonIgnore] public bool IsComplete => Name.Trim().Length > 0 && Email.Trim().Length > 0;
    [JsonIgnore] public string Display => $"{Name} <{Email}>";

    /// <summary>git に渡す -c (リポジトリやグローバルの設定より優先される)。</summary>
    public string[] ConfigArgs() => new[] { "-c", $"user.name={Name.Trim()}", "-c", $"user.email={Email.Trim()}" };

    /// <summary>
    /// GitHub のアカウント情報 (/user) から決める: 公開しているメールがあればそれ、なければ github.com の noreply アドレス
    /// (ID+ユーザー名@users.noreply.github.com。GitHub はこのアドレスのコミットをそのアカウントのものとして表示する)。
    /// GitHub Enterprise で公開メールがないときは決められない (null)。
    /// </summary>
    public static CommitIdentity? FromGitHubUser(string host, string login, long id, string? name, string? email)
    {
        string? mail = !string.IsNullOrWhiteSpace(email) ? email.Trim()
            : host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && id > 0 ? $"{id}+{login}@users.noreply.github.com"
            : null;
        if (mail == null || login.Length == 0) return null;
        return new CommitIdentity
        {
            Name = string.IsNullOrWhiteSpace(name) ? login : name.Trim(),
            Email = mail,
            Source = !string.IsNullOrWhiteSpace(email) ? L("GitHub のプロフィール") : L("GitHub の noreply アドレス"),
        };
    }
}

/// <summary>リモートの URL → ブラウザで開くリポジトリのページの URL。</summary>
public static class RemoteUrl
{
    /// <summary>
    /// 対応: https://host/path(.git)、https://user:pass@host/path、git@host:path.git、ssh://git@host(:port)/path.git。
    /// 認証情報やポート (SSH) は取り除き、https のページにする。ローカルのパスなど、ページがないものは null。
    /// </summary>
    public static string? ToWebUrl(string url)
    {
        url = url.Trim();
        string scheme = "https";
        var m = Regex.Match(url, @"^(?<scheme>https?|ssh|git)://(?:[^@/]+@)?(?<host>[^/:]+)(?::\d+)?/(?<path>.+?)(?:\.git)?/*$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            if (m.Groups["scheme"].Value.Equals("http", StringComparison.OrdinalIgnoreCase)) scheme = "http";
        }
        else
        {
            m = Regex.Match(url, @"^(?:[^@/\\]+@)?(?<host>[^/:\\]+):(?<path>[^/\\].*?)(?:\.git)?/*$");
            if (!m.Success) return null;
        }
        var host = m.Groups["host"].Value;
        var path = m.Groups["path"].Value.Trim('/');
        if (host.Length <= 1 || path.Length == 0) return null;   // C:\… や C:/… (ドライブ文字) はローカルのパス
        if (host.Equals("ssh.github.com", StringComparison.OrdinalIgnoreCase)) host = "github.com";
        // Azure DevOps の SSH (ssh.dev.azure.com:v3/組織/プロジェクト/リポジトリ) は Web の URL の形が違う
        if (host.Equals("ssh.dev.azure.com", StringComparison.OrdinalIgnoreCase) && path.Split('/') is ["v3", var org, var proj, var repo])
            return $"https://dev.azure.com/{org}/{proj}/_git/{repo}";
        return $"{scheme}://{host}/{path}";
    }
}
