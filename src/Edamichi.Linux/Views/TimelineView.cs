using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.GitHub;
using Edamichi.Views;

namespace Edamichi.Linux.Views;

/// <summary>
/// プルリクエスト / Issue の会話: 本文・コメント・レビュー (行コメントのスレッド)・出来事を、GitHub の会話タブと同じ並びで出す。
/// 並びは Edamichi.Core の TimelineBuilder が作り、ここは表示だけ。操作 (編集・返信など) は Command で知らせる。
/// </summary>
public sealed class TimelineView : ScrollViewer
{
    private readonly StackPanel _list = new() { Spacing = 14, Margin = new Thickness(18, 16, 18, 20) };
    private GitHubRepoRef? _repo;

    /// <summary>リンクを押した: アドレス、または画面の中の操作 (edit:body / edit:comment:番号 / reply:番号 / goto:番号 / author:名前 / label:名前)。</summary>
    public event Action<string>? Command;
    /// <summary>画面の中の操作に対応する GitHub のページ (右クリックの「リンクのアドレスをコピー」)。</summary>
    public Func<string, string?>? AddressResolver { get; set; }

    public TimelineView() { Content = _list; }

    private void Raise(string url) => Command?.Invoke(url.StartsWith("edamichi:", StringComparison.Ordinal) ? url["edamichi:".Length..] : url);

    public void Show(GitHubRepoRef repo, IReadOnlyList<TimelineEntry> entries, bool keepScroll)
    {
        _repo = repo;
        var offset = Offset;
        _list.Children.Clear();
        foreach (var e in entries) _list.Children.Add(e.EventHtml != null ? Event(e) : Comment(e));
        if (entries.All(e => e.IsBody || e.EventHtml != null)) _list.Children.Add(new TextBlock { Text = L("コメントはまだありません"), Foreground = Palette.TextDim, FontStyle = FontStyle.Italic });
        Offset = default;
        if (keepScroll) Dispatcher.UIThread.Post(() => Offset = offset, DispatcherPriority.Loaded);
    }

    private LinkText NewText(double size = 13)
    {
        var t = new LinkText { FontSize = size, Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Center, AddressResolver = u => AddressResolver?.Invoke(u["edamichi:".Length..]) };
        t.LinkClicked += Raise;
        return t;
    }

    private static void Author(LinkText t, string login)
    {
        var run = t.Append(login, "edamichi:author:" + Uri.EscapeDataString(login), L($"{login} が作成したものを検索"));
        (run.Foreground, run.FontWeight) = (Palette.Text, FontWeight.SemiBold);
    }

