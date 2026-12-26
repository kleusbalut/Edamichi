using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Edamichi.GitHub;

/// <summary>
/// GitHub の通知 (Notifications API の 1 スレッド = 1 つの PR / Issue)。
/// 自分が作成した・コメントした PR / Issue への返信、メンション、レビュー依頼など、自分が関わっているもの (participating) だけを扱う。
/// </summary>
public sealed class GhNotification
{
    public string Id { get; set; } = "";
    public bool Unread { get; set; }
    /// <summary>通知の理由: author / comment / mention / team_mention / review_requested / assign / state_change など。</summary>
    public string Reason { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastReadAt { get; set; }
    public GhNotificationSubject Subject { get; set; } = new();
    public GhNotificationRepo Repository { get; set; } = new();

    /// <summary>この通知を受け取ったアカウント (Edamichi で設定)。</summary>
    [JsonIgnore] public string Host { get; set; } = "github.com";
    [JsonIgnore] public string Account { get; set; } = "";
    /// <summary>最新のコメント (取得できたとき)。</summary>
    [JsonIgnore] public string? LatestAuthor { get; set; }
    [JsonIgnore] public string? LatestBody { get; set; }

    [JsonIgnore] public bool IsPull => Subject.Type == "PullRequest";
    [JsonIgnore] public bool IsPullOrIssue => Subject.Type is "PullRequest" or "Issue";

    /// <summary>PR / Issue の番号 (subject.url の末尾)。</summary>
    [JsonIgnore]
    public int? Number => Subject.Url is { } u && Regex.Match(u, @"/(?:pulls|issues)/(\d+)/?$") is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    [JsonIgnore] public string NumberText => Number is { } n ? $"#{n}" : "";

    /// <summary>ブラウザで開く URL (PR / Issue のページ。番号がなければリポジトリ)。</summary>
    [JsonIgnore]
    public string HtmlUrl => Number is { } n && Repository.HtmlUrl.Length > 0
        ? $"{Repository.HtmlUrl}/{(IsPull ? "pull" : "issues")}/{n}"
        : Repository.HtmlUrl;

    /// <summary>同じ通知の更新かどうかを見分けるキー (更新されると変わる)。</summary>
    [JsonIgnore] public string Key => $"{Host}/{Account}/{Id}@{UpdatedAt.ToUnixTimeSeconds()}";

    /// <summary>通知の理由を日本語で。</summary>
    [JsonIgnore] public string ReasonText => ReasonLabel(Reason);

    public static string ReasonLabel(string reason) => reason switch
    {
        "author" => L("あなたが作成"),
        "comment" => L("コメントした"),
        "mention" => L("メンション"),
        "team_mention" => L("チームへのメンション"),
        "review_requested" => L("レビュー依頼"),
        "assign" => L("担当"),
        "state_change" => L("状態を変更した"),
        "manual" or "subscribed" => L("購読中"),
        "ci_activity" => "CI",
        _ => reason,
    };

    /// <summary>通知センターの絞り込み (mention / author / comment)。</summary>
    public static bool MatchesFilter(GhNotification n, string filter) => filter switch
    {
        "mention" => n.Reason is "mention" or "team_mention",
        "author" => n.Reason == "author",
        "comment" => n.Reason == "comment",
        "review" => n.Reason == "review_requested",
        _ => true,
    };
}

public sealed class GhNotificationSubject
{
    public string Title { get; set; } = "";
    public string? Url { get; set; }
    public string? LatestCommentUrl { get; set; }
    /// <summary>PullRequest / Issue / Discussion / Release / Commit など。</summary>
    public string Type { get; set; } = "";
}

public sealed class GhNotificationRepo
{
    public string FullName { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
}

/// <summary>Notifications API (アカウント 1 つ分。リポジトリに依存しない)。</summary>
public sealed class GitHubNotificationClient
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly Uri _apiBase;

