using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Edamichi.Git;

namespace Edamichi.GitHub;

public sealed class GitHubException : Exception
{
    public GitHubException(string message, HttpStatusCode? status = null, string? details = null) : base(message)
    {
        Status = status;
        Details = details;
    }

    public HttpStatusCode? Status { get; }
    public string? Details { get; }
}

/// <summary>
/// GitHub REST API の最小限のクライアント (PR / Issue / コメント)。
/// トークンは Edamichi では保存せず、GitHub CLI (gh) のログイン、なければ Git Credential Manager のものを使う。
/// </summary>
public sealed class GitHubClient
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly string _apiBase;

    public GitHubClient(GitHubRepoRef repo, string token, string? apiBaseOverride = null)
    {
        Repo = repo;
        _apiBase = (apiBaseOverride ?? repo.ApiBase).TrimEnd('/');
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Edamichi", "0.4"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    public GitHubRepoRef Repo { get; }
    private string R => $"/repos/{Repo.Owner}/{Repo.Name}";

    // ------------------------------------------------------------------ 取得

    public Task<GhUser> GetMeAsync() => SendAsync<GhUser>(HttpMethod.Get, "/user");
    public Task<GhRepo> GetRepoAsync() => SendAsync<GhRepo>(HttpMethod.Get, R);

    /// <summary>一覧の 1 ページの件数 (スクロールで次のページを読む)。</summary>
    public const int PageSize = 50;

    public async Task<List<GhItem>> ListPullsAsync(string state, GhSort? sort = null) => (await ListPullsPageAsync(state, sort, 1)).Items;
    public async Task<List<GhItem>> ListIssuesAsync(string state, GhSort? sort = null) => (await ListIssuesPageAsync(state, sort, 1)).Items;

    public async Task<GhPage> ListPullsPageAsync(string state, GhSort? sort, int page)
    {
        var s = sort ?? GhSort.Default;
        var list = await SendAsync<List<GhItem>>(HttpMethod.Get, $"{R}/pulls?state={state}&sort={s.ApiSort}&direction={s.Direction}&per_page={PageSize}&page={page}");
        foreach (var i in list) i.IsPull = true;
        return new GhPage(s.Apply(list), list.Count >= PageSize);
    }

    /// <summary>Issue の一覧 (API は PR も返すので除く。続きがあるかは除く前の件数で判断する)。</summary>
    public async Task<GhPage> ListIssuesPageAsync(string state, GhSort? sort, int page)
    {
        var s = sort ?? GhSort.Default;
        var list = await SendAsync<List<GhItem>>(HttpMethod.Get, $"{R}/issues?state={state}&sort={s.ApiSort}&direction={s.Direction}&per_page={PageSize}&page={page}");
        return new GhPage(s.Apply(list.Where(i => i.PullRequestLink == null)), list.Count >= PageSize);
    }

    public async Task<GhItem> GetPullAsync(int number)
    {
        var i = await SendAsync<GhItem>(HttpMethod.Get, $"{R}/pulls/{number}");
        i.IsPull = true;
        return i;
    }

    public Task<GhItem> GetIssueAsync(int number) => SendAsync<GhItem>(HttpMethod.Get, $"{R}/issues/{number}");

    /// <summary>会話のコメント (Issue / PR 共通)。</summary>
    public Task<List<GhComment>> ListCommentsAsync(int number) =>
        SendAsync<List<GhComment>>(HttpMethod.Get, $"{R}/issues/{number}/comments?per_page=100");

    /// <summary>出来事 (ラベル・担当・レビューの依頼・クローズ・マージ・参照・コミットなど) の一覧 (古い順。最初の 100 件)。</summary>
    public Task<List<GhTimelineEvent>> ListTimelineAsync(int number) =>
        SendAsync<List<GhTimelineEvent>>(HttpMethod.Get, $"{R}/issues/{number}/timeline?per_page=100");

    public Task<List<GhFile>> ListPullFilesAsync(int number) =>
        SendAsync<List<GhFile>>(HttpMethod.Get, $"{R}/pulls/{number}/files?per_page=100");

    // ------------------------------------------------------------------ 検索 (自分の作業)

    private sealed class SearchResult
    {
        public int TotalCount { get; set; }
        public List<GhItem> Items { get; set; } = new();
    }

    /// <summary>
    /// GitHub の検索で絞り込む (例: "author:@me", "review-requested:@me", "assignee:@me")。
    /// state: open / closed / all。PR か Issue かは pulls で指定。
    /// </summary>
    public async Task<List<GhItem>> SearchAsync(bool pulls, string qualifier, string state, GhSort? sort = null) =>
        (await SearchPageAsync(pulls, qualifier, state, sort, 1)).Items;

    /// <summary>
    /// GitHub の検索 (1 ページ分)。qualifier には「author:@me」などの条件のほか、検索欄の文字 (タイトル・本文・コメントが対象) も入れられる。
    /// GitHub の検索で取れるのは先頭 1000 件まで。
    /// </summary>
    public async Task<GhPage> SearchPageAsync(bool pulls, string qualifier, string state, GhSort? sort, int page)
    {
        var s = sort ?? GhSort.Default;
        var r = await SendAsync<SearchResult>(HttpMethod.Get, "/search/issues?q=" + Uri.EscapeDataString(SearchQuery(pulls, qualifier, state)) +
                                                              $"&sort={s.ApiSort}&order={s.Direction}&per_page={PageSize}&page={page}");
        foreach (var i in r.Items) i.IsPull = i.PullRequestLink != null;
        return new GhPage(s.Apply(r.Items), page * PageSize < Math.Min(r.TotalCount, 1000) && r.Items.Count > 0, r.TotalCount);
    }

    public async Task<int> SearchCountAsync(bool pulls, string qualifier, string state)
    {
        var r = await SendAsync<SearchResult>(HttpMethod.Get, "/search/issues?q=" + Uri.EscapeDataString(SearchQuery(pulls, qualifier, state)) + "&per_page=1");
        return r.TotalCount;
    }

    /// <summary>
    /// オープンなものの件数をまとめて数える (例: (true, "author:@me"))。
    /// GraphQL の検索を 1 回だけ使う。REST の検索 (/search/issues) は 1 分に 30 回までと少なく、
    /// 画面を切り替えるたびに件数のバッジで使うと、一覧の検索 (自分が作成など) が上限に当たってしまうため。
    /// GraphQL が使えないとき (古い GitHub Enterprise など) は REST の検索で数える。
    /// </summary>
    public async Task<int[]> OpenCountsAsync(params (bool Pulls, string Qualifier)[] queries)
    {
        if (queries.Length == 0) return Array.Empty<int>();
        var vars = new Dictionary<string, object>();
        var fields = new StringBuilder();
        for (int i = 0; i < queries.Length; i++)
        {
            vars[$"q{i}"] = SearchQuery(queries[i].Pulls, queries[i].Qualifier, "open");
            fields.Append(CultureInfo.InvariantCulture, $" c{i}: search(query: $q{i}, type: ISSUE, first: 0) {{ issueCount }}");
        }
        var decl = string.Join(", ", Enumerable.Range(0, queries.Length).Select(i => $"$q{i}: String!"));
        try
        {
            var doc = await GraphQlAsync($"query({decl}) {{{fields} }}", vars);
            var data = doc.RootElement.GetProperty("data");
            return Enumerable.Range(0, queries.Length).Select(i => data.GetProperty($"c{i}").GetProperty("issueCount").GetInt32()).ToArray();
        }
        catch (GitHubException ex) when (ex.Status is HttpStatusCode.NotFound or null)
        {
            var r = new int[queries.Length];
            for (int i = 0; i < queries.Length; i++) r[i] = await SearchCountAsync(queries[i].Pulls, queries[i].Qualifier, "open");
            return r;
        }
    }

    /// <summary>GraphQL の URL (github.com は api.github.com/graphql、GitHub Enterprise は /api/v3 の代わりに /api/graphql)。</summary>
    private string GraphQlUrl => _apiBase.EndsWith("/api/v3", StringComparison.OrdinalIgnoreCase)
        ? _apiBase[..^"/v3".Length] + "/graphql"
        : _apiBase + "/graphql";

    private async Task<JsonDocument> GraphQlAsync(string query, Dictionary<string, object> variables)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, GraphQlUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { query, variables }), Encoding.UTF8, "application/json"),
        };
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new GitHubException(L($"{Repo.Host} に接続できません。ネットワークやプロキシの設定を確認してください"), null, ex.Message);
        }
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new GitHubException(Explain(res.StatusCode, text, res.Headers), res.StatusCode, text);
        var doc = ReadJson(() => JsonDocument.Parse(text), res.StatusCode, text);
        if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array && errs.GetArrayLength() > 0)
        {
            var msg = errs[0].TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            doc.Dispose();
            throw new GitHubException(L($"GitHub でエラーが発生しました: {msg}"), null, text);
        }
        return doc;
    }

    private string SearchQuery(bool pulls, string qualifier, string state) =>
        $"repo:{Repo.Owner}/{Repo.Name} {(pulls ? "is:pr" : "is:issue")} {qualifier.Trim()}".TrimEnd() + (state == "all" ? "" : $" state:{state}");

    // ------------------------------------------------------------------ マージ (Q10)

    /// <summary>
    /// プルリクエストをマージする。method: merge / squash / rebase。
    /// sha を渡すと、表示中のあとに head が更新されていた場合は GitHub が拒否する (409)。title / message が空なら GitHub の既定。
    /// </summary>
    public Task<GhMergeResult> MergePullAsync(int number, string method, string? sha, string? title, string? message)
    {
        var payload = new Dictionary<string, object> { ["merge_method"] = method };
        if (!string.IsNullOrEmpty(sha)) payload["sha"] = sha;
        if (!string.IsNullOrWhiteSpace(title) && method != "rebase") payload["commit_title"] = title;
        if (!string.IsNullOrWhiteSpace(message) && method != "rebase") payload["commit_message"] = message;
        return SendAsync<GhMergeResult>(HttpMethod.Put, $"{R}/pulls/{number}/merge", payload);
    }

    /// <summary>リモートのブランチを削除する (マージ後の head ブランチの削除)。</summary>
    public async Task DeleteBranchAsync(string branch) =>
        await SendAsync<object>(HttpMethod.Delete, $"{R}/git/refs/heads/{string.Join("/", branch.Split('/').Select(Uri.EscapeDataString))}");

    // ------------------------------------------------------------------ フォークの同期

    /// <summary>
    /// フォークのブランチに、フォーク元の更新を GitHub 上で取り込む (GitHub のページの「Sync fork」と同じ)。
    /// フォークにしかないコミットがなければ fast-forward、あればマージコミットを作る。コンフリクトすると 409。
    /// </summary>
    public async Task<GhSyncForkResult> SyncForkAsync(string branch)
    {
        try { return await SendAsync<GhSyncForkResult>(HttpMethod.Post, $"{R}/merge-upstream", new { branch }); }
        catch (GitHubException ex) when (ex.Status == HttpStatusCode.Conflict)
        {
            throw new GitHubException(L($"フォーク元の変更と、このフォークの {branch} にしかないコミットがコンフリクトするため、GitHub 上では同期できません。フォーク元をリモートに追加して手元でマージし、コンフリクトを解決してからプッシュしてください"), ex.Status, ex.Details);
        }
        catch (GitHubException ex) when (ex.Status == HttpStatusCode.UnprocessableEntity)
        {
            var m = ApiMessage(ex.Details);
            throw new GitHubException(L("フォーク元と同期できませんでした") + (m.Length > 0 ? $": {m}" : L(" (フォーク元に同じ名前のブランチがない可能性があります)")), ex.Status, ex.Details);
        }
    }

    /// <summary>フォークのブランチ (head) とフォーク元のブランチ (base) を比べる。</summary>
    public Task<GhCompare> CompareWithParentAsync(string parentOwner, string parentBranch, string branch) =>
        SendAsync<GhCompare>(HttpMethod.Get, $"{R}/compare/{Uri.EscapeDataString(parentOwner)}:{EscapePath(parentBranch)}...{Uri.EscapeDataString(Repo.Owner)}:{EscapePath(branch)}");

    private static string ApiMessage(string? body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body ?? "");
            return doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
        }
        catch { return ""; }
    }

    // ------------------------------------------------------------------ CI のチェック

    private sealed class CheckRunsResult { public List<GhCheck> CheckRuns { get; set; } = new(); }
    private sealed class StatusResult { public List<StatusItem> Statuses { get; set; } = new(); }
    private sealed class StatusItem
    {
        public string Context { get; set; } = "";
        public string State { get; set; } = "";       // success / failure / error / pending
        public string? Description { get; set; }
        public string? TargetUrl { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset? UpdatedAt { get; set; }
    }

    /// <summary>コミットのチェック (GitHub Actions のチェックラン + 従来のコミットステータス)。</summary>
    public async Task<GhCheckSummary> GetChecksAsync(string sha)
    {
        var runs = await SendAsync<CheckRunsResult>(HttpMethod.Get, $"{R}/commits/{sha}/check-runs?per_page=100");
        var checks = runs.CheckRuns;
        try
        {
            var st = await SendAsync<StatusResult>(HttpMethod.Get, $"{R}/commits/{sha}/status");
            checks.AddRange(st.Statuses.Select(s => new GhCheck
            {
                Name = s.Context,
                Status = s.State == "pending" ? "in_progress" : "completed",
                Conclusion = s.State == "pending" ? null : s.State,
                DetailsUrl = s.TargetUrl,
                Description = s.Description,
                StartedAt = s.CreatedAt,
                CompletedAt = s.State == "pending" ? null : s.UpdatedAt,
            }));
        }
        catch (GitHubException) { /* ステータスがないリポジトリもある */ }
        // 失敗 → 実行中 → 成功 → その他 の順
        int Order(GhCheck c) => c.Kind switch { "fail" => 0, "running" => 1, "ok" => 2, _ => 3 };
        return new GhCheckSummary(checks.OrderBy(Order).ThenBy(c => c.Name).ToList());
    }

    // ------------------------------------------------------------------ Markdown (GitHub と同じ表示)

    private readonly Dictionary<string, string> _markdownCache = new();

    /// <summary>
    /// GitHub と同じ規則 (GFM: 表・タスクリスト・#番号・@メンション・絵文字) で Markdown を HTML にする。
    /// 同じ本文は再取得しない。
    /// </summary>
    public async Task<string> RenderMarkdownAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        if (_markdownCache.TryGetValue(text, out var cached)) return cached;
        using var req = new HttpRequestMessage(HttpMethod.Post, _apiBase + "/markdown")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { text, mode = "gfm", context = Repo.FullName }, Json), Encoding.UTF8, "application/json"),
        };
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new GitHubException(L("Markdown を表示用に変換できませんでした (接続エラー)"), null, ex.Message);
        }
        var html = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new GitHubException(Explain(res.StatusCode, html, res.Headers), res.StatusCode, html);
        if (_markdownCache.Count > 200) _markdownCache.Clear();
        return _markdownCache[text] = html;
    }

    // ------------------------------------------------------------------ Issue テンプレート

    private sealed class ContentItem
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        public string Type { get; set; } = "";      // file / dir
        public string? Content { get; set; }
        public string? Encoding { get; set; }
    }

    /// <summary>ファイルの内容 (既定ブランチ)。ない場合は null。</summary>
    private async Task<string?> GetFileTextAsync(string repoPath, string path)
    {
        try
        {
            var c = await SendAsync<ContentItem>(HttpMethod.Get, $"{repoPath}/contents/{EscapePath(path)}");
            if (c.Type != "file" || c.Content == null) return null;
            return c.Encoding == "base64" ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(c.Content.Replace("\n", ""))).TrimStart('﻿') : c.Content;
        }
        catch (GitHubException ex) when (ex.Status == HttpStatusCode.NotFound) { return null; }
    }

    private async Task<List<ContentItem>?> ListDirAsync(string repoPath, string path)
    {
        try { return await SendAsync<List<ContentItem>>(HttpMethod.Get, $"{repoPath}/contents/{EscapePath(path)}"); }
        catch (GitHubException ex) when (ex.Status == HttpStatusCode.NotFound) { return null; }
        catch (JsonException) { return null; }   // ディレクトリでない (ファイルが返る) 場合
    }

    private static string EscapePath(string path) => string.Join("/", path.Split('/').Select(Uri.EscapeDataString));

    /// <summary>
    /// Issue テンプレートを読み込む (GitHub のページと同じ場所・同じ順番)。
    /// 1) リポジトリの .github/ISSUE_TEMPLATE/ (*.md / *.yml、config.yml)
    /// 2) 古い形式の 1 ファイル (.github/ISSUE_TEMPLATE.md、ISSUE_TEMPLATE.md、docs/ISSUE_TEMPLATE.md)
    /// 3) どちらもなければ、組織 / ユーザーの .github リポジトリの既定のテンプレート
    /// </summary>
    public async Task<IssueTemplateSet> GetIssueTemplatesAsync()
    {
        var own = await LoadTemplatesFromAsync(R, Repo.FullName);
        if (!own.IsEmpty) return own;
        foreach (var legacy in new[] { ".github/ISSUE_TEMPLATE.md", "ISSUE_TEMPLATE.md", "docs/ISSUE_TEMPLATE.md" })
        {
            var text = await GetFileTextAsync(R, legacy);
            if (text != null && IssueTemplateParser.ParseMarkdown(legacy, text) is { } t)
                return new IssueTemplateSet { Templates = { t }, Source = L($"{Repo.FullName} の {legacy}") };
        }
        if (!string.Equals(Repo.Name, ".github", StringComparison.OrdinalIgnoreCase))
        {
            var org = await LoadTemplatesFromAsync($"/repos/{Repo.Owner}/.github", $"{Repo.Owner}/.github");
            if (!org.IsEmpty) return org;
        }
        return new IssueTemplateSet();
    }

    private async Task<IssueTemplateSet> LoadTemplatesFromAsync(string repoPath, string repoName)
    {
        foreach (var dir in new[] { ".github/ISSUE_TEMPLATE", "ISSUE_TEMPLATE" })
        {
            var items = await ListDirAsync(repoPath, dir);
            if (items == null) continue;
            var templates = new List<IssueTemplate>();
            bool blank = true;
            var links = new List<IssueContactLink>();
            // GitHub と同じく、ファイル名の順に並べる
            foreach (var f in items.Where(i => i.Type == "file").OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                var ext = System.IO.Path.GetExtension(f.Name).ToLowerInvariant();
                bool isConfig = f.Name.Equals("config.yml", StringComparison.OrdinalIgnoreCase) || f.Name.Equals("config.yaml", StringComparison.OrdinalIgnoreCase);
                if (ext is not (".md" or ".yml" or ".yaml")) continue;
                var text = await GetFileTextAsync(repoPath, f.Path);
                if (text == null) continue;
                if (isConfig) (blank, links) = IssueTemplateParser.ParseConfig(text);
                else if (ext == ".md") { if (IssueTemplateParser.ParseMarkdown(f.Name, text) is { } t) templates.Add(t); }
                else if (IssueTemplateParser.ParseForm(f.Name, text) is { } form) templates.Add(form);
            }
            return new IssueTemplateSet { Templates = templates, BlankIssuesEnabled = blank, ContactLinks = links, Source = L($"{repoName} の {dir}") };
        }
        return new IssueTemplateSet();
    }

    // ------------------------------------------------------------------ 作成・編集

    public async Task<GhItem> CreatePullAsync(string title, string head, string @base, string body, bool draft)
    {
        var i = await SendAsync<GhItem>(HttpMethod.Post, $"{R}/pulls", new { title, head, @base, body, draft });
        i.IsPull = true;
        return i;
    }

    public Task<GhItem> CreateIssueAsync(string title, string body, IReadOnlyList<string> labels, IReadOnlyList<string>? assignees = null) =>
        SendAsync<GhItem>(HttpMethod.Post, $"{R}/issues", assignees is { Count: > 0 }
            ? new { title, body, labels, assignees }
            : (object)new { title, body, labels });

    /// <summary>タイトル・本文・状態 (open / closed) を変更 (null の項目は変えない)。</summary>
    public async Task<GhItem> UpdateAsync(GhItem item, string? title = null, string? body = null, string? state = null, IReadOnlyList<string>? labels = null)
    {
        var payload = new Dictionary<string, object>();
        if (title != null) payload["title"] = title;
        if (body != null) payload["body"] = body;
        if (state != null) payload["state"] = state;
        if (labels != null && !item.IsPull) payload["labels"] = labels;
        var path = item.IsPull ? $"{R}/pulls/{item.Number}" : $"{R}/issues/{item.Number}";
        var updated = await SendAsync<GhItem>(HttpMethod.Patch, path, payload);
        updated.IsPull = item.IsPull;
        // PR のラベルは Issue の API で変える
        if (labels != null && item.IsPull)
            await SendAsync<List<GhLabel>>(HttpMethod.Put, $"{R}/issues/{item.Number}/labels", new { labels });
        return updated;
    }

    public Task<GhComment> AddCommentAsync(int number, string body) =>
        SendAsync<GhComment>(HttpMethod.Post, $"{R}/issues/{number}/comments", new { body });

    public Task<GhComment> EditCommentAsync(long commentId, string body) =>
        SendAsync<GhComment>(HttpMethod.Patch, $"{R}/issues/comments/{commentId}", new { body });

    // ------------------------------------------------------------------ レビュー (G2)

    public Task<List<GhReview>> ListReviewsAsync(int number) =>
        SendAsync<List<GhReview>>(HttpMethod.Get, $"{R}/pulls/{number}/reviews?per_page=100");

    public Task<List<GhReviewComment>> ListReviewCommentsAsync(int number) =>
        SendAsync<List<GhReviewComment>>(HttpMethod.Get, $"{R}/pulls/{number}/comments?per_page=100");

    /// <summary>
    /// レビューを送信する。event: APPROVE (承認) / REQUEST_CHANGES (変更を要求) / COMMENT (コメントのみ)。
    /// 行コメントはまとめて 1 つのレビューとして送る (GitHub のページの「Submit review」と同じ)。
    /// </summary>
    public Task<GhReview> SubmitReviewAsync(int number, string commitId, string reviewEvent, string body, IReadOnlyList<PendingReviewComment> comments)
    {
        var payload = new Dictionary<string, object>
        {
            ["commit_id"] = commitId,
            ["event"] = reviewEvent,
            ["comments"] = comments.Select(c =>
            {
                var d = new Dictionary<string, object> { ["path"] = c.Path, ["line"] = c.Line, ["side"] = c.Side, ["body"] = c.Body };
                if (c.StartLine is { } s && s != c.Line) { d["start_line"] = s; d["start_side"] = c.StartSide ?? c.Side; }
                return d;
            }).ToList(),
        };
        if (body.Length > 0) payload["body"] = body;
        return SendAsync<GhReview>(HttpMethod.Post, $"{R}/pulls/{number}/reviews", payload);
    }

    /// <summary>行コメントのスレッドに返信する。</summary>
    public Task<GhReviewComment> ReplyReviewCommentAsync(int number, long commentId, string body) =>
        SendAsync<GhReviewComment>(HttpMethod.Post, $"{R}/pulls/{number}/comments/{commentId}/replies", new { body });

    public Task<GhReviewComment> EditReviewCommentAsync(long commentId, string body) =>
        SendAsync<GhReviewComment>(HttpMethod.Patch, $"{R}/pulls/comments/{commentId}", new { body });

    // ------------------------------------------------------------------ 通信

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body = null)
    {
        using var req = new HttpRequestMessage(method, _apiBase + path);
        if (body != null)
            req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        HttpResponseMessage res;
        try
        {
            res = await _http.SendAsync(req);
        }
        catch (HttpRequestException ex)
        {
            throw new GitHubException(L($"{Repo.Host} に接続できません。ネットワークやプロキシの設定を確認してください"), null, ex.Message);
        }
        catch (TaskCanceledException)
        {
            throw new GitHubException(L($"{Repo.Host} からの応答がありません (タイムアウト)"));
        }
        var text = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode) throw new GitHubException(Explain(res.StatusCode, text, res.Headers), res.StatusCode, text);
        if (string.IsNullOrWhiteSpace(text) && typeof(T) == typeof(object)) return default!;   // 204 No Content (削除など)
        return ReadJson(() => JsonSerializer.Deserialize<T>(text, Json), res.StatusCode, text);
    }

    /// <summary>
    /// 成功の応答の JSON を読む。JSON でなければ (プロキシやサインインのページの HTML、途中で切れて空など) GitHubException にする
    /// (呼び出し側は GitHubException だけを受けるので、JsonException のままだとアプリが落ちる)。
    /// </summary>
    internal static T ReadJson<T>(Func<T?> read, HttpStatusCode status, string text)
    {
        try { return read() ?? throw new GitHubException(L("GitHub の応答を読み取れませんでした"), status, text); }
        catch (JsonException) { throw new GitHubException(L("GitHub の応答を読み取れませんでした"), status, text); }
    }

    /// <summary>上限に当たったか (本文の文言、または残り回数のヘッダーが 0)。</summary>
    private static bool IsRateLimited(HttpStatusCode status, string apiMessage, HttpResponseHeaders? headers) =>
        (int)status == 429 ||
        apiMessage.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
        Header(headers, "x-ratelimit-remaining") == "0";

    private static string? Header(HttpResponseHeaders? headers, string name) =>
        headers != null && headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

    /// <summary>
    /// 上限に当たったときの説明。どの上限か (検索は 1 分に 30 回・API 全体は 1 時間に 5000 回・短時間の使いすぎ) と、
    /// あとどのくらいで使えるようになるか (retry-after または x-ratelimit-reset) を出す。
    /// </summary>
    public static string RateLimitMessage(string apiMessage, HttpResponseHeaders? headers, DateTimeOffset now)
    {
        TimeSpan? wait = null;
        if (int.TryParse(Header(headers, "retry-after"), out var sec)) wait = TimeSpan.FromSeconds(sec);
        else if (long.TryParse(Header(headers, "x-ratelimit-reset"), out var reset))
            wait = DateTimeOffset.FromUnixTimeSeconds(reset) - now;
        string when = wait is not { } w ? L("しばらく待ってから")
            : w.TotalSeconds < 60 ? L($"{Math.Max(1, (int)Math.Ceiling(w.TotalSeconds))} 秒ほど待ってから")
            : L($"{(int)Math.Ceiling(w.TotalMinutes)} 分ほど待ってから");
        if (apiMessage.Contains("secondary rate limit", StringComparison.OrdinalIgnoreCase))
            return L($"GitHub API を短い時間に多く使ったため、一時的に制限されています。{when}再度お試しください");
        if (Header(headers, "x-ratelimit-resource") == "search")
            return L($"GitHub の検索の利用回数の上限 (1 分あたり {Header(headers, "x-ratelimit-limit") ?? "30"} 回) に達しました。{when}再度お試しください");
        if (Header(headers, "x-ratelimit-limit") is { } limit)
            return L($"GitHub API の利用回数の上限 (1 時間あたり {limit} 回) に達しました。{when}再度お試しください");
        return L($"GitHub API の利用回数の上限に達しました。{when}再度お試しください");
    }

    /// <summary>API のエラーを日本語で説明する。</summary>
    private static string Explain(HttpStatusCode status, string body, HttpResponseHeaders? headers = null)
    {
        string apiMessage = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var m)) apiMessage = m.GetString() ?? "";
            if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array)
                foreach (var e in errs.EnumerateArray())
                {
                    // errors は { message } の配列のほか、文字列の配列のこともある (レビューの API など)
                    if (e.ValueKind == JsonValueKind.String) apiMessage += " / " + e.GetString();
                    else if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var em)) apiMessage += " / " + em.GetString();
                }
        }
        catch { }
        return (int)status switch
        {
            401 => L("GitHub の認証に失敗しました。ターミナルで gh auth login を実行してログインし直してください"),
            403 or 429 when IsRateLimited(status, apiMessage, headers) => RateLimitMessage(apiMessage, headers, DateTimeOffset.UtcNow),
            403 => L("この操作をする権限がありません (リポジトリへの書き込み権限、または組織の SSO の承認が必要な可能性があります)"),
            404 => L("リポジトリまたは項目が見つかりません (非公開リポジトリの場合は、権限のあるアカウントでログインしているか確認してください)"),
            422 when apiMessage.Contains("A pull request already exists", StringComparison.OrdinalIgnoreCase) => L("このブランチのプルリクエストはすでにあります"),
            422 when apiMessage.Contains("No commits between", StringComparison.OrdinalIgnoreCase) => L("比較するブランチの間にコミットがありません (プルリクエストにする変更がありません)"),
            422 when apiMessage.Contains("head", StringComparison.OrdinalIgnoreCase) && apiMessage.Contains("invalid", StringComparison.OrdinalIgnoreCase) => L("ブランチがリモートにありません。先にプッシュしてください"),
            422 when apiMessage.Contains("approve your own", StringComparison.OrdinalIgnoreCase) => L("自分のプルリクエストは承認できません (「コメント」として送信してください)"),
            422 when apiMessage.Contains("request changes on your own", StringComparison.OrdinalIgnoreCase) => L("自分のプルリクエストには変更を要求できません (「コメント」として送信してください)"),
            422 when apiMessage.Contains("pending review", StringComparison.OrdinalIgnoreCase) => L("GitHub のページに送信していないレビュー (下書き) が残っています。ブラウザでそのレビューを送信するか破棄してから、もう一度お試しください"),
            422 when apiMessage.Contains("could not be resolved", StringComparison.OrdinalIgnoreCase) || apiMessage.Contains("must be part of the diff", StringComparison.OrdinalIgnoreCase)
                => L("コメントした行が、現在の差分にありません (プルリクエストが更新された可能性があります)。変更ファイルを開き直してから、もう一度コメントしてください"),
            422 when apiMessage.Contains("Reference does not exist", StringComparison.OrdinalIgnoreCase) => L("ブランチはすでに削除されています"),
            422 => L("入力内容が受け付けられませんでした: ") + apiMessage,
            405 => L("マージできません: ") + ExplainMerge(apiMessage),
            409 => L("プルリクエストのブランチが更新されています (表示したあとに新しいコミットが追加されました)。読み直して内容を確認してから、もう一度マージしてください"),
            _ => L($"GitHub でエラーが発生しました ({(int)status}): {apiMessage}"),
        };
    }

    /// <summary>マージを拒否された理由 (405) を日本語に。</summary>
    private static string ExplainMerge(string m)
    {
        bool Has(string s) => m.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("approving review")) return L("必要な承認 (Approve) が足りません (ブランチの保護ルール)");
        if (Has("status check")) return L("必須の CI のチェックが成功していません (ブランチの保護ルール)");
        if (Has("Squash merges are not allowed")) return L("このリポジトリではスカッシュマージが許可されていません");
        if (Has("Rebase merges are not allowed")) return L("このリポジトリではリベースマージが許可されていません");
        if (Has("Merge commits are not allowed")) return L("このリポジトリではマージコミットが許可されていません");
        if (Has("draft")) return L("下書き (Draft) のプルリクエストはマージできません");
        if (Has("not mergeable")) return L("コンフリクトがあるか、ブランチの保護ルールを満たしていません");
        if (Has("Changes must be made through a pull request") || Has("protected branch")) return L("ブランチの保護ルールで許可されていません");
        return m;
    }

    // ------------------------------------------------------------------ 認証

    /// <summary>
    /// トークンを取得する (保存はしない)。
    /// 1) 環境変数 EDAMICHI_GITHUB_TOKEN (github.com と GH_HOST のホストだけ)  2) gh auth token  3) Git Credential Manager (git credential fill)
    /// </summary>
    public static async Task<(string? Token, string Source)> GetTokenAsync(string host, string repoRoot, string? user = null)
    {
        var env = Environment.GetEnvironmentVariable("EDAMICHI_GITHUB_TOKEN");
        if (!string.IsNullOrWhiteSpace(env) && UsesEnvToken(host)) return (env.Trim(), L("環境変数 EDAMICHI_GITHUB_TOKEN"));

        // リポジトリごとに決めたアカウント (gh にログイン済みのもの)
        if (!string.IsNullOrEmpty(user))
        {
            var ut = await RunGhAsync(CreateTokenStartInfo(host, user));
            if (ut != null && ut.Length > 0) return (ut, L($"GitHub CLI (gh) の {user}"));
        }

        var gh = await RunGhAsync(CreateTokenStartInfo(host));
        if (gh != null && gh.Length > 0) return (gh, "GitHub CLI (gh)");

        var input = Encoding.UTF8.GetBytes($"protocol=https\nhost={host}\n\n");
        var env2 = new Dictionary<string, string>(GitRunner.NonInteractiveEnv) { ["GIT_TERMINAL_PROMPT"] = "0" };
        foreach (var name in TokensToHide(host)) env2[name] = "";   // 資格情報のヘルパーが gh (gh auth git-credential) のこともある
        var r = await GitRunner.RunAsync(repoRoot, new[] { "credential", "fill" }, input, env: env2);
        if (r.Ok)
        {
            var pw = r.Stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("password=", StringComparison.Ordinal));
            if (pw != null && pw.Length > 9) return (pw[9..], "Git Credential Manager");
        }
        return (null, "");
    }

    /// <summary>環境変数のトークンを使ってよいホストか。どのホストのトークンかは書かれていないので、github.com と、ユーザーが GH_HOST で指定したものだけ。</summary>
    private static bool UsesEnvToken(string host) =>
        host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || host.Equals(Environment.GetEnvironmentVariable("GH_HOST"), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// host のトークンを聞くとき、gh に渡さない環境変数。gh は GH_ENTERPRISE_TOKEN などを、どの GitHub Enterprise のホストにも返す
    /// (渡さなければ、そのホストに保存したトークンだけを返す)。
    /// </summary>
    internal static string[] TokensToHide(string host) =>
        UsesEnvToken(host) || host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase)
            ? Array.Empty<string>() : new[] { "GH_TOKEN", "GITHUB_TOKEN", "GH_ENTERPRISE_TOKEN", "GITHUB_ENTERPRISE_TOKEN" };

    /// <summary>gh auth token の起動のしかた (user が null なら、そのホストで使用中のアカウント)。</summary>
    public static ProcessStartInfo CreateTokenStartInfo(string host, string? user = null)
    {
        var psi = new ProcessStartInfo(Git.GhCli.Exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "auth", "token", "--hostname", host }) psi.ArgumentList.Add(a);
        if (user != null) foreach (var a in new[] { "--user", user }) psi.ArgumentList.Add(a);
        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        foreach (var name in TokensToHide(host)) psi.Environment.Remove(name);
        return psi;
    }

    private static async Task<string?> RunGhAsync(ProcessStartInfo psi)
    {
        try
        {
            using var p = await Task.Run(() => Process.Start(psi)!).ConfigureAwait(false);   // 起動は UI のスレッドでしない
            var output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? output.Trim() : null;
        }
        catch
        {
            return null; // gh が入っていない
        }
    }
}
