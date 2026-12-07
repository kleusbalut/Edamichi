using System.Globalization;
using System.Net;
using System.Text;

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

/// <summary>
/// GitHub と同じ見た目で表示するための HTML を組み立てる。
/// 本文は GitHub の Markdown API (GFM) の出力をそのまま使い、スタイルは GitHub (Primer) に合わせる。
/// </summary>
public static class MarkdownHtml
{
    public static string Page(string body, bool dark) =>
        "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"color-scheme\" content=\"" + (dark ? "dark" : "light") + "\">" +
        "<style>" + Css(dark) + "</style></head><body>" + body + "</body></html>";

    /// <summary>Markdown の断片 1 つ (プレビュー用)。</summary>
    public static string Fragment(string? html, string? raw, bool dark) =>
        Page("<div class=\"markdown-body solo\">" + Content(html, raw, L("プレビューする内容がありません")) + "</div>", dark);

    /// <summary>GitHub の会話タブのような並び (本文 → コメント)。</summary>
    public static string Timeline(IEnumerable<TimelineEntry> entries, bool dark, string? emptyComments)
    {
        var sb = new StringBuilder("<div class=\"timeline\">");
        int count = 0;
        foreach (var e in entries)
        {
            if (e.EventHtml != null)
            {
                // 出来事: GitHub と同じく、左の線の上にアイコン、その横に 1 行
                sb.Append("<div class=\"event event-").Append(e.EventKind).Append("\"><span class=\"ev-icon\"><svg viewBox=\"0 0 16 16\" width=\"14\" height=\"14\"><path d=\"")
                  .Append(e.EventIcon).Append("\"/></svg></span><div class=\"ev-text\">").Append(e.EventHtml)
                  .Append(" <span class=\"time\" title=\"").Append(e.At.LocalDateTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)).Append("\">")
                  .Append(Esc(RelativeTime.Format(e.At))).Append("</span></div></div>");
                continue;
            }
            if (!e.IsBody) count++;
            bool review = e.ReviewKind != null;
            sb.Append("<div class=\"comment").Append(e.IsBody ? " body-comment" : "").Append(review ? " review review-" + e.ReviewKind : "").Append("\">");
            sb.Append("<div class=\"comment-header\">");
            if (review) sb.Append("<span class=\"review-icon\">").Append(e.ReviewKind switch { "ok" => "✓", "fail" => "±", _ => "💬" }).Append("</span>");
            sb.Append(AuthorLink(e.Author));
            sb.Append("<span>").Append(Esc(e.Action ?? (e.IsBody ? L("が作成") : L("がコメント")))).Append("</span>");
            sb.Append("<span class=\"time\" title=\"").Append(e.At.LocalDateTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)).Append("\">")
              .Append(Esc(RelativeTime.Format(e.At))).Append("</span>");
            sb.Append("<span class=\"spacer\"></span>");
            if (e.ReviewLabel != null) sb.Append("<span class=\"state state-").Append(e.ReviewKind).Append("\">").Append(Esc(e.ReviewLabel)).Append("</span>");
            if (e.IsItemAuthor && !e.IsBody) sb.Append(L("<span class=\"badge\">作成者</span>"));
            if (e.EditCommand != null) sb.Append("<a class=\"edit\" href=\"edamichi:").Append(e.EditCommand).Append(L("\">編集</a>"));
            sb.Append("</div>");
            // レビューは本文が空でも行コメントがあれば本文欄を出さない
            if (!review || !string.IsNullOrWhiteSpace(e.RawText) || e.Threads is not { Count: > 0 })
                sb.Append("<div class=\"markdown-body\">").Append(Content(e.Html, e.RawText, review ? L("(まとめのコメントなし)") : L("説明はありません"))).Append("</div>");
            if (e.Threads is { Count: > 0 })
                foreach (var t in e.Threads) AppendThread(sb, t);
            sb.Append("</div>");
        }
        if (count == 0 && emptyComments != null) sb.Append("<p class=\"none\">").Append(Esc(emptyComments)).Append("</p>");
        sb.Append("</div>");
        return Page(sb.ToString(), dark);
    }

    /// <summary>行コメントのスレッド: ファイル名と行、差分の抜粋 (最後の 4 行)、コメントと返信。</summary>
    private static void AppendThread(StringBuilder sb, ReviewThreadView t)
    {
        sb.Append("<div class=\"thread\"><div class=\"thread-file\"><a href=\"edamichi:goto:").Append(t.RootId).Append(L("\" title=\"変更ファイルで開く\">"))
          .Append(Esc(t.Path)).Append("</a><span class=\"line\">").Append(Esc(t.LineText)).Append("</span>");
        if (t.Outdated) sb.Append(L("<span class=\"badge\">古い差分</span>"));
        sb.Append("</div>");
        if (!string.IsNullOrEmpty(t.DiffHunk))
        {
            var lines = t.DiffHunk.Replace("\r\n", "\n").Split('\n').Where(l => !l.StartsWith("@@", StringComparison.Ordinal)).TakeLast(4);
            sb.Append("<pre class=\"hunk\">");
            foreach (var l in lines)
            {
                var cls = l.StartsWith('+') ? "add" : l.StartsWith('-') ? "del" : "ctx";
                sb.Append("<span class=\"").Append(cls).Append("\">").Append(Esc(l.Length == 0 ? " " : l)).Append("</span>");
            }
            sb.Append("</pre>");
        }
        foreach (var c in t.Comments)
        {
            sb.Append("<div class=\"thread-comment\"><div class=\"thread-head\">").Append(AuthorLink(c.Author))
              .Append("<span class=\"time\" title=\"").Append(c.At.LocalDateTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)).Append("\">")
              .Append(Esc(RelativeTime.Format(c.At))).Append("</span></div>")
              .Append("<div class=\"markdown-body\">").Append(Content(c.Html, c.RawText, "")).Append("</div></div>");
        }
        sb.Append("<div class=\"thread-actions\"><a href=\"edamichi:reply:").Append(t.RootId).Append(L("\">返信する</a></div></div>"));
    }

    private static string Content(string? html, string? raw, string empty)
    {
        if (!string.IsNullOrWhiteSpace(html)) return html!;
        if (!string.IsNullOrWhiteSpace(raw)) return "<pre class=\"raw\">" + Esc(raw!) + "</pre>"; // 変換できなかったときは原文
        return "<p class=\"none\">" + Esc(empty) + "</p>";
    }

    /// <summary>アカウント名: クリックするとその人が作成したものを検索する (edamichi:author:名前)。</summary>
    private static string AuthorLink(string login) => login.Length == 0 ? "" :
        L($"<a class=\"author\" href=\"edamichi:author:{Uri.EscapeDataString(login)}\" title=\"{Esc(login)} が作成したものを検索\">{Esc(login)}</a>");

    private static string Esc(string s) => WebUtility.HtmlEncode(s);

    private static string Css(bool dark)
    {
        // GitHub (Primer) の配色。背景は Edamichi のテーマに合わせる
        var c = dark
            ? new { bg = "#1E1F22", canvas = "#1E1F22", header = "#26282C", border = "#3A3D43", borderMuted = "#30333A", fg = "#E6EDF3", muted = "#9198A1",
                    accent = "#4493F8", codeBg = "rgba(101,108,118,0.2)", pre = "#26282C", subtle = "#232529", badge = "#30333A", mark = "rgba(187,128,9,0.4)" }
            : new { bg = "#FFFFFF", canvas = "#FFFFFF", header = "#F6F8FA", border = "#D1D9E0", borderMuted = "#D8DEE4", fg = "#1F2328", muted = "#59636E",
                    accent = "#0969DA", codeBg = "rgba(129,139,152,0.12)", pre = "#F6F8FA", subtle = "#F6F8FA", badge = "#FFFFFF", mark = "#FFF8C5" };
        return $@"
html,body{{margin:0;background:{c.bg};color:{c.fg}}}
body{{padding:16px 20px 24px;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI','Noto Sans','Yu Gothic UI','Meiryo UI',Helvetica,Arial,sans-serif,'Apple Color Emoji','Segoe UI Emoji';font-size:14px;line-height:1.5;word-wrap:break-word}}
a{{color:{c.accent};text-decoration:none}} a:hover{{text-decoration:underline}}
.timeline{{max-width:none}}
.comment{{border:1px solid {c.border};border-radius:6px;margin:0 0 16px;background:{c.canvas}}}
.body-comment{{border-color:{(dark ? "#2F4A72" : "#B6CEF5")}}}
.body-comment .comment-header{{background:{(dark ? "#1F2A3B" : "#DDF4FF")};border-bottom-color:{(dark ? "#2F4A72" : "#B6CEF5")}}}
.comment-header{{display:flex;align-items:center;gap:6px;padding:8px 16px;background:{c.header};border-bottom:1px solid {c.border};border-radius:6px 6px 0 0;color:{c.muted};font-size:14px}}
.comment-header .author{{color:{c.fg};font-weight:600}}
a.author{{text-decoration:none}} a.author:hover{{text-decoration:underline}}
.comment-header .time{{color:{c.muted}}}
.comment-header .spacer{{flex:1}}
.comment-header .badge{{border:1px solid {c.border};border-radius:2em;padding:0 7px;font-size:12px;font-weight:500;color:{c.muted};background:{c.badge}}}
.comment-header a.edit{{color:{c.muted};font-size:12px;margin-left:8px}} .comment-header a.edit:hover{{color:{c.accent}}}
.none{{color:{c.muted};font-style:italic;margin:4px 2px}}
.event{{display:flex;align-items:flex-start;gap:10px;margin:0 0 14px 16px;padding:2px 0;color:{c.muted};font-size:13.5px;position:relative}}
.event::before{{content:'';position:absolute;left:13px;top:-14px;bottom:-14px;width:2px;background:{c.borderMuted};z-index:0}}
.ev-icon{{flex:0 0 28px;height:28px;border-radius:50%;display:flex;align-items:center;justify-content:center;background:{c.header};border:2px solid {c.bg};position:relative;z-index:1;margin-top:-4px}}
.ev-icon svg{{fill:none;stroke:{c.muted};stroke-width:1.4;stroke-linecap:round;stroke-linejoin:round}}
.event-open .ev-icon{{background:{(dark ? "#238636" : "#1F883D")}}} .event-closed .ev-icon{{background:{(dark ? "#DA3633" : "#CF222E")}}}
.event-done .ev-icon,.event-merged .ev-icon{{background:{(dark ? "#8957E5" : "#8250DF")}}} .event-draft .ev-icon{{background:{(dark ? "#656C76" : "#59636E")}}}
.event-open .ev-icon svg,.event-closed .ev-icon svg,.event-done .ev-icon svg,.event-merged .ev-icon svg,.event-draft .ev-icon svg{{stroke:#fff}}
.ev-text{{flex:1;line-height:20px;padding-top:0}}
.ev-text .author{{color:{c.fg};font-weight:600}}
.ev-text .time{{color:{c.muted};margin-left:2px}}
.ev-text code{{padding:.15em .4em;font-size:85%;background:{c.codeBg};border-radius:6px;font-family:ui-monospace,Consolas,'Cascadia Mono',monospace}}
.ev-text del{{color:{c.muted}}} .ev-text b{{color:{c.fg}}}
.ev-text a.ref{{color:{c.fg};font-weight:600}} .ev-text a.ref .num{{color:{c.muted};font-weight:400}}
a.label{{display:inline-block;padding:0 7px;font-size:12px;font-weight:600;line-height:18px;border-radius:2em;text-decoration:none!important;vertical-align:1px}}
ul.commits{{list-style:none;margin:6px 0 0;padding:0}}
ul.commits li{{display:flex;gap:8px;align-items:center;padding:2px 0;color:{c.fg}}}
ul.commits li .msg{{flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}}
ul.commits li code.sha{{color:{c.muted};background:transparent;padding:0}}
.review-icon{{display:inline-flex;align-items:center;justify-content:center;width:20px;height:20px;border-radius:50%;font-size:12px;background:{c.badge};border:1px solid {c.border};color:{c.muted}}}
.review-ok .review-icon{{background:#1F883D;border-color:#1F883D;color:#fff}} .review-fail .review-icon{{background:#CF222E;border-color:#CF222E;color:#fff}}
.state{{border-radius:2em;padding:0 8px;font-size:12px;font-weight:600;color:#fff;background:#6E7781}}
.state-ok{{background:#1F883D}} .state-fail{{background:#CF222E}}
.thread{{margin:12px 16px 16px;border:1px solid {c.border};border-radius:6px;overflow:hidden}}
.thread-file{{display:flex;gap:8px;align-items:center;padding:6px 12px;background:{c.header};border-bottom:1px solid {c.border};font-family:ui-monospace,Consolas,'Cascadia Mono',monospace;font-size:12px}}
.thread-file a{{color:{c.fg};font-weight:600}} .thread-file .line{{color:{c.muted}}}
.thread-file .badge{{border:1px solid {c.border};border-radius:2em;padding:0 7px;font-size:11px;color:{c.muted};font-family:inherit}}
pre.hunk{{margin:0;padding:4px 0;font-family:ui-monospace,Consolas,'Cascadia Mono',monospace;font-size:12px;line-height:1.5;border-bottom:1px solid {c.border};overflow:auto}}
pre.hunk span{{display:block;padding:0 12px;white-space:pre}}
pre.hunk .add{{background:{(dark ? "rgba(46,160,67,0.15)" : "#DAFBE1")}}} pre.hunk .del{{background:{(dark ? "rgba(248,81,73,0.15)" : "#FFEBE9")}}}
.thread-comment{{padding:8px 12px 0;border-bottom:1px solid {c.borderMuted}}}
.thread-comment .thread-head{{display:flex;gap:6px;color:{c.muted};font-size:13px}} .thread-comment .author{{color:{c.fg};font-weight:600}}
.thread-comment .markdown-body{{padding:4px 0 10px}}
.thread-actions{{padding:6px 12px;background:{c.subtle};font-size:12.5px}}
.markdown-body{{padding:16px;font-size:14px;line-height:1.5}}
.markdown-body.solo{{padding:4px 2px}}
.markdown-body>*:first-child{{margin-top:0!important}} .markdown-body>*:last-child{{margin-bottom:0!important}}
.markdown-body p,.markdown-body blockquote,.markdown-body ul,.markdown-body ol,.markdown-body dl,.markdown-body table,.markdown-body pre,.markdown-body details{{margin-top:0;margin-bottom:16px}}
.markdown-body h1,.markdown-body h2,.markdown-body h3,.markdown-body h4,.markdown-body h5,.markdown-body h6{{margin-top:24px;margin-bottom:16px;font-weight:600;line-height:1.25}}
.markdown-body h1{{font-size:2em;padding-bottom:.3em;border-bottom:1px solid {c.borderMuted}}}
.markdown-body h2{{font-size:1.5em;padding-bottom:.3em;border-bottom:1px solid {c.borderMuted}}}
.markdown-body h3{{font-size:1.25em}} .markdown-body h4{{font-size:1em}} .markdown-body h5{{font-size:.875em}} .markdown-body h6{{font-size:.85em;color:{c.muted}}}
.markdown-body .anchor,.markdown-body .octicon-link{{display:none}}
.markdown-body code,.markdown-body tt{{padding:.2em .4em;margin:0;font-size:85%;white-space:break-spaces;background:{c.codeBg};border-radius:6px;font-family:ui-monospace,SFMono-Regular,'SF Mono',Menlo,Consolas,'Cascadia Mono','BIZ UDGothic',monospace}}
.markdown-body pre{{padding:16px;overflow:auto;font-size:85%;line-height:1.45;background:{c.pre};border-radius:6px}}
.markdown-body pre code{{padding:0;margin:0;background:transparent;white-space:pre;font-size:100%;border:0}}
.markdown-body pre.raw{{white-space:pre-wrap;font-family:inherit;font-size:100%;background:transparent;padding:0}}
.markdown-body blockquote{{margin-left:0;margin-right:0;padding:0 1em;color:{c.muted};border-left:.25em solid {c.border}}}
.markdown-body ul,.markdown-body ol{{padding-left:2em}}
.markdown-body li+li{{margin-top:.25em}} .markdown-body li>p{{margin-top:16px}}
.markdown-body table{{border-spacing:0;border-collapse:collapse;display:block;width:max-content;max-width:100%;overflow:auto}}
.markdown-body th,.markdown-body td{{padding:6px 13px;border:1px solid {c.border}}} .markdown-body th{{font-weight:600}}
.markdown-body tr{{background:{c.canvas};border-top:1px solid {c.borderMuted}}} .markdown-body tr:nth-child(2n){{background:{c.subtle}}}
.markdown-body hr{{height:.25em;padding:0;margin:24px 0;background:{c.border};border:0}}
.markdown-body img{{max-width:100%;box-sizing:content-box;background:transparent}}
.markdown-body .task-list-item{{list-style-type:none}}
.markdown-body .task-list-item input{{margin:0 .2em .25em -1.4em;vertical-align:middle}}
.markdown-body ul.contains-task-list{{padding-left:2em}}
.markdown-body .user-mention,.markdown-body .team-mention{{font-weight:600;color:{c.fg}}}
.markdown-body .issue-link{{font-weight:600}}
.markdown-body kbd{{display:inline-block;padding:3px 5px;font:11px ui-monospace,Consolas,monospace;line-height:10px;color:{c.fg};background:{c.subtle};border:1px solid {c.border};border-bottom-color:{c.borderMuted};border-radius:6px;box-shadow:inset 0 -1px 0 {c.borderMuted}}}
.markdown-body mark{{background:{c.mark};color:{c.fg}}}
.markdown-body details summary{{cursor:pointer}}
.markdown-body .markdown-alert{{padding:8px 16px;margin-bottom:16px;border-left:.25em solid {c.border}}}
.markdown-body .markdown-alert-title{{font-weight:500;display:flex;align-items:center;gap:8px}}
.markdown-body .markdown-alert-note{{border-left-color:#4493F8}} .markdown-body .markdown-alert-tip{{border-left-color:#3FB950}}
.markdown-body .markdown-alert-important{{border-left-color:#AB7DF8}} .markdown-body .markdown-alert-warning{{border-left-color:#D29922}}
.markdown-body .markdown-alert-caution{{border-left-color:#F85149}}
.markdown-body svg.octicon{{fill:currentColor;vertical-align:text-bottom}}
::-webkit-scrollbar{{width:10px;height:10px}} ::-webkit-scrollbar-thumb{{background:{(dark ? "#4A4E55" : "#C5C9CF")};border-radius:5px;border:2px solid {c.bg}}}
";
    }
}
