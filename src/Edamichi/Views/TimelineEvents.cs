using System.Net;
using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>
/// 会話に出す出来事 (GitHub の会話タブで、コメントの間に 1 行で出るもの) を組み立てる。
/// ラベル・担当・レビューの依頼・クローズ / 再オープン・マージ・タイトルの変更・参照・コミット・ブランチの操作・下書き。
/// コメントとレビューは別に出すので、ここでは扱わない。
/// </summary>
public static class TimelineEvents
{
    // GitHub (octicons) に近い形のアイコン (16x16、線で描く)
    private const string Tag = "M2,2.5 H7.8 L13.8,8.5 L8.5,13.8 L2.5,7.8 V2.5 Z M5.4,5.4 A0.7,0.7 0 1 1 5.4,5.41";
    private const string Person = "M8,2 A2.8,2.8 0 1 1 7.99,2 Z M2.5,14 C2.5,10.8 5,9.5 8,9.5 C11,9.5 13.5,10.8 13.5,14";
    private const string Eye = "M1.5,8 C3,5 5.3,3.5 8,3.5 C10.7,3.5 13,5 14.5,8 C13,11 10.7,12.5 8,12.5 C5.3,12.5 3,11 1.5,8 Z M8,6.2 A1.8,1.8 0 1 1 7.99,6.2 Z";
    private const string Commit = "M1,8 H5 M11,8 H15 M8,5 A3,3 0 1 1 7.99,5 Z";
    private const string Pencil = "M10.5,2.5 L13.5,5.5 L5.5,13.5 H2.5 V10.5 Z M9,4 L12,7";
    private const string Link = "M7,9 L9,7 M6.2,4.8 L7.6,3.4 C8.8,2.2 10.7,2.2 11.9,3.4 L12.6,4.1 C13.8,5.3 13.8,7.2 12.6,8.4 L11.2,9.8 M9.8,11.2 L8.4,12.6 C7.2,13.8 5.3,13.8 4.1,12.6 L3.4,11.9 C2.2,10.7 2.2,8.8 3.4,7.6 L4.8,6.2";
    private const string Branch = "M4,1.5 A1.6,1.6 0 1 1 4,4.7 A1.6,1.6 0 1 1 4,1.5 Z M4,11.3 A1.6,1.6 0 1 1 4,14.5 A1.6,1.6 0 1 1 4,11.3 Z M12,1.5 A1.6,1.6 0 1 1 12,4.7 A1.6,1.6 0 1 1 12,1.5 Z M4,4.7 L4,11.3 M12,4.7 C12,8.5 4,7.5 4,11.3";
    private const string Merge = "M4,1.5 A1.6,1.6 0 1 1 4,4.7 A1.6,1.6 0 1 1 4,1.5 Z M4,11.3 A1.6,1.6 0 1 1 4,14.5 A1.6,1.6 0 1 1 4,11.3 Z M12,6.4 A1.6,1.6 0 1 1 12,9.6 A1.6,1.6 0 1 1 12,6.4 Z M4,4.7 L4,11.3 M4,4.7 C4,7.5 7,8 10.4,8";
    private const string IssueClosed = "M8,1.5 A6.5,6.5 0 1 1 7.99,1.5 Z M5,8.3 L7.1,10.4 L11,6.1";
    private const string IssueOpen = "M8,1.5 A6.5,6.5 0 1 1 7.99,1.5 Z M8,6.9 A1.1,1.1 0 1 1 7.99,6.9 Z";
    private const string PrClosed = "M4,1.5 A1.6,1.6 0 1 1 4,4.7 A1.6,1.6 0 1 1 4,1.5 Z M4,11.3 A1.6,1.6 0 1 1 4,14.5 A1.6,1.6 0 1 1 4,11.3 Z M12,11.3 A1.6,1.6 0 1 1 12,14.5 A1.6,1.6 0 1 1 12,11.3 Z M4,4.7 L4,11.3 M12,11.3 L12,8 M10.3,2 L13.7,5.4 M13.7,2 L10.3,5.4";
    private const string Milestone = "M8,1.5 V14.5 M3,3.5 H11 L13,5.5 L11,7.5 H3 Z";
    private const string Draft = "M8,1.5 A6.5,6.5 0 1 1 7.99,1.5 Z M5,8 H11";