    private static TextBlock Time(DateTimeOffset at)
    {
        var t = Palette.Label(RelativeTime.Format(at), 12, Palette.TextDim);
        ToolTip.SetTip(t, at.LocalDateTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture));
        return t;
    }

    private Control Markdown(string? text, string empty) =>
        string.IsNullOrWhiteSpace(text) ? new TextBlock { Text = empty, Foreground = Palette.TextDim, FontStyle = FontStyle.Italic } : MarkdownText.Create(text, _repo, Raise);

    private static Border Round(string text, IBrush background, IBrush foreground) => new()
    {
        Background = background, CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = foreground },
    };

    // ---- コメント・レビュー

    private Control Comment(TimelineEntry e)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        if (e.ReviewKind is { } kind)
            line.Children.Add(new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = kind switch { "ok" => Palette.GhOpen, "fail" => Palette.GhClosed, _ => Palette.GhDraft },
                Child = Icons.Create(kind switch { "ok" => "check", "fail" => "changes", _ => "issue" }, 10, Brushes.White, 1.6),
            });
        var who = NewText();
        Author(who, e.Author);
        who.Append(" " + (e.Action ?? (e.IsBody ? L("が作成") : L("がコメント"))));
        line.Children.Add(who);
        line.Children.Add(Time(e.At));
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (e.ReviewLabel != null) right.Children.Add(Round(e.ReviewLabel, e.ReviewKind == "ok" ? Palette.GhOpen : Palette.GhClosed, Brushes.White));
        if (e.IsItemAuthor && !e.IsBody) right.Children.Add(Round(L("作成者"), Palette.Bg3, Palette.TextDim));
        if (e.EditCommand is { } edit) right.Children.Add(Palette.LinkButton(L("編集"), () => Command?.Invoke(edit)));
        DockPanel.SetDock(right, Dock.Right);
        var header = new Border
        {
            Background = e.IsBody ? Palette.Of(Palette.Light ? "#DDF4FF" : "#1F2A3B") : Palette.Bg2, CornerRadius = new CornerRadius(6, 6, 0, 0), Padding = new Thickness(14, 0), MinHeight = 34,
            BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Child = new DockPanel { Children = { right, line } },
        };
        var body = new StackPanel { Children = { header } };
        // レビューは、本文が空でも行コメントがあれば本文の欄を出さない
        if (e.ReviewKind == null || !string.IsNullOrWhiteSpace(e.RawText) || e.Threads is not { Count: > 0 })
            body.Children.Add(new Border { Padding = new Thickness(14, 12), Child = Markdown(e.RawText, e.ReviewKind != null ? L("(まとめのコメントなし)") : L("説明はありません")) });
        foreach (var t in e.Threads ?? Array.Empty<ReviewThreadView>()) body.Children.Add(Thread(t));
        return new Border { BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = body };
    }

    /// <summary>行コメントのスレッド: ファイル名と行・差分の抜粋 (最後の 4 行)・コメントと返信。</summary>
    private Control Thread(ReviewThreadView t)
    {
        var file = NewText(12);
        file.FontFamily = Palette.MonoFont;
        file.Append(t.Path, $"edamichi:goto:{t.RootId}", L("変更ファイルで開く"));
        file.Append("  " + t.LineText);
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { file } };
        if (t.Outdated) head.Children.Add(Round(L("古い差分"), Palette.Bg3, Palette.TextDim));
        var body = new StackPanel { Children = { new Border { Background = Palette.Bg2, Padding = new Thickness(12, 5), Child = head } } };
        if (!string.IsNullOrEmpty(t.DiffHunk))
            foreach (var l in t.DiffHunk.Replace("\r\n", "\n").Split('\n').Where(l => !l.StartsWith("@@", StringComparison.Ordinal)).TakeLast(4))
                body.Children.Add(new Border
                {
                    Background = l.StartsWith('+') ? Palette.DiffAddBg : l.StartsWith('-') ? Palette.DiffDelBg : null, Padding = new Thickness(12, 1),
                    Child = new TextBlock { Text = l.Replace("\t", "    "), FontFamily = Palette.MonoFont, FontSize = 12, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis },
                });
        foreach (var c in t.Comments)
        {
            var who = NewText();
            Author(who, c.Author);
            body.Children.Add(new Border
            {
                BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 7, 12, 9),
                Child = new StackPanel { Spacing = 5, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { who, Time(c.At) } }, Markdown(c.RawText, "") } },
            });
        }
        body.Children.Add(new Border { Background = Palette.Bg1, Padding = new Thickness(8, 3), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Palette.LinkButton(L("返信する"), () => Command?.Invoke($"reply:{t.RootId}")) } } });
        return new Border { Margin = new Thickness(14, 2, 14, 14), BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = body };
    }

    // ---- 出来事

    /// <summary>出来事 1 つ (アイコンと 1 行)。文は Core が小さな HTML で作るので、使っているタグだけを読む。</summary>
    private Control Event(TimelineEntry e)
    {
        var (background, stroke) = e.EventKind switch
        {
            "open" => (Palette.GhOpen, Brushes.White), "closed" => (Palette.GhClosed, Brushes.White), "done" or "merged" => (Palette.GhMerged, Brushes.White),
            "draft" => (Palette.GhDraft, (IBrush)Brushes.White), _ => (Palette.Bg2, Palette.TextDim),
        };
        var icon = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = background, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top, Child = Icons.FromData(e.EventIcon!, 13, stroke) };
        DockPanel.SetDock(icon, Dock.Left);
        var text = NewText();
        text.VerticalAlignment = VerticalAlignment.Top;
        text.Margin = new Thickness(0, 4, 0, 0);
        var body = new StackPanel { Children = { text } };
        try { Walk(XElement.Parse("<x>" + e.EventHtml + "</x>", LoadOptions.PreserveWhitespace), text, body, null); }
        catch (XmlException) { text.Append(System.Text.RegularExpressions.Regex.Replace(e.EventHtml!, "<[^>]*>", "")); }   // XML に書けない文字を含むとき
        text.Append("  " + RelativeTime.Format(e.At)).FontSize = 12;
        return new DockPanel { Margin = new Thickness(14, 0, 0, 0), Children = { icon, body } };
    }

    private void Walk(XElement parent, LinkText text, StackPanel body, string? url)
    {
        foreach (var node in parent.Nodes())
        {
            if (node is XText literal) { text.Append(literal.Value, url); continue; }
            if (node is not XElement el) continue;
            var (cls, href) = ((string?)el.Attribute("class"), (string?)el.Attribute("href"));
            switch (el.Name.LocalName)
            {
                case "a" when cls == "label":
                    var label = LabelPill(new GhLabel { Name = el.Value, Color = Rgb((string?)el.Attribute("style")) }, _ => Raise(href!));
                    label.Margin = new Thickness(2, 0);
                    text.Append(label);
                    break;
                case "ul":   // コミットの一覧
                    foreach (var li in el.Elements("li"))
                    {
                        var sha = Palette.Label(li.Element("code")?.Value ?? "", 12, Palette.TextDim);
                        sha.FontFamily = Palette.MonoFont;
                        DockPanel.SetDock(sha, Dock.Right);
                        body.Children.Add(new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { sha, Palette.Label(li.Element("span")?.Value ?? "", 13) } });
                    }
                    break;
                case "a":
                    var link = text.Append(el.Value, href, (string?)el.Attribute("title"));
                    (link.Foreground, link.FontWeight) = (Palette.Text, FontWeight.SemiBold);
                    break;
                default:
                    var run = text.Append(el.Value, url);
                    if (el.Name.LocalName == "code") (run.FontFamily, run.Background) = (Palette.MonoFont, Palette.Bg3);
                    else if (el.Name.LocalName == "del") run.TextDecorations = TextDecorations.Strikethrough;
                    else (run.Foreground, run.FontWeight) = (Palette.Text, FontWeight.SemiBold);
                    break;
            }
        }
    }

    /// <summary>ラベルの札の色 (Core が style に書いた背景の色)。</summary>
    private static string Rgb(string? style)
    {
        var m = System.Text.RegularExpressions.Regex.Match(style ?? "", @"background:rgba?\((\d+),(\d+),(\d+)");
        return !m.Success ? "" : string.Concat(m.Groups.Values.Skip(1).Select(g => int.Parse(g.Value, CultureInfo.InvariantCulture).ToString("x2", CultureInfo.InvariantCulture)));
    }

    /// <summary>ラベル 1 つ (GitHub と同じ色の丸い札)。押すと onClick。</summary>
    public static Border LabelPill(GhLabel label, Action<GhLabel> onClick)
    {
        var (r, g, b) = GhLabelRgb.Parse(label.Color);
        var fg = GhLabelRgb.Foreground(label.Color, !Palette.Light);
        IBrush Tint(byte alpha) => new SolidColorBrush(Color.FromArgb(alpha, r, g, b));
        var pill = new Border
        {
            Background = Tint(Palette.Light ? (byte)255 : (byte)0x2E), BorderBrush = Tint(Palette.Light ? (byte)0 : (byte)0x4D), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(0, 1, 5, 1), Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            Child = new TextBlock { Text = label.Name, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(fg.R, fg.G, fg.B)) },
        };
        ToolTip.SetTip(pill, L($"ラベル「{label.Name}」で絞り込む"));
        // 一覧の行の上でも、行を選ばずに絞り込む
        pill.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(pill).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            onClick(label);
        };
        return pill;
    }
}
