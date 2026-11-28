using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Edamichi.Git;
using Microsoft.Win32;

namespace Edamichi;

/// <summary>「リポジトリのフォルダ」のツリーの行 (登録したフォルダ / 途中のフォルダ / リポジトリ)。</summary>
public sealed class RepoFolderNode : INotifyPropertyChanged
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public string Desc { get; init; } = "";
    public bool IsRepo { get; init; }
    /// <summary>登録したフォルダ (一番上の行)。</summary>
    public bool IsRoot { get; init; }
    public List<RepoFolderNode> Children { get; } = new();
    /// <summary>階層の深さ (行の字下げ。TreeViewItem のテンプレートが使う)。</summary>
    public int Depth { get; init; }
    public GridLength Indent => new(Depth * 14);

    private bool _expanded = true;
    public bool IsExpanded
    {
        get => _expanded;
        set { _expanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded))); }
    }

    public string Glyph => IsRoot ? "\uE8B7" : "\uE8D5";
    public Visibility RepoVisibility => IsRepo ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FolderVisibility => IsRepo ? Visibility.Collapsed : Visibility.Visible;
    public FontWeight Weight => IsRepo || IsRoot ? FontWeights.SemiBold : FontWeights.Normal;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// 登録したフォルダの行を作る。絞り込みなし: フォルダの階層どおりのツリー / 絞り込みあり: 名前に一致したリポジトリだけを平らに並べる。
    /// </summary>
    public static RepoFolderNode Build(string root, IReadOnlyList<string> repos, string filter)
    {
        root = root.TrimEnd('\\', '/');
        bool rootIsRepo = repos.Count == 1 && string.Equals(repos[0].TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase);
        var node = new RepoFolderNode
        {
            // 登録したフォルダは同じ名前 (C:\Repos と D:\Repos など) がありうるのでフルパスで出す
            Name = rootIsRepo && System.IO.Path.GetFileName(root) is { Length: > 0 } n ? n : root,
            Path = root, IsRoot = true, IsRepo = rootIsRepo,
            Desc = rootIsRepo ? root : L($"{repos.Count} 件"),
        };
        if (rootIsRepo) return node;
        foreach (var repo in repos)
        {
            var rel = System.IO.Path.GetRelativePath(root, repo);
            var parts = rel.Split('\\', '/');
            if (filter.Length > 0)
            {
                if (!parts[^1].Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                node.Children.Add(new RepoFolderNode
                {
                    Name = parts[^1], Path = repo, IsRepo = true, Depth = 1,
                    Desc = parts.Length > 1 ? string.Join('\\', parts[..^1]) : "",
                });
                continue;
            }
            var parent = node;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                var dir = System.IO.Path.Combine(root, string.Join('\\', parts[..(i + 1)]));
                var next = parent.Children.FirstOrDefault(c => !c.IsRepo && string.Equals(c.Path, dir, StringComparison.OrdinalIgnoreCase));
                if (next == null) { next = new RepoFolderNode { Name = parts[i], Path = dir, Depth = i + 1 }; parent.Children.Add(next); }
                parent = next;
            }
            parent.Children.Add(new RepoFolderNode { Name = parts[^1], Path = repo, IsRepo = true, Depth = parts.Length });
        }
        Sort(node);
        return node;

        // 同じ階層ではフォルダを先に、名前の順
        static void Sort(RepoFolderNode n)
        {
            var sorted = n.Children.OrderBy(c => c.IsRepo).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            n.Children.Clear();
            n.Children.AddRange(sorted);
            foreach (var c in n.Children) Sort(c);
        }
    }
}

/// <summary>
/// 新しいタブの「リポジトリのフォルダ」: 登録したフォルダ (複数) の中の Git リポジトリを探して、ツリーで見て開く。
/// 前回見つけたものをすぐ出し、裏で探し直して更新する。
/// </summary>
public partial class MainWindow
{
    private Task? _folderScan;
    private bool _foldersScanned;

    private void ShowRepoFolders()
    {
        RebuildFolderTree();
        // 新しいタブを開くたびではなく、起動して最初に表示したとき (と「探し直す」) に探す
        if (!_foldersScanned) _folderScan = ScanRepoFoldersAsync();
    }

