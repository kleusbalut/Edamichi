using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// テスト用の偽 GitHub API (メモリ上のデータ・架空のリポジトリ sample-org/sample-app)。
/// 本物の GitHub には一切アクセスしない。自己テストと、アプリの画面確認 (--serve-mock) に使う。
/// </summary>
public sealed class MockGitHub
{
    private readonly HttpListener _listener = new();
    /// <summary>null でなければ、どの要求にも 200 でこの本文をそのまま返す (JSON でない応答のテスト用)。</summary>
    public string? RawReply { get; set; }
    /// <summary>true: 中身 (PR・Issue・コメント・通知・テンプレート) を英語にする (README.en.md のスクリーンショット用。--serve-mock 番号 --english)。</summary>
    public static bool English { get; set; }
    private static string E(string ja, string en) => English ? en : ja;

    private readonly string _base;
    private readonly List<JsonObject> _items = new();
    private readonly Dictionary<int, List<JsonObject>> _comments = new();
    private readonly Dictionary<int, JsonArray> _files = new();
    private readonly Dictionary<int, List<JsonObject>> _reviews = new();
    /// <summary>リポジトリのファイル (contents API 用。Issue テンプレート)。</summary>
    public Dictionary<string, string> RepoFiles { get; } = new()
    {
        [".github/ISSUE_TEMPLATE/bug_report.yml"] = E("""
            name: バグ報告
            description: 不具合を報告します。再現手順を書いてください
            title: "[Bug]: "
            labels: ["bug", "triage"]
            assignees:
              - you-dev
            body:
              - type: markdown
                attributes:
                  value: |
                    ご報告ありがとうございます。**再現手順**があると早く直せます。
              - type: input
                id: version
                attributes:
                  label: バージョン
                  description: 設定画面の下に表示されています
                  placeholder: 例) 1.4.2
                validations:
                  required: true
              - type: textarea
                id: steps
                attributes:
                  label: 再現手順
                  value: |
                    1.
                    2.
                validations:
                  required: true
              - type: dropdown
                id: os
                attributes:
                  label: OS
                  options:
                    - Windows 11
                    - Windows 10
                    - macOS
                  default: 0
              - type: textarea
                id: logs
                attributes:
                  label: ログ
                  description: エラーの出力があれば貼り付けてください
                  render: shell
              - type: checkboxes
                id: terms
                attributes:
                  label: 確認事項
                  options:
                    - label: 同じ内容の Issue がないか検索しました
                      required: true
                    - label: 最新版でも起きることを確認しました
            """, """
            name: Bug report
            description: Report a problem. Please include steps to reproduce
            title: "[Bug]: "
            labels: ["bug", "triage"]
            assignees:
              - you-dev
            body:
              - type: markdown
                attributes:
                  value: |
                    Thanks for the report. **Steps to reproduce** help us fix it faster.
              - type: input
                id: version
                attributes:
                  label: Version
                  description: Shown at the bottom of the Settings screen
                  placeholder: e.g. 1.4.2
                validations:
                  required: true
              - type: textarea
                id: steps
                attributes:
                  label: Steps to reproduce
                  value: |
                    1.
                    2.
                validations:
                  required: true
              - type: dropdown
                id: os
                attributes:
                  label: OS
                  options:
                    - Windows 11
                    - Windows 10
                    - macOS
                  default: 0
              - type: textarea
                id: logs
                attributes:
                  label: Logs
                  description: Paste any error output
                  render: shell
              - type: checkboxes
                id: terms
                attributes:
                  label: Checks
                  options:
                    - label: I searched for existing issues about this
                      required: true
                    - label: I confirmed it also happens in the latest version
            """),
        [".github/ISSUE_TEMPLATE/feature_request.md"] = E("""
            ---
            name: 機能の要望
            about: 新しい機能や改善の提案
            title: "[要望] "
            labels: enhancement
            assignees: ''
            ---

            ## 困っていること

            ## 提案

            ## 代わりの方法
            """, """
            ---
            name: Feature request
            about: Suggest a new feature or improvement
            title: "[Request] "
            labels: enhancement
            assignees: ''
            ---

            ## Problem

            ## Proposal

            ## Alternatives
            """),
        [".github/ISSUE_TEMPLATE/config.yml"] = E("""
            blank_issues_enabled: true
            contact_links:
              - name: 使い方の質問 (Discussions)
                url: https://github.com/sample-org/sample-app/discussions
                about: 使い方の質問はこちらへ。Issue はバグと要望のみです
            """, """
            blank_issues_enabled: true
            contact_links:
              - name: Usage questions (Discussions)
                url: https://github.com/sample-org/sample-app/discussions
                about: Ask usage questions here. Issues are for bugs and requests only
            """),
    };
    private readonly Dictionary<int, List<JsonObject>> _reviewComments = new();
    private long _reviewId = 5000;
    private long _commentId = 9000;
    private int _next = 13;

    public const string Owner = "sample-org", Name = "sample-app", Me = "you-dev";
    public List<string> RequestLog { get; } = new();
    /// <summary>最後の一覧取得の並び順の指定 (テスト用)。</summary>
    public string LastListQuery { get; private set; } = "";
    /// <summary>.gitignore のテンプレート (本物の github/gitignore の一部を短くしたもの)。</summary>
    public Dictionary<string, string> GitignoreTemplates { get; } = new()
    {
        ["VisualStudio"] = "## Ignore Visual Studio temporary files, build results, and\n## files generated by popular Visual Studio add-ons.\n\n[Bb]in/\n[Oo]bj/\n.vs/\n*.user\n",
        ["Node"] = "# Logs\nlogs\n*.log\n\n# Dependency directories\nnode_modules/\n",
        ["Python"] = "# Byte-compiled / optimized / DLL files\n__pycache__/\n*.py[cod]\n\n.venv\n",
        ["Go"] = "# Binaries for programs and plugins\n*.exe\n*.dll\n",
        ["Unity"] = "/[Ll]ibrary/\n/[Tt]emp/\n",
        ["Global/Windows"] = "# Windows thumbnail cache files\nThumbs.db\nehthumbs.db\n\n# Folder config file\n[Dd]esktop.ini\n",
        ["Global/VisualStudioCode"] = ".vscode/*\n!.vscode/settings.json\n",
    };
    /// <summary>最後のマージ (テスト用): 番号・方法・タイトル。</summary>
    public (int Number, string Method, string? Title)? LastMerge { get; private set; }
    public List<string> DeletedBranches { get; } = new();
    /// <summary>フォーク元 (sample-app はこの所有者のリポジトリのフォーク)。</summary>
    public const string ParentOwner = "upstream-org";
    /// <summary>フォークの同期: フォークにしかないコミット・フォーク元にしかないコミットの数、コンフリクトするか、同期したブランチ。</summary>
    public int ForkAhead { get; set; }
    public int ForkBehind { get; set; } = 3;
    public bool ForkConflict { get; set; }
    public List<string> SyncedBranches { get; } = new();
    public string LastCompare { get; private set; } = "";
    /// <summary>最後の検索の q (テスト用)。</summary>
    public string LastSearch { get; private set; } = "";
    /// <summary>REST の検索 (/search/issues) の回数。GitHub では 1 分に 30 回までなので、件数のバッジでは使わない。</summary>
    public int SearchCalls { get; private set; }
    public int GraphQlCalls { get; private set; }

