using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Edamichi.Views;

/// <summary>クイック起動の 1 項目。</summary>
public sealed class QuickItem
{
    public required string Group { get; init; }          // 表示グループ (GroupOrder 参照)
    public required string Title { get; init; }          // 表示名 (T() 済み)
    public string Desc { get; init; } = "";
    public string Glyph { get; init; } = "";
    public bool BranchIcon { get; init; }
    public string Shortcut { get; init; } = "";
    /// <summary>検索用の追加語 (英語名・カタカナ名など)。</summary>
    public string Keywords { get; init; } = "";
    public bool IsCommand { get; init; }
    public required Func<Task> Run { get; init; }
}

/// <summary>ListBox に並べる行 (見出し or 項目)。</summary>
public sealed class QuickRow
{
    public QuickItem? Item { get; init; }
    public string HeaderText { get; init; } = "";
    public bool IsHeader => Item == null;
    public string Pre { get; init; } = "";
    public string Match { get; init; } = "";
    public string Post { get; init; } = "";
    public string Desc => Item?.Desc ?? "";
    public string Glyph => Item?.Glyph ?? "";
    public bool BranchIcon => Item?.BranchIcon ?? false;
    public string Shortcut => Item?.Shortcut ?? "";
    public bool HasShortcut => !string.IsNullOrEmpty(Shortcut);
}

/// <summary>Ctrl+P のクイック起動。ブランチ・操作・コマンド・コミットなどを 1 つの入力欄で検索して実行する。</summary>
public partial class QuickLaunch : UserControl
{
    public static readonly string[] GroupOrder =
        { L("ブランチ"), L("リモートブランチ"), L("操作"), L("コマンド"), L("タブ"), L("タグ"), L("コミット"), L("最近使ったリポジトリ"), L("フォルダのリポジトリ") };

    private static readonly Dictionary<string, int> GroupLimit = new()
    {
        [L("ブランチ")] = 8, [L("リモートブランチ")] = 6, [L("操作")] = 6, [L("コマンド")] = 12,
        [L("タブ")] = 6, [L("タグ")] = 5, [L("コミット")] = 12, [L("最近使ったリポジトリ")] = 5,
    };

    private List<QuickItem> _items = new();
    private List<QuickRow> _rows = new();

    public QuickLaunch()
    {
        InitializeComponent();
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open(IEnumerable<QuickItem> items, string query = "")
    {
        _items = items.ToList();
        Visibility = Visibility.Visible;
        Query.Text = query;
        Refresh();
        Query.CaretIndex = Query.Text.Length;
        Dispatcher.BeginInvoke(() => { Query.Focus(); Keyboard.Focus(Query); });
    }

    /// <summary>閉じたとき (隠していた WebView2 を戻すため)。</summary>
    public event Action? Closed;

    public void Close()
    {
        if (Visibility == Visibility.Visible) Closed?.Invoke();
        Visibility = Visibility.Collapsed;
        _items = new();
        Results.ItemsSource = null;
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        var raw = Query.Text;
        bool commandsOnly = raw.TrimStart().StartsWith('>');
        var q = commandsOnly ? raw.TrimStart()[1..].Trim() : raw.Trim();
        ModeText.Text = commandsOnly ? L("コマンドのみ") : L("すべて");

        var rows = new List<QuickRow>();
        foreach (var group in GroupOrder)
        {
            // 入力が空のときはコミット・タグ・リモートは出さない (一覧が長くなるため)
            if (q.Length == 0 && (group == L("コミット") || group == L("タグ") || group == L("リモートブランチ")) && !commandsOnly) continue;
            var matches = new List<(QuickRow Row, int Rank)>();
            int order = 0;
            foreach (var it in _items.Where(i => i.Group == group))
            {
                order++;
                if (commandsOnly && !it.IsCommand) continue;
                if (q.Length == 0)
                {
                    matches.Add((new QuickRow { Item = it, Pre = it.Title }, order));
                    continue;
                }
                int idx = it.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    // 先頭一致 > 途中一致、同順位なら元の並び
                    int rank = (idx == 0 ? 0 : 10000) + idx * 100 + Math.Min(order, 99);
                    matches.Add((new QuickRow { Item = it, Pre = it.Title[..idx], Match = it.Title.Substring(idx, q.Length), Post = it.Title[(idx + q.Length)..] }, rank));
                }
                else if (it.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add((new QuickRow { Item = it, Pre = it.Title }, 50000 + order));
                }
            }
            if (matches.Count == 0) continue;
            rows.Add(new QuickRow { HeaderText = Terms.T(group) });
            rows.AddRange(matches.OrderBy(m => m.Rank).Take(GroupLimit.GetValueOrDefault(group, 8)).Select(m => m.Row));
        }

        _rows = rows;
        Results.ItemsSource = rows;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectIndex(NextSelectable(-1, +1));
    }

    private int NextSelectable(int from, int step)
    {
        for (int i = from + step; i >= 0 && i < _rows.Count; i += step)
            if (!_rows[i].IsHeader) return i;
        return from;
    }

    private void SelectIndex(int i)
    {
        if (i < 0 || i >= _rows.Count) { Results.SelectedIndex = -1; return; }
        Results.SelectedIndex = i;
        Results.ScrollIntoView(_rows[i]);
    }

    private void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                SelectIndex(NextSelectable(Results.SelectedIndex, +1));
                e.Handled = true;
                break;
            case Key.Up:
                SelectIndex(NextSelectable(Results.SelectedIndex, -1));
                e.Handled = true;
                break;
            case Key.PageDown:
                for (int k = 0; k < 8; k++) SelectIndex(NextSelectable(Results.SelectedIndex, +1));
                e.Handled = true;
                break;
            case Key.PageUp:
                for (int k = 0; k < 8; k++) SelectIndex(NextSelectable(Results.SelectedIndex, -1));
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                _ = RunSelectedAsync();
                break;
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }

    private void OnResultsClick(object sender, MouseButtonEventArgs e)
    {
        var item = (e.OriginalSource as DependencyObject) is { } d ? ItemsControl.ContainerFromElement(Results, d) as ListBoxItem : null;
        if (item?.DataContext is QuickRow { IsHeader: false } row)
        {
            Results.SelectedItem = row;
            _ = RunSelectedAsync();
        }
    }

    private async Task RunSelectedAsync()
    {
        if (Results.SelectedItem is not QuickRow { Item: { } it }) return;
        Close();
        await it.Run();
    }

    private void OnBackdropClick(object sender, MouseButtonEventArgs e) => Close();

    // パネル内のクリックで背景の「閉じる」が走らないように
    private void OnPanelClick(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