    private void RebuildFolderTree()
    {
        var filter = FolderFilter.Text.Trim();
        var roots = _settings.RepoFolders.Select(f =>
            RepoFolderNode.Build(f, _settings.RepoFolderCache.TryGetValue(f, out var l) ? l : new List<string>(), filter))
            .Where(n => filter.Length == 0 || n.Children.Count > 0 || n.IsRepo && n.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();
        FolderTree.ItemsSource = roots;
        bool none = _settings.RepoFolders.Count == 0;
        FolderEmpty.Visibility = none || roots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FolderEmptyAdd.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        FolderEmptyText.Text = none
            ? Terms.T(L("Git リポジトリをまとめて置いているフォルダ (例: C:\\Repos) を追加すると、その中のリポジトリをここから探して開けます。フォルダはいくつでも追加できます。"))
            : L($"「{filter}」に一致するリポジトリはありません");
        if (_folderScan is { IsCompleted: false }) return;
        int count = _settings.RepoFolders.Sum(f => _settings.RepoFolderCache.TryGetValue(f, out var l) ? l.Count : 0);
        FolderStatus.Text = none ? "" : Terms.T(L($"{_settings.RepoFolders.Count} 個のフォルダに {count} 個のリポジトリ ・ ダブルクリックか Enter で開く"));
    }

    private async Task ScanRepoFoldersAsync()
    {
        _foldersScanned = true;
        if (_settings.RepoFolders.Count == 0) return;
        FolderStatus.Text = L("フォルダの中のリポジトリを探しています…");
        foreach (var f in _settings.RepoFolders.ToList())
            _settings.RepoFolderCache[f] = await RepoScanner.ScanAsync(f);
        foreach (var k in _settings.RepoFolderCache.Keys.Where(k => !_settings.RepoFolders.Contains(k)).ToList())
            _settings.RepoFolderCache.Remove(k);
        _settings.Save();
        _folderScan = null;
        RebuildFolderTree();
    }

    private void OnRescanFolders(object sender, RoutedEventArgs e) => _folderScan = ScanRepoFoldersAsync();

    private async void OnAddRepoFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = L("Git リポジトリが入っているフォルダを選択 (複数選べます)"), Multiselect = true };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FolderNames.Select(f => f.TrimEnd('\\')))
            if (!_settings.RepoFolders.Contains(f, StringComparer.OrdinalIgnoreCase)) _settings.RepoFolders.Add(f);
        _settings.Save();
        await (_folderScan = ScanRepoFoldersAsync());
    }

    private void RemoveRepoFolder(string folder)
    {
        _settings.RepoFolders.RemoveAll(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase));
        _settings.RepoFolderCache.Remove(folder);
        _settings.Save();
        RebuildFolderTree();
    }

    /// <summary>見つけたリポジトリ (クイック起動用)。</summary>
    private IEnumerable<string> FolderRepos() =>
        _settings.RepoFolders.SelectMany(f => _settings.RepoFolderCache.TryGetValue(f, out var l) ? l : new List<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private void OnFolderFilterChanged(object sender, TextChangedEventArgs e) => RebuildFolderTree();

    private void OnFolderFilterKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && FolderFilter.Text.Length > 0) { FolderFilter.Clear(); e.Handled = true; }
        else if (e.Key == Key.Down && FolderTree.Items.Count > 0)
        {
            e.Handled = true;
            if (FolderTree.ItemContainerGenerator.ContainerFromIndex(0) is TreeViewItem first) { first.IsSelected = true; first.Focus(); }
        }
        else if (e.Key == Key.Enter)
        {
            // 絞り込みで最初に見つかったリポジトリを開く
            e.Handled = true;
            var first = (FolderTree.ItemsSource as IEnumerable<RepoFolderNode>)?.SelectMany(r => r.IsRepo ? new[] { r } : r.Children.Where(c => c.IsRepo)).FirstOrDefault();
            if (first != null) _ = OpenRepoAsync(first.Path);
        }
    }

    private async void OnFolderTreeOpen(object sender, MouseButtonEventArgs e)
    {
        if (FolderTree.SelectedItem is RepoFolderNode { IsRepo: true } n
            && Views.RepoView.FindAncestorOf<TreeViewItem>(e.OriginalSource as DependencyObject) is { } item && item.DataContext == n)
        {
            e.Handled = true;
            await OpenRepoAsync(n.Path);
        }
    }

    private async void OnFolderTreeKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && FolderTree.SelectedItem is RepoFolderNode { IsRepo: true } n) { e.Handled = true; await OpenRepoAsync(n.Path); }
    }

    private void OnFolderTreeRightDown(object sender, MouseButtonEventArgs e)
    {
        var item = Views.RepoView.FindAncestorOf<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item != null) { item.IsSelected = true; item.Focus(); }
    }

    private void OnFolderTreeMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = FolderTree.ContextMenu!;
        menu.Items.Clear();
        if (FolderTree.SelectedItem is not RepoFolderNode n) { e.Handled = true; return; }
        void Item(string header, Action run, bool enabled = true)
        {
            var mi = new MenuItem { Header = Terms.T(header), IsEnabled = enabled };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
        }
        if (n.IsRepo) Item(L("リポジトリを開く"), () => _ = OpenRepoAsync(n.Path));
        Item(L("エクスプローラーで開く"), () => { try { System.Diagnostics.Process.Start("explorer.exe", n.Path); } catch { } });
        Item(L("パスをコピー"), () => Views.CopyMenu.Copy(n.Path));
        if (n.IsRoot)
        {
            menu.Items.Add(new Separator());
            Item(L("探し直す"), () => _folderScan = ScanRepoFoldersAsync());
            Item(L("このフォルダを一覧から外す (フォルダは消えません)"), () => RemoveRepoFolder(n.Path));
        }
    }
}