    /// <summary>GitHub の検索 (is:pr / is:issue・state:・author:・label:・assignee:@me・review-requested:@me・本文の語)。</summary>
    private List<JsonObject> Search(string text, string sort, string order)
    {
        var q = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool? pr = q.Contains("is:pr") ? true : q.Contains("is:issue") ? false : null;
        var st = q.FirstOrDefault(t => t.StartsWith("state:", StringComparison.Ordinal))?[6..];
        var label = q.FirstOrDefault(t => t.StartsWith("label:", StringComparison.Ordinal))?[6..];
        var author = q.FirstOrDefault(t => t.StartsWith("author:", StringComparison.Ordinal) && t != "author:@me")?[7..];
        var words = q.Where(t => !t.Contains(':')).ToList();   // タイトル・本文が対象 (GitHub はコメントも)
        bool Has(JsonObject i, string field) => i[field] is JsonArray a && a.Any(u => (string?)u?["login"] == Me);
        var key = sort == "created" ? "created_at" : "updated_at";
        var filtered = _items.Where(i =>
            (pr == null || i.ContainsKey("head") == pr) &&
            (st == null || (string)i["state"]! == st) &&
            (!q.Contains("author:@me") || (string?)i["user"]?["login"] == Me) &&
            (author == null || (string?)i["user"]?["login"] == author) &&
            (label == null || (i["labels"] as JsonArray)!.Any(l => (string?)l?["name"] == label)) &&
            (!q.Contains("assignee:@me") || Has(i, "assignees")) &&
            (!q.Contains("review-requested:@me") || Has(i, "requested_reviewers")) &&
            words.All(w => ((string?)i["title"] ?? "").Contains(w, StringComparison.OrdinalIgnoreCase) ||
                           ((string?)i["body"] ?? "").Contains(w, StringComparison.OrdinalIgnoreCase)));
        return (order == "asc" ? filtered.OrderBy(i => (string)i[key]!) : filtered.OrderByDescending(i => (string)i[key]!)).ToList();
    }

    /// <summary>テスト用: プルリクエストを、フォークから出したものにする。</summary>
    public void MakeFork(int number) =>
        _items.First(i => (int)i["number"]! == number)["head"]!["repo"]!["full_name"] = $"hanako/{Name}";

    /// <summary>API の URL (http://localhost:ポート)。</summary>
    public string Url => _base;

    /// <summary>空いているポートで始める。使用中なら別の番号にする (止めた直後の番号は、macOS ではしばらく使えないことがある)。</summary>
    public static MockGitHub StartNew(int? firstPort = null)
    {
        for (int i = 0; ; i++)
        {
            // OS が接続に自動で割り当てる範囲 (Linux は 32768 から) を避ける
            var server = new MockGitHub(i == 0 && firstPort is { } p ? p : Random.Shared.Next(20000, 30000));
            try { server.Start(); return server; }
            catch (Exception ex) when (i < 20 && ex is (HttpListenerException or System.Net.Sockets.SocketException)) { }
        }
    }

    public MockGitHub(int port)
    {
        _base = $"http://localhost:{port}";
        _listener.Prefixes.Add(_base + "/");
        Seed();
        SeedNotifications();
    }

    // ------------------------------------------------------------------ 通知 (Notifications API)

    /// <summary>アカウントごとの通知 (トークン "test-ユーザー名" でアカウントを見分ける。それ以外は you-dev)。</summary>
    private readonly Dictionary<string, List<JsonObject>> _notifs = new();
    private readonly Dictionary<long, JsonObject> _notifComments = new();
    private readonly Dictionary<string, DateTime> _notifModified = new();
    private long _notifCommentId = 70000;
    /// <summary>304 (変化なし) を返した回数 (テスト用)。</summary>
    public int NotifNotModified { get; private set; }

    private JsonObject Notif(string id, bool unread, string reason, double hoursAgo, string repoFull, int n, bool pull, string title,
        string commentUser, string commentBody, string type = "")
    {
        var cid = ++_notifCommentId;
        _notifComments[cid] = new JsonObject
        {
            ["id"] = cid, ["user"] = new JsonObject { ["login"] = commentUser }, ["body"] = commentBody,
            ["created_at"] = Ago(hoursAgo), ["html_url"] = $"https://github.com/{repoFull}/issues/{n}#issuecomment-{cid}",
        };
        return new JsonObject
        {
            ["id"] = id, ["unread"] = unread, ["reason"] = reason, ["updated_at"] = Ago(hoursAgo), ["last_read_at"] = unread ? null : Ago(hoursAgo - 0.1),
            ["subject"] = new JsonObject
            {
                ["title"] = title, ["type"] = type.Length > 0 ? type : pull ? "PullRequest" : "Issue",
                ["url"] = $"{_base}/repos/{repoFull}/{(pull ? "pulls" : "issues")}/{n}",
                ["latest_comment_url"] = $"{_base}/repos/{repoFull}/issues/comments/{cid}",
            },
            ["repository"] = new JsonObject { ["full_name"] = repoFull, ["html_url"] = $"https://github.com/{repoFull}" },
            ["url"] = $"{_base}/notifications/threads/{id}",
        };
    }

    private void SeedNotifications()
    {
        var app = $"{Owner}/{Name}";
        _notifs[Me] = new()
        {
            Notif("3001", true, "mention", 0.2, app, 12, true, E("ログイン画面にバリデーションを追加", "Add validation to the login screen"), "hanako",
                E("@you-dev 送信前チェックの件、メールアドレスが空のときのメッセージもこの PR で直しますか？", "@you-dev About the pre-submit check — will this PR also fix the message for an empty email address?")),
            Notif("3002", true, "author", 1.3, app, 7, false, E("CSV エクスポートの文字コードを選べるようにする", "Allow choosing the encoding for CSV export"), "taro",
                E("Shift_JIS と UTF-8 (BOM 付き) の 2 つを選べれば十分そうです。", "Choosing between Shift_JIS and UTF-8 (with BOM) should be enough.")),
            Notif("3003", true, "comment", 3.5, app, 10, false, E("パスワードに記号を含めるとログインできない", "Can't log in when the password contains symbols"), "hanako",
                E("再現しました。`#` だけでなく `&` でも起きます。", "Reproduced. It happens with `&` too, not just `#`.")),
            Notif("3004", true, "review_requested", 6, "sample-org/sample-api", 31, true, E("API のレート制限の値を見直す", "Review the API rate limit values"), "jiro",
                E("設定値をまとめて見直しました。レビューをお願いします。", "I reviewed all the settings together. Please take a look.")),
            Notif("3008", true, "mention", 7, app, 3, false, E("リリースの進め方について", "How we run releases"), "taro", E("@you-dev 意見をください", "@you-dev I'd like your opinion"), type: "Discussion"),
            Notif("3005", false, "author", 20, app, 9, true, E("設定画面のレイアウト調整 (WIP)", "Adjust the settings screen layout (WIP)"), "jiro",
                E("スクリーンショットを見ました。余白はこれで良さそうです 👍", "Saw the screenshots. The spacing looks good now 👍")),
            Notif("3007", false, "comment", 26, app, 11, true, E("README にセットアップ手順を追記", "Add setup steps to README"), "taro", E("マージしました。ありがとうございます！", "Merged. Thank you!")),
            Notif("3006", false, "mention", 50, "sample-org/docs", 5, false, E("社内向けのセットアップ手順を更新する", "Update the internal setup guide"), "taro",
                E("@you-dev Windows の手順の確認をお願いできますか", "@you-dev Could you check the Windows steps?")),
        };
        _notifs["you-work"] = new()
        {
            Notif("4001", true, "review_requested", 0.8, "sample-org/infra", 4, true, E("CI のキャッシュを有効にする", "Enable caching in CI"), "yamada",
                E("ビルド時間が半分になりました。確認お願いします。", "Build time is cut in half. Please check.")),
            Notif("4002", false, "mention", 30, "sample-org/infra", 2, false, E("ステージング環境の証明書の更新", "Renew the staging certificate"), "yamada", E("@you-work 期限は来月末です", "@you-work It expires at the end of next month")),
        };
        foreach (var k in _notifs.Keys) _notifModified[k] = DateTime.UtcNow.AddMinutes(-5);
    }