    private static string Esc(string s) => WebUtility.HtmlEncode(s);
    private static string User(GhUser? u) => u?.Login is { Length: > 0 } l
        ? L($"<a class=\"author\" href=\"edamichi:author:{Uri.EscapeDataString(l)}\" title=\"{Esc(l)} が作成したものを検索\">{Esc(l)}</a>")
        : L("<span class=\"author\">(不明)</span>");
    private static string Code(string s) => "<code>" + Esc(s) + "</code>";
    private static string Short(string? sha) => sha is { Length: >= 7 } ? sha[..7] : sha ?? "";

    /// <summary>ラベル (GitHub と同じ色の札。クリックでそのラベルに絞り込む: edamichi:label:名前)。</summary>
    public static string LabelPill(GhLabel l, bool dark)
    {
        var c = GhLabelColors.Parse(l.Color);
        string rgb = $"{c.R},{c.G},{c.B}";
        string style;
        if (dark)
        {
            var fg = ((System.Windows.Media.SolidColorBrush)GhLabelColors.Foreground(l.Color, true)).Color;
            style = $"background:rgba({rgb},0.18);border:1px solid rgba({rgb},0.3);color:rgb({fg.R},{fg.G},{fg.B})";
        }
        else
        {
            var fg = ((System.Windows.Media.SolidColorBrush)GhLabelColors.Foreground(l.Color, false)).Color;
            style = $"background:rgb({rgb});border:1px solid transparent;color:rgb({fg.R},{fg.G},{fg.B})";
        }
        return L($"<a class=\"label\" href=\"edamichi:label:{Uri.EscapeDataString(l.Name)}\" style=\"{style}\" title=\"ラベル「{Esc(l.Name)}」で絞り込む\">{Esc(l.Name)}</a>");
    }