    public GitHubNotificationClient(string host, string user, string token, string? apiBaseOverride = null)
    {
        Host = host;
        User = user;
        _apiBase = new Uri((apiBaseOverride ?? ApiBaseFor(host)).TrimEnd('/') + "/");
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Edamichi", "0.4"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public string Host { get; }
    public string User { get; }

    public static string ApiBaseFor(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ? "https://api.github.com" : $"https://{host}/api/v3";

    public sealed record ListResult(List<GhNotification>? Items, string? LastModified, int PollSeconds);

    /// <summary>
    /// 自分が関わっている通知 (participating=true) を新しい順に取得する。既読も含める (all=true)。
    /// lastModified を渡すと、変化がなければ Items = null (304) が返る (GitHub の推奨する取得方法。回数の上限にも数えられない)。
    /// </summary>
    public async Task<ListResult> ListAsync(string? lastModified, int perPage = 50)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_apiBase, $"notifications?all=true&participating=true&per_page={perPage}"));
        if (lastModified != null) req.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);
        using var res = await SendRawAsync(req);
        int poll = res.Headers.TryGetValues("X-Poll-Interval", out var pv) && int.TryParse(pv.FirstOrDefault(), out var p) ? p : 60;
        var lm = res.Content.Headers.LastModified is { } d ? d.ToString("R") : res.Headers.TryGetValues("Last-Modified", out var lv) ? lv.FirstOrDefault() : null;
        if (res.StatusCode == HttpStatusCode.NotModified) return new ListResult(null, lastModified, poll);
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw Error(res.StatusCode, text);
        var list = GitHubClient.ReadJson(() => JsonSerializer.Deserialize<List<GhNotification>>(text, Json), res.StatusCode, text);
        foreach (var n in list) { n.Host = Host; n.Account = User; }
        return new ListResult(list, lm, poll);
    }

    /// <summary>既読にする。</summary>
    public async Task MarkReadAsync(string threadId)
    {
        using var req = new HttpRequestMessage(HttpMethod.Patch, new Uri(_apiBase, $"notifications/threads/{Uri.EscapeDataString(threadId)}"));
        using var res = await SendRawAsync(req);
        if (!res.IsSuccessStatusCode) throw Error(res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    /// <summary>このアカウントの通知をすべて既読にする (指定時刻までのもの)。</summary>
    public async Task MarkAllReadAsync(DateTimeOffset until)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, new Uri(_apiBase, "notifications"))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { last_read_at = until.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), read = true }), Encoding.UTF8, "application/json"),
        };
        using var res = await SendRawAsync(req);
        if (!res.IsSuccessStatusCode) throw Error(res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// 最新のコメント (latest_comment_url) の投稿者と本文。
    /// トークンを他所に送らないように、API と同じサーバーの URL だけ読む。
    /// </summary>
    public async Task<(string? User, string? Body)> GetLatestCommentAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !SameOrigin(u)) return (null, null);
        using var req = new HttpRequestMessage(HttpMethod.Get, u);
        using var res = await SendRawAsync(req);
        if (!res.IsSuccessStatusCode) return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            string? user = root.TryGetProperty("user", out var us) && us.ValueKind == JsonValueKind.Object && us.TryGetProperty("login", out var l) ? l.GetString() : null;
            string? body = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
            return (user, body);
        }
        catch (JsonException) { return (null, null); }
    }

    public bool SameOrigin(Uri u) =>
        string.Equals(u.Scheme, _apiBase.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(u.Host, _apiBase.Host, StringComparison.OrdinalIgnoreCase) && u.Port == _apiBase.Port;

    private async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage req)
    {
        try { return await _http.SendAsync(req); }
        catch (HttpRequestException ex) { throw new GitHubException(L($"{Host} に接続できません"), null, ex.Message); }
        catch (TaskCanceledException) { throw new GitHubException(L($"{Host} からの応答がありません (タイムアウト)")); }
    }

    private GitHubException Error(HttpStatusCode status, string body) => (int)status switch
    {
        401 => new GitHubException(L($"{User} の認証に失敗しました。アカウントの管理からログインし直してください"), status, body),
        403 or 404 => new GitHubException(L($"{User} の通知を読む権限がありません (トークンに notifications または repo の権限が必要です)"), status, body),
        _ => new GitHubException(L($"{User} の通知を取得できませんでした ({(int)status})"), status, body),
    };
}

/// <summary>
/// 通知センターの中身: ログインしているアカウントごとに通知を取得してまとめる。
/// 取得は差分 (If-Modified-Since) で行い、前回から増えた未読の通知 (新着) を返す。
/// </summary>
public sealed class NotificationStore
{
    private sealed class AccountState
    {
        public required GitHubNotificationClient Client;
        public List<GhNotification> Items = new();
        public string? LastModified;
        public string? Error;
    }

    private readonly Dictionary<string, AccountState> _accounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seen = new();
    private readonly Dictionary<string, (string? User, string? Body)> _commentCache = new();
    private bool _loadedOnce;

