using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// .gitignore のパターン 1 つの入力 (新規・編集)。
/// パスを入力すると、そのフォルダの中身を候補に出す (↓ で選び、Enter / Tab で確定。フォルダは続けて中身を出す)。
/// </summary>
public static class PatternDialog
{
    /// <summary>補完の候補 1 つ。Rel: baseDir からのパス (フォルダは "/" で終わる)。</summary>
    public sealed record Candidate(string Name, string Rel, bool IsDir, bool Ignored);

    public static async Task<string?> AskAsync(Window owner, GitRepo repo, string baseDir, string title, string initial)
    {
        var d = new PromptDialog(owner, title, initial.Length == 0 ? L("追加") : "OK", width: 520);
        bool negate = initial.StartsWith('!');
        var box = d.AddTextBox(L("パターン (この .gitignore のフォルダからのパス)"), negate ? initial[1..] : initial, L("例: /build/  *.log  /secret.txt"),
            v => v.Trim().Length == 0 ? L("パターンを入力してください。") : null);
        box.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
        AutomationProperties.SetAutomationId(box, "PatternBox");
        var kind = d.AddText("", dim: true);
        kind.Margin = new Thickness(0, -6, 0, 8);
        var neg = d.AddCheckBox(L("無視しない (先頭に ! を付けて、ほかのパターンで無視したものを戻す)"), negate);
        d.AddText(L("先頭の / で、この .gitignore のフォルダの直下に限ります (付けないと、どの階層でも一致します)。末尾の / はフォルダだけに一致します。* は任意の文字、** は任意の階層です。"), dim: true);

        void UpdateKind() => kind.Text = L($"種類: {GitIgnoreEditor.KindLabel(GitIgnore.KindOf((neg.IsChecked == true ? "!" : "") + box.Text.Trim()))}");
        neg.Checked += (_, _) => UpdateKind();
        neg.Unchecked += (_, _) => UpdateKind();
        box.TextChanged += (_, _) => UpdateKind();
        UpdateKind();

        Attach(box, repo, baseDir);
        d.Loaded += (_, _) => { box.Focus(); box.CaretIndex = box.Text.Length; };
        if (d.ShowDialog() != true) return null;
        var p = box.Text.Trim();
        if (p.StartsWith('!')) p = p[1..];
        return (neg.IsChecked == true ? "!" : "") + p;
    }

    /// <summary>入力欄にフォルダの補完を付ける。</summary>
    public static void Attach(TextBox box, GitRepo repo, string baseDir)
    {
        var list = new ListBox { MaxHeight = 220, MinWidth = 300, BorderThickness = new Thickness(1), FontFamily = box.FontFamily, Focusable = false };
        list.SetResourceReference(Control.BackgroundProperty, "Bg1");
        list.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        AutomationProperties.SetAutomationId(list, "CompletionList");
        var popup = new Popup { PlacementTarget = box, Placement = PlacementMode.Bottom, StaysOpen = true, Child = list, AllowsTransparency = false };
        int version = 0;
        bool accepting = false;

        async Task RefreshAsync()
        {
            int v = ++version;
            List<Candidate> items;
            try { items = await CandidatesAsync(repo, baseDir, box.Text); }
            catch (Exception ex)
            {
                // 候補が出せなくても入力はできる。原因は error.log に残す
                try { File.AppendAllText(Path.Combine(Settings.Dir, "error.log"), DateTime.Now + " パスの補完: " + ex + "\n"); } catch { }
                return;
            }
            if (v != version) return;
            list.Items.Clear();
            foreach (var c in items) list.Items.Add(new ListBoxItem { Content = Row(c), Tag = c });
            popup.IsOpen = items.Count > 0 && box.IsKeyboardFocusWithin;
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        void Accept(Candidate c)
        {
            accepting = true;
            box.Text = Complete(box.Text, c);
            box.CaretIndex = box.Text.Length;
            accepting = false;
            popup.IsOpen = false;
            if (c.IsDir) _ = RefreshAsync();
        }

        box.TextChanged += (_, _) => { if (!accepting) _ = RefreshAsync(); };
        box.GotKeyboardFocus += (_, _) => _ = RefreshAsync();
        box.LostKeyboardFocus += (_, _) => popup.IsOpen = false;
        box.PreviewKeyDown += (_, e) =>
        {
            if (!popup.IsOpen || list.Items.Count == 0) return;
            switch (e.Key)
            {
                case Key.Down:
                    list.SelectedIndex = Math.Min(list.Items.Count - 1, list.SelectedIndex + 1);
                    list.ScrollIntoView(list.SelectedItem);
                    e.Handled = true;
                    break;
                case Key.Up:
                    list.SelectedIndex = Math.Max(0, list.SelectedIndex - 1);
                    list.ScrollIntoView(list.SelectedItem);
                    e.Handled = true;
                    break;
                case Key.Enter or Key.Tab when list.SelectedItem is ListBoxItem { Tag: Candidate c }:
                    Accept(c);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    popup.IsOpen = false;
                    e.Handled = true;
                    break;
            }
        };
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (RepoView.FindAncestorOf<ListBoxItem>(e.OriginalSource as DependencyObject) is { Tag: Candidate c }) { Accept(c); box.Focus(); }
        };
        // ダイアログを動かしたら候補も閉じる
        box.Loaded += (_, _) =>
        {
            if (Window.GetWindow(box) is { } w) w.LocationChanged += (_, _) => popup.IsOpen = false;
        };
    }

