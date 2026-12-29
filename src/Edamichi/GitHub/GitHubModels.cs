using System.Text.Json.Serialization;
using Edamichi.Views;

namespace Edamichi.GitHub;

/// <summary>GitHub のリポジトリ (origin の URL から判定)。</summary>
public sealed record GitHubRepoRef(string Host, string Owner, string Name)
{
    public string FullName => $"{Owner}/{Name}";
    public bool IsGitHubCom => Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);
    /// <summary>REST API の URL (github.com 以外は GitHub Enterprise Server とみなす)。</summary>
    public string ApiBase => IsGitHubCom ? "https://api.github.com" : $"https://{Host}/api/v3";
    public string WebUrl => $"https://{Host}/{Owner}/{Name}";

    /// <summary>コミット時点のファイルの URL (削除されたファイルは親コミットの内容)。</summary>
    public string FileUrl(string sha, string path) => $"{WebUrl}/blob/{sha}/{string.Join("/", path.Split('/').Select(Uri.EscapeDataString))}";
    /// <summary>アカウントのページ。</summary>
    public string UserUrl(string login) => $"https://{Host}/{Uri.EscapeDataString(login)}";
    /// <summary>ラベルのページ (そのラベルの付いた Issue の一覧)。</summary>
    public string LabelUrl(string name) => $"{WebUrl}/labels/{Uri.EscapeDataString(name)}";
    /// <summary>ブランチのページ。repoFullName はブランチのあるリポジトリ (fork からのプルリクエストのマージ元など。null ならこのリポジトリ)。</summary>
    public string BranchUrl(string name, string? repoFullName = null) => $"https://{Host}/{repoFullName ?? FullName}/tree/{string.Join("/", name.Split('/').Select(Uri.EscapeDataString))}";

    private const string HostPattern = @"(?<host>[A-Za-z0-9_-]+(?:\.[A-Za-z0-9_-]+)*)";

    /// <summary>
    /// remote の URL を解析する。対応: https://host/owner/repo(.git), https://user@host/owner/repo,
    /// git@host:owner/repo.git, ssh://git@host(:port)/owner/repo.git
    /// ホストに使えない文字があるものは null (このホストにトークンを送るので、読み違えると別のサーバーに渡る)。
    /// </summary>
    public static GitHubRepoRef? Parse(string url)
    {
        url = url.Trim();
        var m = System.Text.RegularExpressions.Regex.Match(url,
            @"^(?:https?|ssh|git)://(?:[^@/?#]+@)?" + HostPattern + @"(?::\d+)?/(?<owner>[^/]+)/(?<repo>[^/]+?)(?:\.git)?/?$");
        if (!m.Success)
            m = System.Text.RegularExpressions.Regex.Match(url, @"^(?:[^@/?#]+@)?" + HostPattern + @":(?<owner>[^/]+)/(?<repo>[^/]+?)(?:\.git)?/?$");
        if (!m.Success) return null;
        var host = m.Groups["host"].Value;
        // SSH の別名 (ssh.github.com など) は github.com として扱う
        if (host.Equals("ssh.github.com", StringComparison.OrdinalIgnoreCase)) host = "github.com";
        return new GitHubRepoRef(host, m.Groups["owner"].Value, m.Groups["repo"].Value);
    }
}

public sealed class GhUser
{
    public string Login { get; set; } = "";
}

public sealed class GhLabel
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "888888";
}

public sealed class GhBranchRef
{
    public string Ref { get; set; } = "";
    public string Sha { get; set; } = "";
    public GhRepo? Repo { get; set; }
}