    /// <summary>出来事を会話の行にする (コミットは続けて行ったものを 1 つにまとめる)。出さない種類は飛ばす。</summary>
    public static List<TimelineEntry> Build(IEnumerable<GhTimelineEvent> events, GhItem item, bool dark)
    {
        var list = new List<TimelineEntry>();
        List<GhTimelineEvent>? commits = null;
        void FlushCommits()
        {
            if (commits == null) return;
            var first = commits[0];
            var by = commits.Select(c => c.Author?.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "";
            var lines = string.Join("", commits.Select(c =>
                $"<li><span class=\"msg\">{Esc(FirstLine(c.Message))}</span><code class=\"sha\">{Esc(Short(c.Sha))}</code></li>"));
            var head = L($"<span class=\"author\">{Esc(by)}</span> が {commits.Count} 件のコミットを追加しました");
            list.Add(Entry(first.At, "commit", Commit, head + $"<ul class=\"commits\">{lines}</ul>"));
            commits = null;
        }
        foreach (var e in events)
        {
            if (e.Event == "committed")
            {
                (commits ??= new()).Add(e);
                continue;
            }
            var html = Describe(e, item, dark);
            if (html == null) continue;
            FlushCommits();
            list.Add(Entry(e.At, html.Value.Kind, html.Value.Icon, html.Value.Text));
        }
        FlushCommits();
        return list;
    }

    private static TimelineEntry Entry(DateTimeOffset? at, string kind, string icon, string html) =>
        new("", at ?? DateTimeOffset.MinValue, null, null, IsBody: false, IsItemAuthor: false, EditCommand: null)
        {
            EventKind = kind,
            EventIcon = icon,
            EventHtml = html,
        };

    private static string FirstLine(string? s) => (s ?? "").Replace("\r\n", "\n").Split('\n')[0];

    private static (string Kind, string Icon, string Text)? Describe(GhTimelineEvent e, GhItem item, bool dark)
    {
        var who = User(e.Actor);
        switch (e.Event)
        {
            case "labeled" when e.Label != null:
                return ("", Tag, L($"{who} がラベル {LabelPill(e.Label, dark)} を追加しました"));
            case "unlabeled" when e.Label != null:
                return ("", Tag, L($"{who} がラベル {LabelPill(e.Label, dark)} を外しました"));
            case "assigned" when e.Assignee != null:
                return ("", Person, e.Assignee.Login == e.Actor?.Login ? L($"{who} が自分を担当にしました") : L($"{who} が {User(e.Assignee)} を担当にしました"));
            case "unassigned" when e.Assignee != null:
                return ("", Person, e.Assignee.Login == e.Actor?.Login ? L($"{who} が担当から外れました") : L($"{who} が {User(e.Assignee)} を担当から外しました"));
            case "review_requested":
                return ("", Eye, L($"{who} が {ReviewTarget(e)} にレビューを依頼しました"));
            case "review_request_removed":
                return ("", Eye, L($"{who} が {ReviewTarget(e)} へのレビューの依頼を取り消しました"));
            case "closed":
                if (item.IsPull)
                    return item.IsMerged ? null : ("closed", PrClosed, L($"{who} がクローズしました"));   // マージしたときの closed は merged で出す
                return e.StateReason == "not_planned"
                    ? ("draft", IssueClosed, L($"{who} が「対応しない」としてクローズしました"))
                    : ("done", IssueClosed, e.CommitId != null ? L($"{who} がコミット {Code(Short(e.CommitId))} でクローズしました") : L($"{who} がクローズしました"));
            case "reopened":
                return ("open", IssueOpen, L($"{who} が再オープンしました"));
            case "merged":
                return ("merged", Merge, L($"{who} がコミット {Code(Short(e.CommitId))} を {Code(item.Base?.Ref ?? "")} にマージしました"));
            case "renamed" when e.Rename != null:
                return ("", Pencil, L($"{who} がタイトルを <del>{Esc(e.Rename.From)}</del> から <b>{Esc(e.Rename.To)}</b> に変えました"));
            case "cross-referenced" when e.Source?.Issue is { } src:
            {
                var where = src.Repository?.FullName is { Length: > 0 } repo && !src.HtmlUrl.Contains("/" + RepoOf(item) + "/") ? repo : "";
                var link = $"<a href=\"{Esc(src.HtmlUrl)}\" class=\"ref\">{Esc(src.Title)} <span class=\"num\">{Esc(where)}#{src.Number}</span></a>";
                return ("", Link, L($"{who} が {link} からこの{(item.IsPull ? L("プルリクエスト") : " Issue ")}に言及しました"));
            }
            case "referenced" when e.CommitId != null:
                return ("", Commit, L($"{who} がコミット {Code(Short(e.CommitId))} でこの{(item.IsPull ? L("プルリクエスト") : " Issue ")}に言及しました"));
            case "head_ref_force_pushed":
                return ("", Branch, L($"{who} が {Code(item.Head?.Ref ?? "")} ブランチを強制プッシュしました"));
            case "head_ref_deleted":
                return ("", Branch, L($"{who} が {Code(item.Head?.Ref ?? "")} ブランチを削除しました"));
            case "head_ref_restored":
                return ("", Branch, L($"{who} が {Code(item.Head?.Ref ?? "")} ブランチを復元しました"));
            case "base_ref_changed":
                return ("", Branch, L($"{who} が取り込み先のブランチを変えました"));
            case "convert_to_draft":
                return ("draft", Draft, L($"{who} が下書きに戻しました"));
            case "ready_for_review":
                return ("open", Eye, L($"{who} がレビューできる状態にしました (Ready for review)"));
            case "milestoned" when e.Milestone != null:
                return ("", Milestone, L($"{who} がマイルストーン <b>{Esc(e.Milestone.Title)}</b> に追加しました"));
            case "demilestoned" when e.Milestone != null:
                return ("", Milestone, L($"{who} がマイルストーン <b>{Esc(e.Milestone.Title)}</b> から外しました"));
            case "locked":
                return ("", Pencil, L($"{who} が会話をロックしました"));
            case "unlocked":
                return ("", Pencil, L($"{who} が会話のロックを外しました"));
            default:
                return null;   // commented / reviewed (別に出す)、subscribed / mentioned など (GitHub でも出ない)
        }
    }

    private static string ReviewTarget(GhTimelineEvent e) =>
        e.RequestedReviewer != null ? User(e.RequestedReviewer) : e.RequestedTeam != null ? "<b>" + Esc(e.RequestedTeam.Name) + "</b>" : "";

    private static string RepoOf(GhItem item)
    {
        // https://github.com/owner/repo/pull/12 → owner/repo
        var parts = item.HtmlUrl.Split('/');
        return parts.Length >= 5 ? parts[3] + "/" + parts[4] : "";
    }
}
