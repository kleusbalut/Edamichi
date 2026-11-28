using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>Issue テンプレートの選択画面と、Issue フォーム (.yml) の入力欄。</summary>
public static class IssueTemplateUi
{
    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    /// <summary>
    /// テンプレートを選ぶ (GitHub の「New issue」の画面と同じ並び)。
    /// 戻り値: Ok = false ならキャンセル、Template = null なら空の Issue。
    /// </summary>
    public static async Task<(bool Ok, IssueTemplate? Template)> ChooseAsync(Window? owner, IssueTemplateSet set, Func<Window, Task<bool>> show)
    {
        var d = new PromptDialog(owner, L("Issue を作成 — テンプレートを選択"), L("次へ"), width: 640);
        d.AddText(L($"テンプレート: {set.Source}"), dim: true);
        var options = set.Templates.Select(t => (t.Name, (t.About.Length > 0 ? t.About : "") + (t.IsForm ? L("  (入力フォーム)") : ""))).ToList();
        if (set.BlankIssuesEnabled) options.Add((L("空の Issue"), L("テンプレートを使わずに書きます")));
        Func<int>? choice = null;
        if (options.Count > 0) choice = d.AddRadios(options, 0, translate: false);
        else
        {
            d.AddText(L("このリポジトリでは、下の窓口から問い合わせるように設定されています (テンプレートを使わない Issue は作成できません)。"));
            d.OkButton.IsEnabled = false;
        }

        if (set.ContactLinks.Count > 0)
        {
            d.AddText(L("そのほかの窓口 (ブラウザで開きます)"), dim: true).Margin = new Thickness(0, 8, 0, 4);
            foreach (var link in set.ContactLinks)
            {
                var sp = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                var b = new Button
                {
                    Content = "↗ " + link.Name,
                    Style = (Style)Application.Current.FindResource("LinkButton"),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    ToolTip = link.Url,
                };
                b.Click += (_, _) => GitHubView.OpenUrl(link.Url);
                sp.Children.Add(b);
                if (link.About.Length > 0)
                    sp.Children.Add(new TextBlock { Text = link.About, Foreground = Res("TextDim"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 2, 0, 0) });
                d.AddElement(sp);
            }
        }
        if (!await show(d) || choice == null) return (false, null);
        int i = choice();
        return (true, i >= 0 && i < set.Templates.Count ? set.Templates[i] : null);
    }

    /// <summary>本文のプレビュー (GitHub と同じ表示)。</summary>
    public static async Task ShowPreviewAsync(Window? owner, string markdown, Func<string, Task<string>> render)
    {
        var d = new PromptDialog(owner, L("本文のプレビュー"), L("閉じる"), width: 760);
        var view = new MarkdownView { Height = 440 };
        d.AddElement(view);
        d.Loaded += async (_, _) =>
        {
            string? html = null;
            try { html = await render(markdown); } catch (GitHubException) { }
            await view.ShowAsync(MarkdownHtml.Fragment(html, markdown, App.IsDark));
        };
        d.ShowDialog();
        await Task.CompletedTask;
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
        Panel = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        for (int i = 0; i < fields.Count; i++) AddField(i, fields[i]);
    }

    public StackPanel Panel { get; }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public Dictionary<int, object> Values() => _getters.ToDictionary(g => g.Key, g => g.Value());
    public string ComposeBody() => IssueTemplateParser.ComposeBody(_fields, Values());
    public string? Validate() => IssueTemplateParser.Validate(_fields, Values());

    private void AddHeader(IssueFormField f)
    {
        var tb = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 2) };
        tb.Inlines.Add(new System.Windows.Documents.Run(f.Label));
        if (f.Required) tb.Inlines.Add(new System.Windows.Documents.Run(" *") { Foreground = Res("St.Deleted"), ToolTip = L("必須") });
        Panel.Children.Add(tb);
        if (f.Description != null)
            Panel.Children.Add(new TextBlock { Text = f.Description, Foreground = Res("TextDim"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) });
    }

    private void AddField(int index, IssueFormField f)
    {
        switch (f.Type)
        {
            case "markdown":
                // 説明文 (本文には入らない)。Markdown の記号は簡単に取り除いて表示する
                var text = System.Text.RegularExpressions.Regex.Replace(f.Value ?? "", @"(\*\*|__|^#+\s*)", "", System.Text.RegularExpressions.RegexOptions.Multiline).Trim();
                Panel.Children.Add(new Border
                {
                    Background = Res("Bg2"), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 2, 0, 10),
                    Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Res("TextDim") },
                });
                break;

            case "input":
            case "textarea":
                AddHeader(f);
                var box = new TextBox
                {
                    Text = f.Value ?? "",
                    Tag = f.Placeholder,
                    Margin = new Thickness(0, 0, 0, 12),
                };
                if (f.Type == "textarea")
                {
                    box.AcceptsReturn = true;
                    box.TextWrapping = TextWrapping.Wrap;
                    box.Height = f.Render != null ? 110 : 90;
                    box.VerticalContentAlignment = VerticalAlignment.Top;
                    box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                    if (f.Render != null)
                    {
                        box.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
                        box.ToolTip = L($"入力はコードブロック ({f.Render}) として送られます。Markdown の記号は不要です");
                    }
                }
                Panel.Children.Add(box);
                _getters[index] = () => box.Text;
                break;

            case "dropdown":
                AddHeader(f);
                if (f.Multiple)
                {
                    var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
                    var checks = f.Options.Select((o, k) => new CheckBox { Content = o, Margin = new Thickness(0, 2, 14, 2), IsChecked = f.Default == k }).ToList();
                    checks.ForEach(c => wrap.Children.Add(c));
                    Panel.Children.Add(wrap);
                    _getters[index] = () => string.Join(", ", checks.Where(c => c.IsChecked == true).Select(c => (string)c.Content));
                }
                else
                {
                    var combo = new ComboBox { Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 260 };
                    foreach (var o in f.Options) combo.Items.Add(o);
                    combo.SelectedIndex = f.Default is { } def && def < f.Options.Count ? def : -1;
                    Panel.Children.Add(combo);
                    _getters[index] = () => combo.SelectedItem as string ?? "";
                }
                break;

            case "checkboxes":
                AddHeader(f);
                var boxes = new List<CheckBox>();
                foreach (var (label, required) in f.Checks)
                {
                    var cb = new CheckBox { Content = label + (required ? " *" : ""), Margin = new Thickness(0, 2, 0, 4), ToolTip = required ? L("必須 — チェックしないと作成できません") : null };
                    boxes.Add(cb);
                    Panel.Children.Add(cb);
                }
                Panel.Children.Add(new Border { Height = 8 });
                _getters[index] = () => (IReadOnlyList<bool>)boxes.Select(b => b.IsChecked == true).ToList();
                break;
        }
    }
}