public sealed class GhRepo
{
    public string FullName { get; set; } = "";
    public string DefaultBranch { get; set; } = "main";
    public string HtmlUrl { get; set; } = "";
    // マージの方法の許可 (リポジトリの設定。書き込み権限がないと返らないことがあるので、null は「許可」とみなす)
    public bool? AllowMergeCommit { get; set; }
    public bool? AllowSquashMerge { get; set; }
    public bool? AllowRebaseMerge { get; set; }
    /// <summary>マージ後に head ブランチを自動で削除する設定。</summary>
    public bool? DeleteBranchOnMerge { get; set; }
    /// <summary>公開状態 ("public" / "private" / "internal")。古い GitHub Enterprise では返らないので Private も見る。</summary>
    public string? Visibility { get; set; }
    public bool Private { get; set; }
    public string VisibilityKind => Visibility is { Length: > 0 } v ? v : Private ? "private" : "public";
    /// <summary>フォークか。フォーク元は Parent (リポジトリ 1 件の取得でだけ返る。PR の head.repo などでは null)。</summary>
    public bool Fork { get; set; }
    public GhRepo? Parent { get; set; }
    public string? CloneUrl { get; set; }
    /// <summary>フォーク元のリポジトリの所有者 (owner/name の owner)。</summary>
    public string Owner => FullName.Split('/')[0];
}

/// <summary>フォークの同期 (merge-upstream) の結果。MergeType: fast-forward / merge / none (すでに同じ)。BaseBranch: 取り込んだフォーク元のブランチ (owner:branch)。</summary>
public sealed class GhSyncForkResult
{
    public string? Message { get; set; }
    public string? MergeType { get; set; }
    public string? BaseBranch { get; set; }
}

/// <summary>2 つのブランチの比較。AheadBy: head にしかないコミット数、BehindBy: base にしかないコミット数。</summary>
public sealed class GhCompare
{
    public string Status { get; set; } = "";
    public int AheadBy { get; set; }
    public int BehindBy { get; set; }
}

/// <summary>一覧の 1 ページ分。HasMore = 続きのページがある。Total = 検索の総件数 (一覧の API では -1)。</summary>
public sealed record GhPage(List<GhItem> Items, bool HasMore, int Total = -1);

/// <summary>PR のマージの結果。</summary>
public sealed class GhMergeResult
{
    public string? Sha { get; set; }
    public bool Merged { get; set; }
    public string? Message { get; set; }
}

/// <summary>プルリクエスト / Issue (GitHub の API では Issue と PR は同じ番号体系)。</summary>
/// <summary>
/// 一覧の並び順。key: created (作成日時) / updated (更新日時) / number (番号)、desc: 新しい順 (大きい順)。
/// API で並べたうえで、手元でも同じ順に並べ直す (番号順は API にないので作成順で取得して並べる)。
/// </summary>
/// <summary>並び順の選択肢 (ComboBox に表示する文字列は ToString)。</summary>
public sealed record GhSortOption(string Id, string Label)
{
    public override string ToString() => Label;
}

public sealed record GhSort(string Key, bool Desc)
{
    public static readonly GhSort Default = new("updated", true);
    public static IReadOnlyList<GhSortOption> Options => new GhSortOption[]
    {
        new("updated-desc", L("更新が新しい順")), new("updated-asc", L("更新が古い順")),
        new("created-desc", L("作成が新しい順")), new("created-asc", L("作成が古い順")),
        new("number-desc", L("番号の大きい順")), new("number-asc", L("番号の小さい順")),
    };

    public static GhSort Parse(string? id)
    {
        var p = (id ?? "").Split('-');
        var key = p[0] is "created" or "updated" or "number" ? p[0] : "updated";
        return new GhSort(key, p.Length < 2 || p[1] != "asc");
    }

    public string Id => $"{Key}-{(Desc ? "desc" : "asc")}";
    public string ApiSort => Key == "number" ? "created" : Key;
    public string Direction => Desc ? "desc" : "asc";

