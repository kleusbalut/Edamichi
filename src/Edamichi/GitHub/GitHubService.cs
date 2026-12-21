using Edamichi.Git;

namespace Edamichi.GitHub;

/// <summary>
/// リポジトリごとの GitHub 連携。origin (なければ最初のリモート) の URL から GitHub のリポジトリを判定し、
/// 必要になった時点でトークンを取得してクライアントを作る。
/// </summary>
public sealed class GitHubService
{
    private readonly string _root;
    private GitHubClient? _client;
    private string? _me;

    private GitHubService(GitHubRepoRef repo, string root, string remoteName)
    {
        Repo = repo;
        _root = root;
        RemoteName = remoteName;
    }

    public GitHubRepoRef Repo { get; }
    /// <summary>この GitHub のリポジトリを指すリモートの名前 (origin など)。</summary>
    public string RemoteName { get; }
    public string? TokenSource { get; private set; }
    /// <summary>このリポジトリで使うアカウント (null = gh の使用中のアカウント)。変えたら Reset する。</summary>
    public string? PreferredUser { get; set; }

    /// <summary>GitHub (github.com / GitHub Enterprise) のリポジトリなら連携を作る。</summary>
    public static async Task<GitHubService?> DetectAsync(GitRepo repo, IReadOnlyList<string> remoteNames)
    {
        // テスト用: --github-repo owner/name
        if (AppEnv.GitHubRepoOverride is { } ov && ov.Contains('/'))
        {
            var p = ov.Split('/', 2);
            return new GitHubService(new GitHubRepoRef("github.com", p[0], p[1]), repo.Root, "origin");
        }
        var remote = remoteNames.Contains("origin") ? "origin" : remoteNames.FirstOrDefault();
        if (remote == null) return null;
        var r = await GitRunner.RunAsync(repo.Root, new[] { "remote", "get-url", remote });
        if (!r.Ok) return null;
        var gh = GitHubRepoRef.Parse(r.Stdout.Trim());
        if (gh == null) return null;
        // github.com 以外は、ホスト名に github を含むもの (GitHub Enterprise) だけ対象にする
        if (!gh.IsGitHubCom && !gh.Host.Contains("github", StringComparison.OrdinalIgnoreCase)) return null;
        return new GitHubService(gh, repo.Root, remote);
    }

    /// <summary>クライアントを返す。ログインしていなければ GitHubException。</summary>
    public async Task<GitHubClient> GetClientAsync()
    {
        if (_client != null) return _client;
        if (AppEnv.GitHubApiOverride is { } api)
        {
            TokenSource = L("テスト用サーバー");
            return _client = new GitHubClient(Repo, "test-token", api);
        }
        var (token, source) = await GitHubClient.GetTokenAsync(Repo.Host, _root, PreferredUser);
        if (token == null)
            throw new GitHubException(
                L($"{Repo.Host} にログインしていません。ターミナルで「gh auth login") + (Repo.IsGitHubCom ? "" : $" --hostname {Repo.Host}") +
                L("」を実行してから「更新」を押してください (Edamichi はトークンを保存しません)"), System.Net.HttpStatusCode.Unauthorized);
        TokenSource = source;
        return _client = new GitHubClient(Repo, token);
    }

    /// <summary>ログイン中のユーザー名 (自分のコメントだけ編集できるようにするため)。</summary>
    public async Task<string?> GetMeAsync()
    {
        if (_me != null) return _me;
        try { _me = (await (await GetClientAsync()).GetMeAsync()).Login; } catch { }
        return _me;
    }

    /// <summary>ログインし直したときなどに作り直す。</summary>
    public void Reset()
    {
        _client = null;
        _me = null;
    }
}
