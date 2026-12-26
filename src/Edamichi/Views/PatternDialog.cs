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
            List<PathCandidate> items;
            try { items = await PathCandidate.FindAsync(repo, baseDir, box.Text); }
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

        void Accept(PathCandidate c)
        {
            accepting = true;
            box.Text = PathCandidate.Complete(box.Text, c);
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
                case Key.Enter or Key.Tab when list.SelectedItem is ListBoxItem { Tag: PathCandidate c }:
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
            if (RepoView.FindAncestorOf<ListBoxItem>(e.OriginalSource as DependencyObject) is { Tag: PathCandidate c }) { Accept(c); box.Focus(); }
        };
        // ダイアログを動かしたら候補も閉じる
        box.Loaded += (_, _) =>
        {
            if (Window.GetWindow(box) is { } w) w.LocationChanged += (_, _) => popup.IsOpen = false;
        };
    }

    private static FrameworkElement Row(PathCandidate c)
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
}
