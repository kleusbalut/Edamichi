using System.Net;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.GitHub;
using Markdig;
using Markdig.Extensions.Alerts;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Edamichi.Linux.Views;

/// <summary>
/// Markdown を Avalonia の部品にして表示する (見出し・一覧・タスク・表・コード・引用・注意書き・リンク)。
/// Windows 版は GitHub で HTML に変換して WebView2 で表示するが、この版にはブラウザの部品がないので、手元で解析して GitHub に近い見た目にする。
/// 画像は読み込まず、リンクとして出す。
/// </summary>
public sealed class MarkdownText
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseEmphasisExtras().UsePipeTables().UseTaskLists().UseAutoLinks().UseAlertBlocks().UseEmojiAndSmiley(enableSmileys: false).Build();

    private static readonly Regex Mention = new(@"(?<![\w/`])(?:#(?<n>\d+)\b|@(?<u>[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?))", RegexOptions.Compiled);
    private static readonly Regex Comment = new("<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex Img = new("<img\\b[^>]*>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Tag = new("</?[A-Za-z][^>]*>", RegexOptions.Compiled);
    private static readonly Regex Break = new("<br\\s*/?>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly GitHubRepoRef? _repo;
    private readonly Action<string> _open;

    private MarkdownText(GitHubRepoRef? repo, Action<string> open) { _repo = repo; _open = open; }

    /// <param name="repo">#番号 と @名前 のリンク先 (null ならリンクにしない)。</param>
    /// <param name="open">リンクを押した。</param>
    public static Control Create(string markdown, GitHubRepoRef? repo, Action<string> open)
    {
        var doc = Markdown.Parse(Comment.Replace(markdown, ""), Pipeline);
        return new MarkdownText(repo, open).Blocks(doc, 0);
    }

    private StackPanel Blocks(ContainerBlock container, int depth)
    {
        var panel = new StackPanel { Spacing = 10 };
        foreach (var b in container)
            if (Block(b, depth) is { } c) panel.Children.Add(c);
        return panel;
    }

    private LinkText NewText(double size = 13.5)
    {
        var t = new LinkText { FontSize = size, LineHeight = Math.Round(size * 1.55) };
        t.LinkClicked += _open;
        return t;
    }

    private Control? Block(Block block, int depth)
    {
        if (depth > 12) return null;   // 深すぎる入れ子 (壊れた入力)
        switch (block)
        {
            case HeadingBlock h:
            {
                var t = NewText(h.Level switch { 1 => 22, 2 => 18, 3 => 15.5, _ => 13.5 });
                t.FontWeight = FontWeight.SemiBold;
                Inlines(t, h.Inline, default);
                if (h.Level > 2) return new Border { Margin = new Thickness(0, 4, 0, 0), Child = t };
                return new Border { BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, 4), Margin = new Thickness(0, 6, 0, 0), Child = t };
            }
            case ParagraphBlock p:
            {
                var t = NewText();
                Inlines(t, p.Inline, default);
                return t.IsEmpty ? null : t;
            }
            case ListBlock list: return List(list, depth);
            case CodeBlock code: return Code(code.Lines.ToString());
            case AlertBlock alert:
            {
                var (label, color) = alert.Kind.ToString().ToUpperInvariant() switch
                {
                    "TIP" => (L("ヒント"), Palette.GhOpenFg), "IMPORTANT" => (L("重要"), Palette.GhDoneFg), "WARNING" => (L("警告"), Palette.StModified),
                    "CAUTION" => (L("注意"), Palette.StDeleted), _ => (L("メモ"), Palette.Accent),
                };
                var body = Blocks(alert, depth + 1);
                body.Children.Insert(0, new TextBlock { Text = label, Foreground = color, FontWeight = FontWeight.SemiBold });
                return Quote(body, color);
            }
            case QuoteBlock quote:
            {
                var body = Blocks(quote, depth + 1);
                body.Opacity = 0.75;
                return Quote(body, Palette.BorderBrush);
            }
            case Table table: return TableOf(table);
            case ThematicBreakBlock: return new Border { Height = 2, Background = Palette.BorderBrush, Margin = new Thickness(0, 6) };
            case HtmlBlock html:
            {
                var t = NewText();
                Html(t, html.Lines.ToString().Trim(), default);
                return t.IsEmpty ? null : t;
            }
            case LinkReferenceDefinitionGroup: return null;
            case ContainerBlock c: return Blocks(c, depth + 1);
            default: return null;
        }
    }

    private static Border Quote(Control body, IBrush color) => new() { BorderBrush = color, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 2, 0, 2), Child = body };

    /// <summary>コードの枠 (長い行は横にスクロールする)。</summary>
    internal static Border Code(string text) => new()
    {
        Background = Palette.Bg2, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10),
        Child = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new SelectableTextBlock { Text = text.TrimEnd().Replace("\t", "    "), FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = Palette.Text },
        },
    };

    private StackPanel List(ListBlock list, int depth)
    {
        var panel = new StackPanel { Spacing = 4 };
        int number = int.TryParse(list.OrderedStart, out var s) ? s : 1;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var task = (item.FirstOrDefault() as ParagraphBlock)?.Inline?.FirstChild as TaskList;
            Control mark = task != null
                ? new CheckBox { IsChecked = task.Checked, IsEnabled = false, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right }
                : new TextBlock { Text = list.IsOrdered ? $"{number++}." : "•", FontSize = 13.5, LineHeight = 21, Foreground = Palette.Text, HorizontalAlignment = HorizontalAlignment.Right };
            var gutter = new Border { Width = list.IsOrdered ? 24 : 20, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top, Child = mark };
            DockPanel.SetDock(gutter, Dock.Left);
            var body = Blocks(item, depth + 1);
            body.Spacing = 4;
            panel.Children.Add(new DockPanel { Children = { gutter, body } });
        }
        return panel;
    }

    private Control TableOf(Table table)
    {
        var grid = new Grid();
        int columns = table.OfType<TableRow>().Select(r => r.Count).DefaultIfEmpty(0).Max();
        for (int i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        int row = 0;
        foreach (var r in table.OfType<TableRow>())
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int col = 0; col < r.Count; col++)
            {
                var t = NewText(13);
                t.MaxWidth = 420;
                if (r.IsHeader) t.FontWeight = FontWeight.SemiBold;
                foreach (var p in ((TableCell)r[col]).OfType<ParagraphBlock>()) Inlines(t, p.Inline, default);
                var cell = new Border
                {
                    BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(col == 0 ? 1 : 0, row == 0 ? 1 : 0, 1, 1), Padding = new Thickness(12, 5),
                    Background = row % 2 == 0 && row > 0 ? Palette.Bg1 : null, Child = t,
                };
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, col);
                grid.Children.Add(cell);
            }
            row++;
        }
        return new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid, HorizontalAlignment = HorizontalAlignment.Left };
    }

    private readonly record struct Look(bool Bold, bool Italic, bool Strike, bool Code, string? Url, string? Tip);

    private static void Add(LinkText t, string text, Look look)
    {
        if (text.Length == 0) return;
        var run = t.Append(text, look.Url, look.Tip);
        if (look.Bold) run.FontWeight = FontWeight.SemiBold;
        if (look.Italic) run.FontStyle = FontStyle.Italic;
        if (look.Strike) run.TextDecorations = TextDecorations.Strikethrough;
        if (look.Code) (run.FontFamily, run.Background, run.FontSize) = (Palette.MonoFont, Palette.Bg3, t.FontSize * 0.9);
    }

    private void Inlines(LinkText t, ContainerInline? container, Look look)
    {
        if (container == null) return;
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline lit: Literal(t, lit.Content.ToString(), look); break;
                case CodeInline code: Add(t, code.Content, look with { Code = true }); break;
                case LineBreakInline: Add(t, "\n", look); break;   // GitHub のコメントでは、改行はそのまま改行になる
                case HtmlEntityInline entity: Add(t, entity.Transcoded.ToString(), look); break;
                case AutolinkInline auto: Add(t, auto.Url, look with { Url = auto.IsEmail ? null : auto.Url }); break;
                case HtmlInline html: Html(t, html.Tag, look); break;
                case TaskList: break;   // 印は一覧のほうで出す
                case LinkInline { IsImage: true } img: Image(t, img.FirstChild is LiteralInline alt ? alt.Content.ToString() : "", img.Url, look); break;
                case LinkInline link: Inlines(t, link, look with { Url = Resolve(link.Url), Tip = link.Title is { Length: > 0 } title ? title : null }); break;
                case EmphasisInline e: Inlines(t, e, e.DelimiterChar == '~' ? look with { Strike = true } : e.DelimiterCount >= 2 ? look with { Bold = true } : look with { Italic = true }); break;
                case ContainerInline c: Inlines(t, c, look); break;
            }
        }
    }

    /// <summary>文字: #番号 と @名前 をリンクにする。</summary>
    private void Literal(LinkText t, string text, Look look)
    {
        int at = 0;
        if (_repo != null && look.Url == null)
            foreach (Match m in Mention.Matches(text))
            {
                Add(t, text[at..m.Index], look);
                var url = m.Groups["n"].Success ? $"{_repo.WebUrl}/issues/{m.Groups["n"].Value}" : _repo.UserUrl(m.Groups["u"].Value);
                Add(t, m.Value, look with { Url = url, Bold = true });
                at = m.Index + m.Length;
            }
        Add(t, text[at..], look);
    }

    /// <summary>リンク先 (http / https だけ。リポジトリの中の相対パスは、GitHub のページにする)。</summary>
    private string? Resolve(string? url)
    {
        if (string.IsNullOrEmpty(url) || url[0] == '#') return null;
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme != "file") return u.Scheme is "http" or "https" ? url : null;
        return _repo == null ? null : url[0] == '/' ? $"https://{_repo.Host}{url}" : $"{_repo.WebUrl}/blob/HEAD/{url}";
    }

    private void Image(LinkText t, string alt, string? url, Look look) =>
        Add(t, L($"[画像: {(alt.Length > 0 ? alt : url)}]"), look with { Url = look.Url ?? Resolve(url) });

    /// <summary>HTML: 改行と画像だけを見て、ほかのタグは取り除いて文字を出す。</summary>
    private void Html(LinkText t, string html, Look look)
    {
        html = Break.Replace(html, "\n");
        int at = 0;
        void Plain(string s) => Add(t, WebUtility.HtmlDecode(Tag.Replace(s, "")), look);
        foreach (Match m in Img.Matches(html))
        {
            Plain(html[at..m.Index]);
            string Attribute(string name) => WebUtility.HtmlDecode(Regex.Match(m.Value, name + "\\s*=\\s*[\"']([^\"']*)", RegexOptions.IgnoreCase).Groups[1].Value);
            Image(t, Attribute("alt"), Attribute("src"), look);
            at = m.Index + m.Length;
        }
        Plain(html[at..]);
    }
}