    public List<GhItem> Apply(IEnumerable<GhItem> items)
    {
        Func<GhItem, IComparable> k = Key switch
        {
            "created" => i => i.CreatedAt,
            "number" => i => i.Number,
            _ => i => i.UpdatedAt,
        };
        var list = (Desc ? items.OrderByDescending(k) : items.OrderBy(k)).ThenByDescending(i => i.Number).ToList();
        foreach (var i in list) i.SortKey = Key == "updated" ? "updated" : "created";
        return list;
    }
}

public sealed class GhItem
{
    public long Id { get; set; }
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public string State { get; set; } = "open";       // open / closed
    public GhUser? User { get; set; }
    public List<GhLabel> Labels { get; set; } = new();
    public List<GhUser> Assignees { get; set; } = new();
    public int Comments { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public DateTimeOffset? MergedAt { get; set; }
    public string HtmlUrl { get; set; } = "";
    public bool Draft { get; set; }
    public GhBranchRef? Head { get; set; }
    public GhBranchRef? Base { get; set; }
    /// <summary>Issue 一覧の API では、PR の場合だけ値が入る。</summary>
    [JsonPropertyName("pull_request")]
    public object? PullRequestLink { get; set; }
    public int? Additions { get; set; }
    public int? Deletions { get; set; }
    public int? ChangedFiles { get; set; }
    public List<GhUser> RequestedReviewers { get; set; } = new();
    /// <summary>マージできるか (GitHub が計算中のときは null。少し待って取り直す)。</summary>
    public bool? Mergeable { get; set; }
    /// <summary>clean / dirty (コンフリクト) / blocked (保護ルール) / behind / unstable (CI 失敗・実行中) / draft / has_hooks / unknown</summary>
    public string? MergeableState { get; set; }
    public string? MergeCommitSha { get; set; }
    public int? Commits { get; set; }

    // ---- 表示用
    [JsonIgnore] public bool IsPull { get; set; }
    [JsonIgnore] public bool IsMerged => MergedAt != null;
    [JsonIgnore] public string NumberText => "#" + Number;
    [JsonIgnore] public string StateKey => IsMerged ? "merged" : State == "closed" ? "closed" : Draft ? "draft" : "open";
    /// <summary>状態の色 (GitHub と同じ): open 緑 / draft 灰 / merged 紫 / closed (プルリクエスト) 赤 / done (クローズした Issue) 紫。</summary>
    [JsonIgnore] public string ChipKey => StateKey == "closed" && !IsPull ? "done" : StateKey;
    /// <summary>状態の名前 (Git 用語の設定に合わせて Open / オープン など)。</summary>
    [JsonIgnore] public string StateText => Terms.State(StateKey);
    /// <summary>一覧で強調する日時 (並び順に合わせる: created / updated)。</summary>
    [JsonIgnore] public string SortKey { get; set; } = "updated";
    /// <summary>このプルリクエストに残っている未送信の行コメント数 (Edamichi に保存されている分)。</summary>
    [JsonIgnore] public int Drafts { get; set; }
    [JsonIgnore] public string Meta => (SortKey == "created"
        ? L($"{User?.Login} ・ {CreatedAt.LocalDateTime:yyyy/MM/dd HH:mm} に作成 ・ {RelativeTime.Format(UpdatedAt)}に更新") + (Comments > 0 ? L($" ・ 💬 {Comments}") : "")
        : L($"{User?.Login} ・ {RelativeTime.Format(UpdatedAt)}に更新 ・ {CreatedAt.LocalDateTime:yyyy/MM/dd} 作成") + (Comments > 0 ? L($" ・ 💬 {Comments}") : ""))
        + (Drafts > 0 ? L($" ・ 📝 未送信 {Drafts}") : "");
    [JsonIgnore] public string DatesTip => L($"作成: {CreatedAt.LocalDateTime:yyyy/MM/dd HH:mm}\n更新: {UpdatedAt.LocalDateTime:yyyy/MM/dd HH:mm}") +
                                            (ClosedAt is { } c ? L($"\nクローズ: {c.LocalDateTime:yyyy/MM/dd HH:mm}") : "");
    [JsonIgnore] public string BranchText => IsPull && Head != null && Base != null ? $"{Head.Ref} → {Base.Ref}" : "";
    [JsonIgnore] public bool HasBranchText => BranchText.Length > 0;
    [JsonIgnore] public string LabelText => string.Join("  ", Labels.Select(l => l.Name));
    [JsonIgnore] public bool HasLabels => Labels.Count > 0;
}

public sealed class GhComment
{
    public long Id { get; set; }
    public GhUser? User { get; set; }
    public string? Body { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string HtmlUrl { get; set; } = "";
}

/// <summary>PR のレビュー (承認 / 変更を要求 / コメント)。</summary>
public sealed class GhReview
{
    public long Id { get; set; }
    public GhUser? User { get; set; }
    public string? Body { get; set; }
    public string State { get; set; } = "";            // APPROVED / CHANGES_REQUESTED / COMMENTED / DISMISSED / PENDING
    public DateTimeOffset? SubmittedAt { get; set; }
    public string HtmlUrl { get; set; } = "";
    public string? CommitId { get; set; }

