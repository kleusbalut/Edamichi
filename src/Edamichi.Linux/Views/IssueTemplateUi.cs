using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.GitHub;

namespace Edamichi.Linux.Views;

/// <summary>Issue テンプレートの選択画面。</summary>
public static class IssueTemplateUi
{
    /// <summary>テンプレートを選ぶ (GitHub の「New issue」の画面と同じ並び)。Ok = false ならキャンセル、Template = null なら空の Issue。</summary>
    public static async Task<(bool Ok, IssueTemplate? Template)> ChooseAsync(MainWindow owner, IssueTemplateSet set)
    {
        var d = new Dialog(L("Issue を作成 — テンプレートを選択"), L("次へ"), 640);
        d.AddText(L($"テンプレート: {set.Source}"), dim: true);
        var options = set.Templates.Select(t => (t.Name, t.About + (t.IsForm ? L("  (入力フォーム)") : ""))).ToList();
        if (set.BlankIssuesEnabled) options.Add((L("空の Issue"), L("テンプレートを使わずに書きます")));
        Func<int> choice = () => -1;
        if (options.Count > 0) choice = d.AddRadios(options, 0, translate: false);
        else
        {
            d.AddText(L("このリポジトリでは、下の窓口から問い合わせるように設定されています (テンプレートを使わない Issue は作成できません)。"));
            d.OkButton.IsEnabled = false;
        }
        if (set.ContactLinks.Count > 0) d.AddLabel(L("そのほかの窓口 (ブラウザで開きます)"));
        foreach (var link in set.ContactLinks)
        {
            var b = Palette.LinkButton("↗ " + link.Name, () => _ = owner.OpenUrlAsync(link.Url), link.Url);
            b.HorizontalAlignment = HorizontalAlignment.Left;
            d.Add(b);
            if (link.About.Length > 0) d.AddText(link.About, dim: true).Margin = new Thickness(18, 0, 0, 8);
        }
        if (!await d.ShowAsync(owner)) return (false, null);
        int i = choice();
        return (true, i >= 0 && i < set.Templates.Count ? set.Templates[i] : null);
    }

    /// <summary>本文のプレビュー。</summary>
    public static async Task ShowPreviewAsync(Window owner, string markdown, GitHubRepoRef repo)
    {
        var d = new Dialog(L("本文のプレビュー"), L("閉じる"), 760);
        d.CancelButton.IsVisible = false;
        d.Add(new ScrollViewer { MaxHeight = 460, Content = MarkdownText.Create(markdown, repo, url => _ = MainWindow.OpenUrlAsync(d, url)) });
        await d.ShowAsync(owner);
    }
}

/// <summary>Issue フォーム (.yml) の入力欄を並べ、入力から本文を組み立てる。</summary>
public sealed class IssueFormEditor
{
    private readonly IReadOnlyList<IssueFormField> _fields;
    private readonly Dictionary<int, Func<object>> _getters = new();

    public IssueFormEditor(IReadOnlyList<IssueFormField> fields)
    {
        _fields = fields;
        for (int i = 0; i < fields.Count; i++) AddField(i, fields[i]);
    }

    public StackPanel Panel { get; } = new() { Margin = new Thickness(0, 0, 14, 0) };

    private Dictionary<int, object> Values() => _getters.ToDictionary(g => g.Key, g => g.Value());
    public string ComposeBody() => IssueTemplateParser.ComposeBody(_fields, Values());
    public string? Validate() => IssueTemplateParser.Validate(_fields, Values());

    private void AddHeader(IssueFormField f)
    {
        var tb = new TextBlock { FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        tb.Inlines!.Add(new Run(f.Label));
        if (f.Required) tb.Inlines.Add(new Run(" *") { Foreground = Palette.StDeleted });
        Panel.Children.Add(tb);
        if (f.Description != null)
            Panel.Children.Add(new TextBlock { Text = f.Description, Foreground = Palette.TextDim, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
    }

    private static CheckBox Check(string text, bool on) => new() { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = on, Margin = new Thickness(0, 0, 14, 2) };

    private void AddField(int index, IssueFormField f)
    {
        switch (f.Type)
        {
            case "markdown":
                // 説明文 (本文には入らない)。Markdown の記号は簡単に取り除いて表示する
                var text = Regex.Replace(f.Value ?? "", @"(\*\*|__|^#+\s*)", "", RegexOptions.Multiline).Trim();
                Panel.Children.Add(new Border
                {
                    Background = Palette.Bg2, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 6), Margin = new Thickness(0, 2, 0, 10),
                    Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Palette.TextDim },
                });
                break;

            case "input":
            case "textarea":
                AddHeader(f);
                var box = new TextBox { Text = f.Value ?? "", PlaceholderText = f.Placeholder, Margin = new Thickness(0, 0, 0, 12) };
                if (f.Type == "textarea")
                {
                    (box.AcceptsReturn, box.TextWrapping, box.Height, box.VerticalContentAlignment) = (true, TextWrapping.Wrap, f.Render != null ? 110 : 90, VerticalAlignment.Top);
                    if (f.Render != null)
                    {
                        box.FontFamily = Palette.MonoFont;
                        ToolTip.SetTip(box, L($"入力はコードブロック ({f.Render}) として送られます。Markdown の記号は不要です"));
                    }
                }
                Panel.Children.Add(box);
                _getters[index] = () => box.Text ?? "";
                break;

            case "dropdown" when f.Multiple:
                AddHeader(f);
                var checks = f.Options.Select((o, k) => Check(o, f.Default == k)).ToList();
                var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
                wrap.Children.AddRange(checks);
                Panel.Children.Add(wrap);
                _getters[index] = () => string.Join(", ", f.Options.Where((_, k) => checks[k].IsChecked == true));
                break;

            case "dropdown":
                AddHeader(f);
                var combo = new ComboBox { ItemsSource = f.Options, MinWidth = 260, SelectedIndex = f.Default is { } def && def < f.Options.Count ? def : -1, Margin = new Thickness(0, 0, 0, 12) };
                Panel.Children.Add(combo);
                _getters[index] = () => combo.SelectedItem as string ?? "";
                break;

            case "checkboxes":
                AddHeader(f);
                var boxes = f.Checks.Select(c => Check(c.Label + (c.Required ? " *" : ""), false)).ToList();
                for (int i = 0; i < boxes.Count; i++) if (f.Checks[i].Required) ToolTip.SetTip(boxes[i], L("必須 — チェックしないと作成できません"));
                Panel.Children.AddRange(boxes);
                Panel.Children.Add(new Border { Height = 8 });
                _getters[index] = () => (IReadOnlyList<bool>)boxes.Select(b => b.IsChecked == true).ToList();
                break;
        }
    }
}