    /// <summary>テスト用: 通知のスレッドに新しい返信が来た (未読・更新時刻が今になる)。</summary>
    public void BumpNotification(string user, string id, string commentUser, string body)
    {
        lock (_notifs)
        {
            var t = _notifs[user].First(x => (string)x["id"]! == id);
            var cid = ++_notifCommentId;
            _notifComments[cid] = new JsonObject { ["id"] = cid, ["user"] = new JsonObject { ["login"] = commentUser }, ["body"] = body };
            var url = (string)t["subject"]!["latest_comment_url"]!;
            t["subject"]!["latest_comment_url"] = url[..(url.LastIndexOf('/') + 1)] + cid;
            t["unread"] = true;
            t["updated_at"] = Ago(0);
            _notifModified[user] = DateTime.UtcNow.AddSeconds(1);
        }
    }

    public bool IsNotificationUnread(string user, string id) => (bool)_notifs[user].First(x => (string)x["id"]! == id)["unread"]!;

    private bool HandleNotifications(HttpListenerContext ctx, string method, string path, System.Collections.Specialized.NameValueCollection query, string auth)
    {
        var token = auth.Trim().StartsWith("Bearer ", StringComparison.Ordinal) ? auth.Trim()[7..] : auth;
        Match m;
        if ((m = Regex.Match(path, @"^/repos/[^/]+/[^/]+/issues/comments/(\d+)$")).Success && method == "GET"
            && _notifComments.TryGetValue(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), out var nc))
        {
            Reply(ctx, 200, nc.DeepClone());
            return true;
        }
        if (!path.StartsWith("/notifications", StringComparison.Ordinal)) return false;
        if (token == "test-expired") { Reply(ctx, 401, new JsonObject { ["message"] = "Bad credentials" }); return true; }
        var user = token.StartsWith("test-", StringComparison.Ordinal) && _notifs.ContainsKey(token[5..]) ? token[5..] : Me;
        lock (_notifs)
        {
            var list = _notifs.TryGetValue(user, out var l) ? l : _notifs[user] = new();
            var lastMod = _notifModified.TryGetValue(user, out var lm) ? lm : DateTime.UtcNow;
            if (method == "GET" && path == "/notifications")
            {
                var lmText = lastMod.ToString("R");
                ctx.Response.AddHeader("X-Poll-Interval", "60");
                if (ctx.Request.Headers["If-Modified-Since"] == lmText)
                {
                    NotifNotModified++;
                    ctx.Response.StatusCode = 304;
                    ctx.Response.OutputStream.Close();
                    return true;
                }
                ctx.Response.AddHeader("Last-Modified", lmText);
                bool all = query["all"] == "true";
                var items = list.Where(x => all || (bool)x["unread"]!).OrderByDescending(x => (string)x["updated_at"]!);
                Reply(ctx, 200, new JsonArray(items.Select(x => (JsonNode)x.DeepClone()).ToArray()));
                return true;
            }
            if ((m = Regex.Match(path, @"^/notifications/threads/([^/]+)$")).Success && method == "PATCH")
            {
                var t = list.FirstOrDefault(x => (string)x["id"]! == m.Groups[1].Value);
                if (t == null) { Reply(ctx, 404, new JsonObject { ["message"] = "Not Found" }); return true; }
                t["unread"] = false;
                t["last_read_at"] = Ago(0);
                _notifModified[user] = DateTime.UtcNow.AddSeconds(1);
                ctx.Response.StatusCode = 205;
                ctx.Response.OutputStream.Close();
                return true;
            }
            if (path == "/notifications" && method == "PUT")
            {
                foreach (var t in list) { t["unread"] = false; t["last_read_at"] = Ago(0); }
                _notifModified[user] = DateTime.UtcNow.AddSeconds(1);
                ctx.Response.StatusCode = 205;
                ctx.Response.OutputStream.Close();
                return true;
            }
        }
        return false;
    }

    public void Start()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _listener.GetContextAsync(); } catch { break; }
                try { Handle(ctx); } catch (Exception ex) { Reply(ctx, 500, new JsonObject { ["message"] = ex.Message }); }
            }
        });
    }

    public void Stop() { try { _listener.Stop(); } catch { } }

    // ------------------------------------------------------------------ データ

    private static string Ago(double hours) => DateTimeOffset.UtcNow.AddHours(-hours).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>GitHub の既定のラベルと同じ色。</summary>
    private static string LabelColor(string name) => name switch
    {
        "bug" => "d73a4a",
        "enhancement" => "a2eeef",
        "question" => "d876e3",
        "triage" => "fbca04",
        "docs" or "documentation" => "0075ca",
        _ => "0e8a16",
    };

    /// <summary>出来事 (Timeline API)。会話にコメントと一緒に並ぶ。</summary>
    private readonly Dictionary<int, List<JsonObject>> _events = new();

    private static JsonObject Ev(string ev, string actor, double hoursAgo, Action<JsonObject>? more = null)
    {
        var o = new JsonObject { ["event"] = ev, ["actor"] = new JsonObject { ["login"] = actor }, ["created_at"] = Ago(hoursAgo) };
        more?.Invoke(o);
        return o;
    }

    private static JsonObject Committed(string sha, string message, string author, double hoursAgo) => new()
    {
        ["event"] = "committed", ["sha"] = sha, ["message"] = message,
        ["author"] = new JsonObject { ["name"] = author, ["date"] = Ago(hoursAgo) },
    };

    private void SeedEvents()
    {
        // #12 (プルリクエスト): コミット 2 件 → ラベル → レビューの依頼 → #10 から言及
        _events[12] = new()
        {
            Committed("a1b2c3d4e5f6", E("メールアドレスの形式チェックを追加", "Validate the email address format"), "hanako", 31.5),
            Committed("b2c3d4e5f6a7", E("未入力のときのエラーメッセージを表示", "Show an error message for empty fields"), "hanako", 31.2),
            Ev("labeled", "hanako", 31, o => o["label"] = new JsonObject { ["name"] = "enhancement", ["color"] = LabelColor("enhancement") }),
            Ev("review_requested", "hanako", 30.8, o => o["requested_reviewer"] = new JsonObject { ["login"] = Me }),
            Ev("cross-referenced", "taro", 6, o => o["source"] = new JsonObject
            {
                ["type"] = "issue",
                ["issue"] = new JsonObject
                {
                    ["number"] = 10, ["title"] = E("パスワードに記号を含めるとログインできない", "Can't log in when the password contains symbols"),
                    ["html_url"] = $"https://github.com/{Owner}/{Name}/issues/10", ["state"] = "open",
                    ["repository"] = new JsonObject { ["full_name"] = $"{Owner}/{Name}" },
                },
            }),
        };
        // #10 (Issue): ラベル → 担当 → #12 から言及
        _events[10] = new()
        {
            Ev("labeled", "hanako", 34.5, o => o["label"] = new JsonObject { ["name"] = "bug", ["color"] = LabelColor("bug") }),
            Ev("assigned", "hanako", 34, o => o["assignee"] = new JsonObject { ["login"] = Me }),
            Ev("cross-referenced", "hanako", 31, o => o["source"] = new JsonObject
            {
                ["type"] = "issue",
                ["issue"] = new JsonObject
                {
                    ["number"] = 12, ["title"] = E("ログイン画面にバリデーションを追加", "Add validation to the login screen"),
                    ["html_url"] = $"https://github.com/{Owner}/{Name}/pull/12", ["state"] = "open", ["pull_request"] = new JsonObject(),
                    ["repository"] = new JsonObject { ["full_name"] = $"{Owner}/{Name}" },
                },
            }),
        };
    }

    private JsonObject Item(int n, string title, string user, string state, double updatedHoursAgo, string body, string[] labels,
        bool pull = false, string? head = null, string? @base = null, bool draft = false, bool merged = false, int comments = 0)
    {
        var o = new JsonObject
        {
            ["id"] = 100000 + n, ["number"] = n, ["title"] = title, ["body"] = body, ["state"] = state,
            ["user"] = new JsonObject { ["login"] = user },
            ["labels"] = new JsonArray(labels.Select(l => (JsonNode)new JsonObject { ["name"] = l, ["color"] = LabelColor(l) }).ToArray()),
            ["assignees"] = new JsonArray(),
            ["comments"] = comments,
            ["created_at"] = Ago(updatedHoursAgo + 30), ["updated_at"] = Ago(updatedHoursAgo),
            ["closed_at"] = state == "closed" ? Ago(updatedHoursAgo) : null,
            ["html_url"] = $"https://github.com/{Owner}/{Name}/{(pull ? "pull" : "issues")}/{n}",
        };
        if (pull)
        {
            o["draft"] = draft;
            o["merged_at"] = merged ? Ago(updatedHoursAgo) : null;
            o["head"] = new JsonObject { ["ref"] = head, ["sha"] = $"head{n:000}", ["repo"] = new JsonObject { ["full_name"] = $"{Owner}/{Name}" } };
            o["base"] = new JsonObject { ["ref"] = @base, ["sha"] = "5e6f7a8b", ["repo"] = new JsonObject { ["full_name"] = $"{Owner}/{Name}" } };
            o["additions"] = 42; o["deletions"] = 7; o["changed_files"] = 2; o["commits"] = 3;
            o["mergeable"] = state == "open" ? true : null;
            o["mergeable_state"] = state != "open" ? "unknown" : draft ? "draft" : "clean";
            o["pull_request"] = new JsonObject { ["url"] = "x" };
            o["requested_reviewers"] = new JsonArray();
        }
        return o;
    }

    private void Seed()
    {
        SeedEvents();
        _items.Add(Item(12, E("ログイン画面にバリデーションを追加", "Add validation to the login screen"), "hanako", "open", 2,
            E("## 変更内容\n- メールアドレスの形式チェックを追加\n- 未入力時のエラーメッセージを表示 (#10 の対応の一部)\n\n", "## Changes\n- Validate the email address format\n- Show an error message for empty fields (part of #10)\n\n") +
            E("## 確認方法\n1. ログイン画面を開く\n2. 空のまま送信してエラーが出ることを確認\n\n", "## How to test\n1. Open the login screen\n2. Submit it empty and check that an error appears\n\n") +
            E("| 入力 | 期待する表示 |\n| --- | --- |\n| 空 | `パスワードを入力してください` |\n| a@b | ログインできる |\n\n", "| Input | Expected |\n| --- | --- |\n| empty | `Please enter your password` |\n| a@b | can log in |\n\n") +
            "```csharp\npublic bool CanSubmit => IsValidEmail(Email) && Password.Length > 0;\n```\n\n" +
            E("### チェックリスト\n- [x] 単体テストを追加\n- [ ] 画面のスクリーンショットを添付\n\n@taro レビューお願いします。", "### Checklist\n- [x] Add unit tests\n- [ ] Attach a screenshot\n\n@taro please review."),
            new[] { "enhancement" }, pull: true, head: "feature/login-validation", @base: "main", comments: 2));
        _items.Add(Item(11, E("README にセットアップ手順を追記", "Add setup steps to README"), "taro", "closed", 26, E("セットアップ手順を追記しました。", "Added the setup steps."), new[] { "docs" },
            pull: true, head: "docs/setup", @base: "main", merged: true));
        _items.Add(Item(9, E("設定画面のレイアウト調整 (WIP)", "Adjust the settings screen layout (WIP)"), "you-dev", "open", 50, E("まだ作業中です。", "Still in progress."), Array.Empty<string>(),
            pull: true, head: "feature/settings-layout", @base: "main", draft: true));
        _items.Add(Item(10, E("パスワードに記号を含めるとログインできない", "Can't log in when the password contains symbols"), "hanako", "open", 5,
            E("### 再現手順\n1. パスワードに `#` を含むアカウントでログイン\n2. 「認証に失敗しました」と表示される\n\n### 期待する動作\nログインできること", "### Steps to reproduce\n1. Log in with an account whose password contains `#`\n2. \"Authentication failed\" is shown\n\n### Expected behavior\nYou can log in"),
            new[] { "bug" }, comments: 1));
        _items.Add(Item(8, E("ダークテーマのコントラストを改善したい", "Improve dark theme contrast"), "taro", "closed", 80, E("一部の文字が読みにくいです。", "Some text is hard to read."), new[] { "enhancement" }));
        _items.Add(Item(7, E("CSV エクスポートの文字コードを選べるようにする", "Allow choosing the encoding for CSV export"), "you-dev", "open", 120, E("Shift_JIS で出力したいという要望があります。", "We've had requests to export as Shift_JIS."), new[] { "enhancement", "question" }));

        _items.First(i => (int)i["number"]! == 12)["requested_reviewers"] = new JsonArray(new JsonObject { ["login"] = Me });
        _items.First(i => (int)i["number"]! == 12)["mergeable_state"] = "unstable";   // CI のチェックが 1 件失敗している

        // 古い Issue をたくさん (一覧のスクロールでの続きの読み込み・検索の確認用)。番号は 100 から、#7 より古い
        string[] areas = { E("ログイン", "Login"), E("CSV 出力", "CSV export"), E("設定画面", "Settings screen"), E("通知", "Notifications"), E("印刷", "Printing"), E("検索", "Search"), E("ヘルプ", "Help"), E("インストーラー", "Installer") };
        string[] kinds = { E("で文字化けする", " shows garbled text"), E("が遅い", " is slow"), E("の表示が崩れる", " layout is broken"), E("にショートカットがほしい", " needs a shortcut"), E("でエラーになる", " shows an error") };
        for (int k = 0; k < 120; k++)
        {
            int n = 100 + k;
            var it = Item(n, $"{areas[k % areas.Length]}{kinds[k % kinds.Length]} ({n})", k % 3 == 0 ? "jiro" : "taro",
                k % 4 == 3 ? "closed" : "open", 150 + (119 - k) * 6,
                k == 37 ? E("Windows のロケールが英語のときだけ発生します。古い帳票レイアウトが原因です。", "Only happens when the Windows locale is English. Caused by the old report layout.") : E("以前から報告されている件です。", "This has been reported before."),
                new[] { k % 2 == 0 ? "bug" : "enhancement" });
            it["created_at"] = Ago(150 + (119 - k) * 6 + 30);
            _items.Add(it);
        }
        _items.First(i => (int)i["number"]! == 10)["assignees"] = new JsonArray(new JsonObject { ["login"] = Me });

        _comments[12] = new()
        {
            Comment(12, "taro", 1.5, E("未入力チェックは送信前にも必要だと思います。", "I think the empty check is needed before submitting too.")),
            Comment(12, Me, 1, E("送信前のチェックも追加しました。確認お願いします。\n\n- [x] 送信前チェック\n- [x] **エラーメッセージ**の文言を統一", "I added the pre-submit check as well. Please take a look.\n\n- [x] Pre-submit check\n- [x] Consistent **error message** wording")),
        };
        _comments[10] = new() { Comment(10, "taro", 4, E("URL エンコードの漏れが原因のようです。", "Looks like a missing URL encoding.")) };

        _files[12] = new JsonArray(
            new JsonObject
            {
                ["filename"] = "src/Login/LoginForm.cs", ["status"] = "modified", ["additions"] = 30, ["deletions"] = 6,
                ["patch"] = "@@ -10,9 +10,15 @@ public class LoginForm\n     public string Email { get; set; } = \"\";\n     public string Password { get; set; } = \"\";\n \n-    public bool CanSubmit => true;\n+    public bool CanSubmit => IsValidEmail(Email) && Password.Length > 0;\n+\n+    private static bool IsValidEmail(string s) =>\n+        System.Text.RegularExpressions.Regex.IsMatch(s, @\"^[^@\\s]+@[^@\\s]+$\");\n \n     public void Submit()\n     {\n",
            },
            new JsonObject
            {
                ["filename"] = "src/Login/Messages.ja.json", ["status"] = "added", ["additions"] = 12, ["deletions"] = 0,
                ["patch"] = E("@@ -0,0 +1,4 @@\n+{\n+  \"email.invalid\": \"メールアドレスの形式が正しくありません\",\n+  \"password.empty\": \"パスワードを入力してください\"\n+}\n", "@@ -0,0 +1,4 @@\n+{\n+  \"email.invalid\": \"The email address is not valid\",\n+  \"password.empty\": \"Please enter your password\"\n+}\n"),
            });

        // PR #12 のレビュー: taro が変更を要求 (行コメント + 作成者の返信)、jiro が承認
        var r1 = Review(12, "taro", "CHANGES_REQUESTED", 1.2, E("入力チェックの方向性は良いと思います。1 点だけ確認させてください。", "The direction of the input checks looks good. Just one thing to confirm."));
        var root = ReviewComment(12, (long)r1["id"]!, "taro", 1.2, "src/Login/LoginForm.cs", 16, "RIGHT",
            E("この正規表現だと `a@b` のようなアドレスも通ります。ドメインに `.` を必須にしませんか？", "This regex also accepts addresses like `a@b`. Shall we require a `.` in the domain?"));
        ReviewComment(12, (long)Review(12, "hanako", "COMMENTED", 1.1, "")["id"]!, "hanako", 1.1, "src/Login/LoginForm.cs", 16, "RIGHT",
            E("社内アカウントに `user@host` 形式があるため、意図的にゆるくしています。", "Internal accounts use the `user@host` form, so it is loose on purpose."), inReplyTo: (long)root["id"]!);
        Review(12, "jiro", "APPROVED", 0.8, E("LGTM 👍 テストも確認しました。", "LGTM 👍 Checked the tests too."));
    }

    private JsonObject Review(int n, string user, string state, double hoursAgo, string body)
    {
        var r = new JsonObject
        {
            ["id"] = ++_reviewId, ["user"] = new JsonObject { ["login"] = user }, ["body"] = body, ["state"] = state,
            ["submitted_at"] = Ago(hoursAgo), ["commit_id"] = $"head{n:000}",
            ["html_url"] = $"https://github.com/{Owner}/{Name}/pull/{n}#pullrequestreview-{_reviewId}",
        };
        (_reviews.TryGetValue(n, out var l) ? l : _reviews[n] = new()).Add(r);
        return r;
    }

    private JsonObject ReviewComment(int n, long reviewId, string user, double hoursAgo, string path, int line, string side, string body,
        long? inReplyTo = null, int? startLine = null)
    {
        // 差分の抜粋 (diff_hunk): 該当ファイルの patch の先頭からコメント行まで
        var patch = (string?)_files.GetValueOrDefault(n)?.FirstOrDefault(f => (string?)f?["filename"] == path)?["patch"] ?? "";
        var c = new JsonObject
        {
            ["id"] = ++_commentId, ["pull_request_review_id"] = reviewId, ["in_reply_to_id"] = inReplyTo,
            ["user"] = new JsonObject { ["login"] = user }, ["body"] = body, ["path"] = path,
            ["line"] = line, ["original_line"] = line, ["start_line"] = startLine, ["side"] = side,
            ["diff_hunk"] = DiffHunkUpTo(patch, line, side),
            ["created_at"] = Ago(hoursAgo), ["updated_at"] = Ago(hoursAgo),
            ["html_url"] = $"https://github.com/{Owner}/{Name}/pull/{n}#discussion_r{_commentId}",
        };
        (_reviewComments.TryGetValue(n, out var l) ? l : _reviewComments[n] = new()).Add(c);
        return c;
    }

    /// <summary>patch のうち、指定行までの部分 (GitHub の diff_hunk と同じ形)。行が差分にない場合は null。</summary>
    private static string? DiffHunkUpTo(string patch, int line, string side)
    {
        var lines = patch.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        int oldNo = 0, newNo = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            var h = Regex.Match(l, @"^@@ -(\d+)(?:,\d+)? \+(\d+)");
            if (h.Success) { oldNo = int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture); newNo = int.Parse(h.Groups[2].Value, CultureInfo.InvariantCulture); continue; }
            bool hit = l.StartsWith('-') ? side == "LEFT" && oldNo == line
                     : l.StartsWith('+') ? side == "RIGHT" && newNo == line
                     : side == "LEFT" ? oldNo == line : newNo == line;
            if (hit) return string.Join("\n", lines.Take(i + 1));
            if (!l.StartsWith('+')) oldNo++;
            if (!l.StartsWith('-')) newNo++;
        }
        return null;
    }

    private JsonObject Comment(int n, string user, double hoursAgo, string body) => new()
    {
        ["id"] = ++_commentId, ["user"] = new JsonObject { ["login"] = user }, ["body"] = body,
        ["created_at"] = Ago(hoursAgo), ["updated_at"] = Ago(hoursAgo),
        ["html_url"] = $"https://github.com/{Owner}/{Name}/issues/{n}#issuecomment-{_commentId}",
    };

    /// <summary>per_page / page (GitHub と同じく page は 1 から)。</summary>
    private static (int Skip, int Take) Paging(System.Collections.Specialized.NameValueCollection query)
    {
        int per = int.TryParse(query["per_page"], out var pp) ? Math.Clamp(pp, 1, 100) : 30;
        int page = int.TryParse(query["page"], out var pg) ? Math.Max(1, pg) : 1;
        return ((page - 1) * per, per);
    }

    // ------------------------------------------------------------------ API

    private void Handle(HttpListenerContext ctx)
    {
        var method = ctx.Request.HttpMethod;
        var path = ctx.Request.Url!.AbsolutePath;
        var query = ctx.Request.QueryString;
        RequestLog.Add($"{method} {path}");
        if (RawReply is { } raw)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.OutputStream.Write(Encoding.UTF8.GetBytes(raw));
            ctx.Response.OutputStream.Close();
            return;
        }
        // .gitignore のテンプレート (GitHub API の /gitignore/templates と github/gitignore のファイル)。認証なしで使える
        if (method == "GET" && path == "/gitignore/templates")
        {
            Reply(ctx, 200, new JsonArray(GitignoreTemplates.Keys.Where(k => !k.Contains('/')).OrderBy(k => k).Select(k => (JsonNode)k).ToArray()));
            return;
        }
        if (method == "GET" && path.StartsWith("/gitignore/raw/", StringComparison.Ordinal) && path.EndsWith(".gitignore", StringComparison.Ordinal))
        {
            var name = Uri.UnescapeDataString(path["/gitignore/raw/".Length..^".gitignore".Length]);
            if (!GitignoreTemplates.TryGetValue(name, out var t)) { Reply(ctx, 404, new JsonObject { ["message"] = "Not Found" }); return; }
            var bytes = Encoding.UTF8.GetBytes(t);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.OutputStream.Write(bytes);
            ctx.Response.OutputStream.Close();
            return;
        }
        var auth = ctx.Request.Headers["Authorization"];
        if (string.IsNullOrWhiteSpace(auth) || auth.Trim() == "Bearer") { Reply(ctx, 401, new JsonObject { ["message"] = "Requires authentication" }); return; }

        JsonObject? body = null;
        if (ctx.Request.HasEntityBody)
        {
            using var r = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            body = JsonNode.Parse(r.ReadToEnd()) as JsonObject;
        }
        var repo = $"/repos/{Owner}/{Name}";
        Match m;

        if (method == "GET" && path == "/user")
        {
            // トークン "test-ユーザー名" でアカウントを見分ける (コミットの名前とメールの確認用)。you-dev はメールを公開していない
            var who = auth.Trim().StartsWith("Bearer test-", StringComparison.Ordinal) ? auth.Trim()[12..] : Me;
            Reply(ctx, 200, who switch
            {
                "you-work" => new JsonObject { ["login"] = "you-work", ["id"] = 2002, ["name"] = "Work Account", ["email"] = "you-work@example.co.jp" },
                "token" or "you-dev" => new JsonObject { ["login"] = Me, ["id"] = 1001, ["name"] = "Dev Account", ["email"] = null },
                _ => new JsonObject { ["login"] = who, ["id"] = 3003, ["name"] = null, ["email"] = null },
            });
            return;
        }
        if (HandleNotifications(ctx, method, path, query, auth)) return;
        if (method == "POST" && path == "/markdown" && body != null)
        {
            var html = Encoding.UTF8.GetBytes(Markdown((string?)body["text"] ?? ""));
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            ctx.Response.OutputStream.Write(html);
            ctx.Response.OutputStream.Close();
            return;
        }
        if (method == "POST" && path == "/graphql" && body?["variables"] is JsonObject gv)
        {
            // 件数だけの検索 (c0: search(query: $q0, type: ISSUE, first: 0) { issueCount })
            GraphQlCalls++;
            var data = new JsonObject();
            foreach (var (k, v) in gv)
                data["c" + k[1..]] = new JsonObject { ["issueCount"] = Search((string?)v ?? "", "updated", "desc").Count };
            Reply(ctx, 200, new JsonObject { ["data"] = data });
            return;
        }
        if (method == "GET" && path == "/search/issues")
        {
            LastSearch = query["q"] ?? "";
            SearchCalls++;
            var found = Search(LastSearch, query["sort"] ?? "updated", query["order"] ?? "desc");
            var (skip, take) = Paging(query);
            Reply(ctx, 200, new JsonObject
            {
                ["total_count"] = found.Count,
                ["items"] = new JsonArray(found.Skip(skip).Take(take).Select(i => (JsonNode)i.DeepClone()).ToArray()),
            });
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/commits/([^/]+)/check-runs$")).Success)
        {
            var runs = new JsonArray();
            if (m.Groups[1].Value == "head012")
            {
                JsonObject Run(string name, string status, string? conclusion, double startMin, double endMin) => new()
                {
                    ["name"] = name, ["status"] = status, ["conclusion"] = conclusion,
                    ["html_url"] = $"https://github.com/{Owner}/{Name}/actions/runs/1/job/{name}",
                    ["details_url"] = $"https://github.com/{Owner}/{Name}/actions/runs/1/job/{name}",
                    ["started_at"] = DateTimeOffset.UtcNow.AddMinutes(-startMin).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    ["completed_at"] = status == "completed" ? DateTimeOffset.UtcNow.AddMinutes(-endMin).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) : null,
                    ["app"] = new JsonObject { ["name"] = "GitHub Actions" },
                };
                runs.Add(Run("build (windows-latest)", "completed", "success", 30, 27.8));
                runs.Add(Run("test (windows-latest)", "completed", "failure", 27, 22.5));
                runs.Add(Run("lint", "completed", "success", 30, 29.2));
                runs.Add(Run("deploy-preview", "in_progress", null, 3, 0));
            }
            Reply(ctx, 200, new JsonObject { ["total_count"] = runs.Count, ["check_runs"] = runs });
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/commits/([^/]+)/status$")).Success)
        {
            var statuses = new JsonArray();
            if (m.Groups[1].Value == "head012")
                statuses.Add(new JsonObject
                {
                    ["context"] = "ci/legacy-check", ["state"] = "success", ["description"] = E("社内 CI: すべて合格", "Internal CI: all passed"),
                    ["target_url"] = "https://ci.example.com/build/42",
                    ["created_at"] = Ago(0.6), ["updated_at"] = Ago(0.5),
                });
            Reply(ctx, 200, new JsonObject { ["state"] = statuses.Count > 0 ? "success" : "pending", ["statuses"] = statuses });
            return;
        }
        if (method == "GET" && path.StartsWith(repo + "/contents/", StringComparison.Ordinal))
        {
            var p = Uri.UnescapeDataString(path[(repo + "/contents/").Length..]).TrimEnd('/');
            if (RepoFiles.TryGetValue(p, out var text))
            {
                var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")));
                // GitHub と同じく 60 文字ごとに改行を入れる
                var wrapped = string.Join("\n", Enumerable.Range(0, (b64.Length + 59) / 60).Select(k => b64.Substring(k * 60, Math.Min(60, b64.Length - k * 60))));
                Reply(ctx, 200, new JsonObject { ["name"] = p.Split('/').Last(), ["path"] = p, ["type"] = "file", ["encoding"] = "base64", ["content"] = wrapped });
                return;
            }
            var children = RepoFiles.Keys.Where(k => k.StartsWith(p + "/", StringComparison.Ordinal) && !k[(p.Length + 1)..].Contains('/')).ToList();
            if (children.Count > 0)
            {
                Reply(ctx, 200, new JsonArray(children.Select(k => (JsonNode)new JsonObject { ["name"] = k.Split('/').Last(), ["path"] = k, ["type"] = "file" }).ToArray()));
                return;
            }
            Reply(ctx, 404, new JsonObject { ["message"] = "Not Found" });
            return;
        }
        if (method == "GET" && path == repo)
        {
            Reply(ctx, 200, new JsonObject
            {
                ["full_name"] = $"{Owner}/{Name}", ["default_branch"] = "main", ["html_url"] = $"https://github.com/{Owner}/{Name}",
                ["allow_merge_commit"] = true, ["allow_squash_merge"] = true, ["allow_rebase_merge"] = false, ["delete_branch_on_merge"] = false,
                ["private"] = false, ["visibility"] = "public",
                // フォーク (フォークの同期の確認用)
                ["fork"] = true, ["clone_url"] = $"https://github.com/{Owner}/{Name}.git",
                ["parent"] = new JsonObject
                {
                    ["full_name"] = $"{ParentOwner}/{Name}", ["default_branch"] = "main", ["html_url"] = $"https://github.com/{ParentOwner}/{Name}",
                    ["clone_url"] = $"https://github.com/{ParentOwner}/{Name}.git", ["private"] = false, ["fork"] = false,
                },
            });
            return;
        }
        if (method == "GET" && path.StartsWith(repo + "/compare/", StringComparison.Ordinal))
        {
            // フォーク元 (base) とフォーク (head) の比較
            LastCompare = Uri.UnescapeDataString(path[(repo + "/compare/").Length..]);
            Reply(ctx, 200, new JsonObject
            {
                ["status"] = ForkAhead > 0 && ForkBehind > 0 ? "diverged" : ForkBehind > 0 ? "behind" : ForkAhead > 0 ? "ahead" : "identical",
                ["ahead_by"] = ForkAhead, ["behind_by"] = ForkBehind, ["total_commits"] = ForkAhead,
            });
            return;
        }
        if (method == "POST" && path == repo + "/merge-upstream" && body != null)
        {
            var branch = (string?)body["branch"] ?? "";
            if (ForkConflict) { Reply(ctx, 409, new JsonObject { ["message"] = "There are merge conflicts" }); return; }
            if (branch != "main") { Reply(ctx, 422, new JsonObject { ["message"] = "Branch not found" }); return; }
            SyncedBranches.Add(branch);
            var type = ForkBehind == 0 ? "none" : ForkAhead > 0 ? "merge" : "fast-forward";
            ForkBehind = 0;
            Reply(ctx, 200, new JsonObject { ["message"] = $"Successfully fetched and {type} from upstream {ParentOwner}:main", ["merge_type"] = type, ["base_branch"] = $"{ParentOwner}:main" });
            return;
        }
        if (method == "GET" && (path == repo + "/pulls" || path == repo + "/issues"))
        {
            var state = query["state"] ?? "open";
            bool pullsOnly = path.EndsWith("/pulls", StringComparison.Ordinal);
            var key = (query["sort"] ?? "created") == "updated" ? "updated_at" : "created_at";   // GitHub の既定は created
            var filtered = _items.Where(i => (state == "all" || (string)i["state"]! == state) && (!pullsOnly || i.ContainsKey("head")));
            var (skip, take) = Paging(query);
            var list = ((query["direction"] ?? "desc") == "asc" ? filtered.OrderBy(i => (string)i[key]!) : filtered.OrderByDescending(i => (string)i[key]!))
                .Skip(skip).Take(take).Select(i => (JsonNode)i.DeepClone()).ToArray();
            LastListQuery = $"sort={query["sort"]}&direction={query["direction"]}";
            Reply(ctx, 200, new JsonArray(list));
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/pulls/(\\d+)/merge$")).Success && method == "PUT" && body != null)
        {
            var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var it = _items.FirstOrDefault(i => (int)i["number"]! == n && i.ContainsKey("head"));
            if (it == null) { Reply(ctx, 404, new JsonObject { ["message"] = "Not Found" }); return; }
            var how = (string?)body["merge_method"] ?? "merge";
            if ((string)it["state"]! != "open" || (bool?)it["draft"] == true) { Reply(ctx, 405, new JsonObject { ["message"] = "Pull Request is not mergeable" }); return; }
            if (how == "rebase") { Reply(ctx, 405, new JsonObject { ["message"] = "Rebase merges are not allowed on this repository." }); return; }
            if (body["sha"] is JsonNode sha && (string?)sha != (string?)it["head"]?["sha"])
            { Reply(ctx, 409, new JsonObject { ["message"] = "Head branch was modified. Review and try the merge again." }); return; }
            it["state"] = "closed"; it["merged_at"] = Ago(0); it["closed_at"] = Ago(0); it["updated_at"] = Ago(0);
            it["mergeable"] = null; it["mergeable_state"] = "unknown"; it["merge_commit_sha"] = $"merge{n:000}";
            LastMerge = (n, how, (string?)body["commit_title"]);
            Reply(ctx, 200, new JsonObject { ["sha"] = $"merge{n:000}", ["merged"] = true, ["message"] = "Pull Request successfully merged" });
            return;
        }
        if (method == "DELETE" && path.StartsWith(repo + "/git/refs/heads/", StringComparison.Ordinal))
        {
            DeletedBranches.Add(Uri.UnescapeDataString(path[(repo + "/git/refs/heads/").Length..]));
            ctx.Response.StatusCode = 204;
            ctx.Response.OutputStream.Close();
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/(pulls|issues)/(\\d+)$")).Success)
        {
            var n = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var it = _items.FirstOrDefault(i => (int)i["number"]! == n);
            if (it == null) { Reply(ctx, 404, new JsonObject { ["message"] = "Not Found" }); return; }
            if (method == "PATCH" && body != null)
            {
                foreach (var k in new[] { "title", "body", "state" })
                    if (body.ContainsKey(k)) it[k] = body[k]!.DeepClone();
                if (body.ContainsKey("labels"))
                    it["labels"] = new JsonArray(body["labels"]!.AsArray().Select(l => (JsonNode)new JsonObject { ["name"] = l!.GetValue<string>(), ["color"] = "0e8a16" }).ToArray());
                it["updated_at"] = Ago(0);
                if ((string)it["state"]! == "closed") it["closed_at"] = Ago(0);
            }
            Reply(ctx, 200, it.DeepClone());
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/issues/(\\d+)/timeline$")).Success && method == "GET")
        {
            var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var list = _events.TryGetValue(n, out var evs) ? evs : new();
            Reply(ctx, 200, new JsonArray(list.Select(e => (JsonNode)e.DeepClone()).ToArray()));
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/issues/(\\d+)/comments$")).Success)
        {
            var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var list = _comments.TryGetValue(n, out var cs) ? cs : _comments[n] = new();
            if (method == "POST" && body != null)
            {
                var c = Comment(n, Me, 0, (string)body["body"]!);
                list.Add(c);
                var it = _items.First(i => (int)i["number"]! == n);
                it["comments"] = list.Count;
                Reply(ctx, 201, c.DeepClone());
                return;
            }
            Reply(ctx, 200, new JsonArray(list.Select(c => (JsonNode)c.DeepClone()).ToArray()));
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/issues/comments/(\\d+)$")).Success && method == "PATCH")
        {
            var id = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var c = _comments.Values.SelectMany(x => x).First(x => (long)x["id"]! == id);
            c["body"] = body!["body"]!.DeepClone();
            Reply(ctx, 200, c.DeepClone());
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/issues/(\\d+)/labels$")).Success && method == "PUT")
        {
            Reply(ctx, 200, new JsonArray());
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/pulls/(\\d+)/reviews$")).Success)
        {
            var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var list = _reviews.TryGetValue(n, out var rs) ? rs : _reviews[n] = new();
            if (method == "POST" && body != null)
            {
                var ev = (string?)body["event"] ?? "COMMENT";
                var text = (string?)body["body"] ?? "";
                var pr = _items.First(i => (int)i["number"]! == n);
                bool own = (string?)pr["user"]?["login"] == Me;
                JsonObject Fail(string msg) => new() { ["message"] = "Unprocessable Entity", ["errors"] = new JsonArray((JsonNode)msg) };
                if (own && ev == "APPROVE") { Reply(ctx, 422, Fail("Review Can not approve your own pull request")); return; }
                if (own && ev == "REQUEST_CHANGES") { Reply(ctx, 422, Fail("Review Can not request changes on your own pull request")); return; }
                var comments = body["comments"]?.AsArray() ?? new JsonArray();
                if (ev != "APPROVE" && text.Length == 0 && comments.Count == 0) { Reply(ctx, 422, Fail("Review body is required")); return; }
                // 行が差分にないコメントは GitHub と同じく受け付けない
                foreach (var c in comments)
                    if (DiffHunkUpTo((string?)_files.GetValueOrDefault(n)?.FirstOrDefault(f => (string?)f?["filename"] == (string?)c!["path"])?["patch"] ?? "",
                            (int)c!["line"]!, (string?)c["side"] ?? "RIGHT") == null)
                    { Reply(ctx, 422, Fail("Pull request review thread line must be part of the diff")); return; }
                var state = ev switch { "APPROVE" => "APPROVED", "REQUEST_CHANGES" => "CHANGES_REQUESTED", _ => "COMMENTED" };
                var r = Review(n, Me, state, 0, text);
                foreach (var c in comments)
                    ReviewComment(n, (long)r["id"]!, Me, 0, (string)c!["path"]!, (int)c["line"]!, (string?)c["side"] ?? "RIGHT", (string)c["body"]!,
                        startLine: (int?)c["start_line"]);
                Reply(ctx, 200, r.DeepClone());
                return;
            }
            Reply(ctx, 200, new JsonArray(list.Select(r => (JsonNode)r.DeepClone()).ToArray()));
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/pulls/(\\d+)/comments$")).Success && method == "GET")
        {
            var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var list = _reviewComments.TryGetValue(n, out var cs) ? cs : new();
            Reply(ctx, 200, new JsonArray(list.Select(c => (JsonNode)c.DeepClone()).ToArray()));
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/pulls/(\\d+)/comments/(\\d+)/replies$")).Success && method == "POST" && body != null)
        {
            var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var rootId = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var root = _reviewComments[n].First(c => (long)c["id"]! == rootId);
            var r = Review(n, Me, "COMMENTED", 0, "");
            var c = ReviewComment(n, (long)r["id"]!, Me, 0, (string)root["path"]!, (int)root["line"]!, (string)root["side"]!, (string)body["body"]!, inReplyTo: rootId);
            Reply(ctx, 201, c.DeepClone());
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/pulls/comments/(\\d+)$")).Success && method == "PATCH" && body != null)
        {
            var id = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var c = _reviewComments.Values.SelectMany(x => x).First(x => (long)x["id"]! == id);
            c["body"] = body["body"]!.DeepClone();
            Reply(ctx, 200, c.DeepClone());
            return;
        }
        if ((m = Regex.Match(path, $"^{repo}/pulls/(\\d+)/files$")).Success)
        {
            var n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            Reply(ctx, 200, _files.TryGetValue(n, out var f) ? f.DeepClone() : new JsonArray());
            return;
        }
        if (method == "POST" && path == repo + "/pulls" && body != null)
        {
            var head = (string)body["head"]!; var bas = (string)body["base"]!;
            if (head == bas)
            {
                Reply(ctx, 422, new JsonObject { ["message"] = "Validation Failed", ["errors"] = new JsonArray(new JsonObject { ["message"] = $"No commits between {bas} and {head}" }) });
                return;
            }
            var it = Item(_next++, (string)body["title"]!, Me, "open", 0, (string?)body["body"] ?? "", Array.Empty<string>(),
                pull: true, head: head, @base: bas, draft: body["draft"]?.GetValue<bool>() ?? false);
            _items.Add(it);
            Reply(ctx, 201, it.DeepClone());
            return;
        }
        if (method == "POST" && path == repo + "/issues" && body != null)
        {
            var labels = body["labels"]?.AsArray().Select(l => l!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
            var it = Item(_next++, (string)body["title"]!, Me, "open", 0, (string?)body["body"] ?? "", labels);
            if (body["assignees"] is JsonArray asg)
                it["assignees"] = new JsonArray(asg.Select(a => (JsonNode)new JsonObject { ["login"] = a!.GetValue<string>() }).ToArray());
            _items.Add(it);
            Reply(ctx, 201, it.DeepClone());
            return;
        }
        Reply(ctx, 404, new JsonObject { ["message"] = "Not Found" });
    }

    /// <summary>テスト用の簡易 Markdown 変換 (見出し・リスト・タスクリスト・コード・表・引用・#番号・@メンション)。</summary>
    public static string Markdown(string md)
    {
        string Inline(string t)
        {
            t = WebUtility.HtmlEncode(t);
            t = Regex.Replace(t, "`([^`]+)`", "<code>$1</code>");
            t = Regex.Replace(t, @"\*\*([^*]+)\*\*", "<strong>$1</strong>");
            t = Regex.Replace(t, @"\[([^\]]+)\]\(([^)]+)\)", "<a href=\"$2\">$1</a>");
            t = Regex.Replace(t, @"(?<![\w/&])#(\d+)", $"<a class=\"issue-link\" href=\"https://github.com/{Owner}/{Name}/issues/$1\">#$1</a>");
            t = Regex.Replace(t, @"(?<![\w])@([A-Za-z0-9-]+)", "<a class=\"user-mention\" href=\"https://github.com/$1\">@$1</a>");
            return t;
        }
        var sb = new StringBuilder();
        var lines = md.Replace("\r\n", "\n").Split('\n');
        int i = 0;
        while (i < lines.Length)
        {
            var l = lines[i];
            if (l.StartsWith("```", StringComparison.Ordinal))
            {
                var lang = l[3..].Trim();
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].StartsWith("```", StringComparison.Ordinal); i++) code.Add(lines[i]);
                i++;
                sb.Append(CultureInfo.InvariantCulture, $"<div class=\"highlight highlight-source-{lang}\"><pre>{WebUtility.HtmlEncode(string.Join("\n", code))}</pre></div>");
                continue;
            }
            var h = Regex.Match(l, @"^(#{1,6})\s+(.*)$");
            if (h.Success) { int lv = h.Groups[1].Length; sb.Append(CultureInfo.InvariantCulture, $"<h{lv}>{Inline(h.Groups[2].Value)}</h{lv}>"); i++; continue; }
            if (l.StartsWith("|", StringComparison.Ordinal))
            {
                var rows = new List<string[]>();
                for (; i < lines.Length && lines[i].StartsWith("|", StringComparison.Ordinal); i++)
                    rows.Add(lines[i].Trim('|').Split('|').Select(c => c.Trim()).ToArray());
                sb.Append("<table><thead><tr>").Append(string.Concat(rows[0].Select(c => $"<th>{Inline(c)}</th>"))).Append("</tr></thead><tbody>");
                foreach (var r in rows.Skip(2)) sb.Append("<tr>").Append(string.Concat(r.Select(c => $"<td>{Inline(c)}</td>"))).Append("</tr>");
                sb.Append("</tbody></table>");
                continue;
            }
            if (Regex.IsMatch(l, @"^[-*] ") || Regex.IsMatch(l, @"^\d+\. "))
            {
                bool ordered = char.IsDigit(l[0]);
                bool task = lines.Skip(i).TakeWhile(x => Regex.IsMatch(x, @"^([-*]|\d+\.) ")).Any(x => Regex.IsMatch(x, @"^[-*] \[[ x]\] "));
                sb.Append(ordered ? "<ol>" : task ? "<ul class=\"contains-task-list\">" : "<ul>");
                for (; i < lines.Length && Regex.IsMatch(lines[i], @"^([-*]|\d+\.) "); i++)
                {
                    var item = Regex.Replace(lines[i], @"^([-*]|\d+\.) ", "");
                    var tm = Regex.Match(item, @"^\[([ x])\] (.*)$");
                    if (tm.Success)
                        sb.Append(CultureInfo.InvariantCulture, $"<li class=\"task-list-item\"><input type=\"checkbox\" class=\"task-list-item-checkbox\" disabled{(tm.Groups[1].Value == "x" ? " checked" : "")}> {Inline(tm.Groups[2].Value)}</li>");
                    else sb.Append(CultureInfo.InvariantCulture, $"<li>{Inline(item)}</li>");
                }
                sb.Append(ordered ? "</ol>" : "</ul>");
                continue;
            }
            if (l.StartsWith(">", StringComparison.Ordinal)) { sb.Append(CultureInfo.InvariantCulture, $"<blockquote><p>{Inline(l.TrimStart('>', ' '))}</p></blockquote>"); i++; continue; }
            if (l.Trim().Length == 0) { i++; continue; }
            var para = new List<string>();
            for (; i < lines.Length && lines[i].Trim().Length > 0 && !lines[i].StartsWith("#", StringComparison.Ordinal) && !lines[i].StartsWith("|", StringComparison.Ordinal) && !lines[i].StartsWith("```", StringComparison.Ordinal)
                   && !Regex.IsMatch(lines[i], @"^([-*]|\d+\.) "); i++)
                para.Add(Inline(lines[i]));
            sb.Append("<p>").Append(string.Join("<br>\n", para)).Append("</p>");
        }
        return sb.ToString();
    }

    private static void Reply(HttpListenerContext ctx, int status, JsonNode body)
    {
        var bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        ctx.Response.OutputStream.Write(bytes);
        ctx.Response.OutputStream.Close();
    }
}