    /// <summary>PR / Issue の通知 (新しい順)。</summary>
    public IReadOnlyList<GhNotification> Items { get; private set; } = Array.Empty<GhNotification>();
    public int UnreadCount => Items.Count(n => n.Unread);
    /// <summary>取得できなかったアカウントのエラー。</summary>
    public IReadOnlyList<string> Errors => _accounts.Values.Where(a => a.Error != null).Select(a => a.Error!).ToList();
    /// <summary>次の取得までの秒数 (GitHub が指定する X-Poll-Interval の最大)。</summary>
    public int PollSeconds { get; private set; } = 60;
    public DateTimeOffset? LastChecked { get; private set; }
    public int AccountCount => _accounts.Count;
    public bool HasLoaded => _loadedOnce;

    private static string Key(string host, string user) => $"{host}/{user}";

    /// <summary>
    /// 通知を取得する。clients: 確認するアカウントのクライアント (アカウントが変わったら入れ替わる)。
    /// 戻り値: 前回の取得以降に届いた (または更新された) 未読の通知。初回は空 (起動時に過去の未読をまとめて知らせない)。
    /// </summary>
    public async Task<List<GhNotification>> RefreshAsync(IEnumerable<GitHubNotificationClient> clients)
    {
        var wanted = clients.ToDictionary(c => Key(c.Host, c.User), StringComparer.OrdinalIgnoreCase);
        foreach (var k in _accounts.Keys.Where(k => !wanted.ContainsKey(k)).ToList()) _accounts.Remove(k);
        foreach (var (k, c) in wanted)
            if (!_accounts.TryGetValue(k, out var st)) _accounts[k] = new AccountState { Client = c };
            else st.Client = c;

        int poll = 60;
        await Task.WhenAll(_accounts.Values.Select(async st =>
        {
            try
            {
                var r = await st.Client.ListAsync(st.LastModified);
                poll = Math.Max(poll, r.PollSeconds);
                st.Error = null;
                if (r.Items == null) return;   // 変化なし
                st.Items = r.Items.Where(n => n.IsPullOrIssue).ToList();
                st.LastModified = r.LastModified;
            }
            catch (GitHubException ex) { st.Error = ex.Message; }
        }));
        PollSeconds = poll;
        LastChecked = DateTimeOffset.Now;

        Items = _accounts.Values.SelectMany(a => a.Items).OrderByDescending(n => n.UpdatedAt).ToList();
        foreach (var n in Items)
            if (_commentCache.TryGetValue(n.Key, out var c)) (n.LatestAuthor, n.LatestBody) = c;

        var fresh = new List<GhNotification>();
        foreach (var n in Items.Where(n => n.Unread))
            if (_seen.Add(n.Key) && _loadedOnce) fresh.Add(n);
        _loadedOnce = true;
        return fresh;
    }

    /// <summary>最新のコメントを読み込む (未読を優先、最大 max 件。読んだものは覚えておく)。</summary>
    public async Task LoadLatestCommentsAsync(int max = 12)
    {
        var targets = Items.Where(n => n.LatestAuthor == null && n.Subject.LatestCommentUrl != null && !_commentCache.ContainsKey(n.Key))
            .OrderByDescending(n => n.Unread).ThenByDescending(n => n.UpdatedAt).Take(max).ToList();
        await Task.WhenAll(targets.Select(async n =>
        {
            if (ClientFor(n) is not { } c) return;
            try
            {
                var r = await c.GetLatestCommentAsync(n.Subject.LatestCommentUrl!);
                // 並行して読み込むので、表への書き込みは 1 つずつ (UI スレッド以外から続くこともある)
                lock (_commentCache) _commentCache[n.Key] = r;
                (n.LatestAuthor, n.LatestBody) = r;
            }
            catch (GitHubException) { }
        }));
    }

    private GitHubNotificationClient? ClientFor(GhNotification n) =>
        _accounts.TryGetValue(Key(n.Host, n.Account), out var st) ? st.Client : null;

    /// <summary>既読にする (GitHub 側も既読になる)。</summary>
    public async Task MarkReadAsync(GhNotification n)
    {
        if (!n.Unread) return;
        if (ClientFor(n) is not { } c) return;
        await c.MarkReadAsync(n.Id);
        n.Unread = false;
        n.LastReadAt = DateTimeOffset.Now;
    }

    /// <summary>すべてのアカウントの通知を既読にする。</summary>
    public async Task MarkAllReadAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var targets = _accounts.Values.Where(a => a.Items.Any(n => n.Unread)).ToList();
        await Task.WhenAll(targets.Select(a => a.Client.MarkAllReadAsync(now)));
        foreach (var n in targets.SelectMany(a => a.Items)) n.Unread = false;
    }
}