    private static FrameworkElement Row(Candidate c)
    {
        var icon = new TextBlock { Text = c.IsDir ? "" : "", FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(FrameworkElement.StyleProperty, "Icon");
        icon.SetResourceReference(TextBlock.ForegroundProperty, c.IsDir ? "Text" : "TextDim");
        var state = new TextBlock { Text = c.Ignored ? L("無視済み") : "", FontSize = 11, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontFamily = (FontFamily)Application.Current.FindResource("UiFont") };
        state.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        DockPanel.SetDock(state, Dock.Right);
        var name = new TextBlock { Text = c.Name + (c.IsDir ? "/" : ""), VerticalAlignment = VerticalAlignment.Center };
        if (c.Ignored) name.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        return new DockPanel { Children = { state, icon, name } };
    }

    /// <summary>
    /// 入力中のパスの候補 ("/build/o" → build フォルダの o で始まるもの)。
    /// ワイルドカードを含む・フォルダがないときは出さない。
    /// </summary>
    public static async Task<List<Candidate>> CandidatesAsync(GitRepo? repo, string baseDir, string text)
    {
        var t = text.Trim().TrimStart('!');
        if (t.IndexOfAny(new[] { '*', '?', '[', '\\' }) >= 0) return new List<Candidate>();
        var rel = t.TrimStart('/');
        int slash = rel.LastIndexOf('/');
        var dirPart = slash >= 0 ? rel[..(slash + 1)] : "";
        var prefix = slash >= 0 ? rel[(slash + 1)..] : rel;
        var dir = Path.Combine(baseDir, dirPart.Replace('/', '\\'));
        if (!Directory.Exists(dir)) return new List<Candidate>();
        List<(string Name, bool IsDir)> entries;
        try
        {
            entries = new DirectoryInfo(dir).EnumerateFileSystemInfos()
                .Where(i => i.Name != ".git" && i.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(i => (i.Name, IsDir: i is DirectoryInfo))
                // 入力したのと同じ名前のファイルだけなら出さない (確定済み)
                .Where(i => !(i.Name == prefix && !i.IsDir))
                .OrderBy(i => i.IsDir ? 0 : 1).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .Take(60).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new List<Candidate>(); }
        var rels = entries.Select(e => dirPart + e.Name).ToList();
        // 「無視済み」の印は補助なので、調べられなくても候補は出す
        var ignored = new HashSet<string>();
        if (repo != null)
        {
            try { ignored = await repo.CheckIgnoredAsync(baseDir, rels); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return entries.Select((e, i) => new Candidate(e.Name, rels[i] + (e.IsDir ? "/" : ""), e.IsDir, ignored.Contains(rels[i]))).ToList();
    }

    /// <summary>候補を選んだあとの入力 (先頭の ! と / は入力どおり。記号は打ち消す)。</summary>
    public static string Complete(string text, Candidate c)
    {
        var t = text.Trim();
        var bang = t.StartsWith('!') ? "!" : "";
        t = t.TrimStart('!');
        // 先頭に / がなくても、途中に / がない 1 段目の名前ならルートに固定する
        var lead = t.StartsWith('/') || !t.Contains('/') ? "/" : "";
        var p = GitIgnore.PatternFor(c.Rel.TrimEnd('/'), c.IsDir);
        return bang + (lead.Length > 0 ? p : p.TrimStart('/'));
    }
}
