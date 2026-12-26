using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>会話の 1 件 (本文 or コメント)。Html は GitHub の Markdown API で変換済みのもの。</summary>
public sealed record TimelineEntry(string Author, DateTimeOffset At, string? Html, string? RawText, bool IsBody, bool IsItemAuthor, string? EditCommand)
{
    /// <summary>見出しの動作 (既定: 「が作成」「がコメント」)。レビューでは「が承認しました」など。</summary>
    public string? Action { get; init; }
    /// <summary>レビューの結果 (ok = 承認 / fail = 変更を要求 / none)。null ならレビューではない。</summary>
    public string? ReviewKind { get; init; }
    public string? ReviewLabel { get; init; }
    /// <summary>行コメントのスレッド (レビュー)。</summary>
    public IReadOnlyList<ReviewThreadView>? Threads { get; init; }
    /// <summary>出来事 (ラベル・担当・クローズなど) の 1 行。あればコメントではなく、アイコン付きの 1 行で出す (TimelineEvents)。</summary>
    public string? EventHtml { get; init; }
    /// <summary>出来事のアイコンの色 (open / closed / done / merged / draft / commit / "")。</summary>
    public string? EventKind { get; init; }
    /// <summary>出来事のアイコン (16x16 の SVG のパス)。</summary>
    public string? EventIcon { get; init; }
}

/// <summary>会話タブに出す行コメントのスレッド (差分の抜粋 + コメント)。</summary>
public sealed record ReviewThreadView(long RootId, string Path, string LineText, bool Outdated, string? DiffHunk, IReadOnlyList<ReviewThreadComment> Comments);
public sealed record ReviewThreadComment(string Author, DateTimeOffset At, string? Html, string RawText);

/// <summary>プルリクエスト / Issue の本文・コメント・レビュー・出来事を、GitHub の会話タブと同じ順の行にする (画面に依存しない)。</summary>
public static class TimelineBuilder
{
    /// <param name="html">本文・コメントなど (GhItem / GhComment / GhReview / GhReviewComment) を変換した HTML。変換していなければ null</param>
    public static List<TimelineEntry> Build(GhItem item, IReadOnlyList<GhComment> comments, IReadOnlyList<GhReview> allReviews, IReadOnlyList<GhReviewComment> reviewComments,
        IEnumerable<GhTimelineEvent> events, string? me, Func<object, string?> html, bool dark)
    {
        bool ByAuthor(GhUser? u) => u?.Login == item.User?.Login;
        var others = comments.Select(c => new TimelineEntry(c.User?.Login ?? "", c.CreatedAt, html(c), c.Body, IsBody: false,
            IsItemAuthor: ByAuthor(c.User), EditCommand: me != null && c.User?.Login == me ? $"edit:comment:{c.Id}" : null)).ToList();

        // レビュー: 行コメントはスレッド (最初のコメント + 返信) にまとめ、最初のコメントのレビューの下に出す
        var reviews = allReviews.Where(r => r.State != "PENDING").ToList();
        var replies = reviewComments.Where(c => c.InReplyToId != null).ToLookup(c => c.InReplyToId!.Value);
        var roots = reviewComments.Where(c => c.InReplyToId == null).OrderBy(c => c.CreatedAt).ToList();
        ReviewThreadView Thread(GhReviewComment root) => new(root.Id, root.Path, root.LineText, root.IsOutdated, root.DiffHunk,
            replies[root.Id].OrderBy(c => c.CreatedAt).Prepend(root).Select(c => new ReviewThreadComment(c.User?.Login ?? "", c.CreatedAt, html(c), c.Body)).ToList());
        foreach (var r in reviews)
        {
            var threads = roots.Where(c => c.PullRequestReviewId == r.Id).Select(Thread).ToList();
            // 返信だけのレビュー (本文なし・新しいスレッドなし) は GitHub と同じく出さない
            if (string.IsNullOrWhiteSpace(r.Body) && threads.Count == 0 && r.State == "COMMENTED") continue;
            others.Add(new(r.User?.Login ?? "", r.SubmittedAt ?? item.CreatedAt, html(r), r.Body, IsBody: false, IsItemAuthor: ByAuthor(r.User), EditCommand: null)
            {
                Action = r.ActionText,
                ReviewKind = r.Kind,
                ReviewLabel = r.State is "APPROVED" or "CHANGES_REQUESTED" ? r.StateText : null,
                Threads = threads,
            });
        }
        // レビューが見つからない行コメント (古い API など) は単独で出す
        var reviewIds = reviews.Select(r => r.Id).ToHashSet();
        foreach (var c in roots.Where(c => c.PullRequestReviewId is not { } id || !reviewIds.Contains(id)))
            others.Add(new(c.User?.Login ?? "", c.CreatedAt, null, "", IsBody: false, IsItemAuthor: ByAuthor(c.User), EditCommand: null)
            {
                Action = L("が行にコメントしました"), ReviewKind = "none", Threads = new[] { Thread(c) },
            });

        // 出来事 (ラベル・担当・クローズなど) もコメントと一緒に時刻の順に並べる
        others.AddRange(TimelineEvents.Build(events, item, dark));
        return others.OrderBy(e => e.At)
            .Prepend(new(item.User?.Login ?? "", item.CreatedAt, html(item), item.Body, IsBody: true, IsItemAuthor: true, EditCommand: "edit:body")).ToList();
    }
}