    [JsonIgnore] public string StateText => State switch
    {
        "APPROVED" => L("承認"),
        "CHANGES_REQUESTED" => L("変更を要求"),
        "DISMISSED" => L("取り下げ"),
        "PENDING" => L("保留中"),
        _ => L("コメント"),
    };
    [JsonIgnore] public string ActionText => State switch
    {
        "APPROVED" => L("が承認しました"),
        "CHANGES_REQUESTED" => L("が変更を要求しました"),
        "DISMISSED" => L("のレビュー (取り下げ済み)"),
        _ => L("がレビューしました"),
    };
    [JsonIgnore] public string Kind => State switch { "APPROVED" => "ok", "CHANGES_REQUESTED" => "fail", _ => "none" };
}

/// <summary>差分の行へのコメント (レビューコメント)。</summary>
public sealed class GhReviewComment
{
    public long Id { get; set; }
    public long? PullRequestReviewId { get; set; }
    public long? InReplyToId { get; set; }
    public GhUser? User { get; set; }
    public string Body { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>現在の差分での行番号。差分が変わって位置が分からなくなったコメントは null。</summary>
    public int? Line { get; set; }
    public int? OriginalLine { get; set; }
    public int? StartLine { get; set; }
    public string? Side { get; set; }                   // RIGHT (変更後) / LEFT (変更前)
    public string? DiffHunk { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string HtmlUrl { get; set; } = "";

    [JsonIgnore] public bool IsOutdated => Line == null;
    [JsonIgnore] public string LineText => L($"{(StartLine is { } s && Line is { } l && s != l ? L($"{s}〜{l}") : $"{Line ?? OriginalLine}")} 行目");
}

/// <summary>まだ送信していない (このレビューで送る) 行コメント。</summary>
public sealed class PendingReviewComment
{
    public required string Path { get; init; }
    public required int Line { get; init; }
    public required string Side { get; init; }
    public int? StartLine { get; init; }
    public string? StartSide { get; init; }
    public string Body { get; set; } = "";
    [JsonIgnore] public string LineText => L($"{(StartLine is { } s && s != Line ? L($"{s}〜{Line}") : $"{Line}")} 行目") + (Side == "LEFT" ? L(" (変更前)") : "");
}

/// <summary>CI のチェック 1 件 (GitHub Actions のチェックラン、または従来のコミットステータス)。</summary>
public sealed class GhCheck
{
    public string Name { get; set; } = "";
    /// <summary>queued / in_progress / completed</summary>
    public string Status { get; set; } = "completed";
    /// <summary>success / failure / neutral / cancelled / skipped / timed_out / action_required / null (実行中)</summary>
    public string? Conclusion { get; set; }
    public string? HtmlUrl { get; set; }
    public string? DetailsUrl { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? Description { get; set; }
    public GhCheckApp? App { get; set; }

    [JsonIgnore] public string Url => DetailsUrl ?? HtmlUrl ?? "";
    /// <summary>ok / fail / running / skip</summary>
    [JsonIgnore] public string Kind => Status != "completed" ? "running"
        : Conclusion switch
        {
            "success" => "ok",
            "failure" or "timed_out" or "cancelled" or "action_required" or "startup_failure" or "error" => "fail",
            _ => "skip",
        };
    [JsonIgnore] public string Icon => Kind switch { "ok" => "✓", "fail" => "✗", "running" => "●", _ => "–" };
    [JsonIgnore] public string ResultText => Kind switch
    {
        "ok" => L("成功"),
        "fail" => Conclusion switch { "cancelled" => L("キャンセル"), "timed_out" => L("タイムアウト"), "action_required" => L("対応が必要"), _ => L("失敗") },
        "running" => Status == "queued" ? L("待機中") : L("実行中"),
        _ => Conclusion switch { "skipped" => L("スキップ"), "neutral" => L("中立"), _ => Conclusion ?? "" },
    };
    [JsonIgnore] public string Duration => StartedAt is { } s && CompletedAt is { } c && c > s
        ? (c - s).TotalMinutes >= 1 ? L($"{(int)(c - s).TotalMinutes} 分 {(c - s).Seconds} 秒") : L($"{(int)(c - s).TotalSeconds} 秒")
        : "";
    [JsonIgnore] public string Source => App?.Name ?? "";
}

public sealed class GhCheckApp
{
    public string Name { get; set; } = "";
}

/// <summary>PR のチェック全体の要約。</summary>
public sealed record GhCheckSummary(List<GhCheck> Checks)
{
    public int Ok => Checks.Count(c => c.Kind == "ok");
    public int Fail => Checks.Count(c => c.Kind == "fail");
    public int Running => Checks.Count(c => c.Kind == "running");
    public int Skipped => Checks.Count(c => c.Kind == "skip");
    /// <summary>終わったチェックの数 (成功・失敗・スキップ)。</summary>
    public int Done => Checks.Count - Running;

    /// <summary>GitHub の PR のマージ欄と同じ見出し (Some checks haven't completed yet など)。</summary>
    public string Title => Checks.Count == 0 ? L("チェックなし")
        : Fail > 0 ? L("一部のチェックが失敗しています")
        : Running > 0 ? L("まだ完了していないチェックがあります")
        : L("すべてのチェックに成功しました");

    /// <summary>何件中何件が完了したか (GitHub の「7 / 8」と同じ数え方。スキップも完了に含める)。</summary>
    public string Progress => L($"{Checks.Count} 件中 {Done} 件完了");

    /// <summary>内訳 (GitHub の「1 failing, 1 in progress, 6 successful checks」と同じ順)。</summary>
    public string Breakdown => string.Join(L("、"), new[]
    {
        Fail > 0 ? L($"失敗 {Fail} 件") : null,
        Running > 0 ? L($"実行中 {Running} 件") : null,
        Ok > 0 ? L($"成功 {Ok} 件") : null,
        Skipped > 0 ? L($"スキップ {Skipped} 件") : null,
    }.Where(s => s != null));

    public string Text => Checks.Count == 0 ? L("チェックなし")
        : (Fail > 0 ? "✗ " : Running > 0 ? "● " : "✓ ") + Title + L(" ・ ") + Progress;
    public string Key => Checks.Count == 0 ? "none" : Fail > 0 ? "fail" : Running > 0 ? "running" : "ok";
}

public sealed class GhFile
{
    public string Filename { get; set; } = "";
    public string Status { get; set; } = "modified";   // added / removed / modified / renamed
    public int Additions { get; set; }
    public int Deletions { get; set; }
    public string? Patch { get; set; }
    public string? PreviousFilename { get; set; }
}
