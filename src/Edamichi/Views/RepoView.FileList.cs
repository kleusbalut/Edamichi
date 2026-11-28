using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// 変更ファイルの一覧 (未ステージ・ステージ済み・コミットの変更ファイル) の並び順と表示方法。
/// 並び順はフォルダごと (フォルダが先)。表示は「ファイル名の後ろにフォルダ」「ルートからのパス」「フォルダのツリー」。
/// ツリーではフォルダの行を選ぶと、その中のファイルをまとめてステージ・解除・破棄できる。
/// </summary>
public partial class RepoView
{
    private string _fileMode = "name";
    /// <summary>ツリー表示で閉じているフォルダ (FolderRow.Key)。</summary>
    private readonly HashSet<string> _collapsedFolders = new();

    /// <summary>ファイル一覧の表示方法を切り替える (name / full / tree)。</summary>
    public void ApplyFilePathMode(string mode)
    {
        _fileMode = mode is "full" or "tree" ? mode : "name";
        UnstagedList.Tag = StagedList.Tag = CommitFiles.Tag = _fileMode == "name" ? null : _fileMode;
        if (UnstagedList.ItemsSource != null) SetChangeLists();
        if (_detail != null) SetCommitFiles(_detail.Files, keepSelection: true);
        UpdatePathModeButton();
    }

    /// <summary>「表示 ▾」に今の表示方法のアイコンを出す。</summary>
    private void UpdatePathModeButton()
    {
        var m = FileModePicker.Modes.First(x => x.Key == _fileMode);
        PathModeButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new Border { Child = FileModePicker.Icon(_fileMode, this, 0.75), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = L("表示 ▾"), VerticalAlignment = VerticalAlignment.Center } },
        };
        PathModeButton.ToolTip = L($"変更ファイルの表示方法: {m.Title} ({m.Description})。クリックで切り替え");
    }

    private void OnPathModeMenu(object sender, RoutedEventArgs e) => BuildPathModeMenu().IsOpen = true;

    /// <summary>「表示 ▾」のメニュー (表示方法ごとにアイコン・説明・プレビュー)。</summary>
    public ContextMenu BuildPathModeMenu()
    {
        var menu = new ContextMenu { PlacementTarget = PathModeButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var m in FileModePicker.Modes)
        {
            var mi = FileModePicker.MenuItemFor(m, _fileMode == m.Key, this);
            var key = m.Key;
            mi.Click += (_, _) => FilePathModeRequested?.Invoke(key);
            menu.Items.Add(mi);
        }
        if (_fileMode == "tree")
        {
            menu.Items.Add(new Separator());
            Add(menu, L("フォルダをすべて開く"), () => { _collapsedFolders.Clear(); SetChangeLists(); });
            Add(menu, L("フォルダをすべて閉じる"), () =>
            {
                foreach (var r in (UnstagedList.ItemsSource as IEnumerable<object> ?? Array.Empty<object>()).Concat(StagedList.ItemsSource as IEnumerable<object> ?? Array.Empty<object>()).OfType<FolderRow>())
                    _collapsedFolders.Add(r.Key);
                SetChangeLists();
            });
        }
        return menu;
    }

    /// <summary>未ステージ・ステージ済みの一覧を作り直す (選択はパスで引き継ぐ)。</summary>
    private void SetChangeLists()
    {
        var selU = UnstagedList.SelectedItems.Cast<object>().Select(FileTree.KeyOf).ToHashSet();
        var selS = StagedList.SelectedItems.Cast<object>().Select(FileTree.KeyOf).ToHashSet();
        var rowsU = FileTree.Rows(_unstaged, _fileMode, "u", _collapsedFolders);
        var rowsS = FileTree.Rows(_staged, _fileMode, "s", _collapsedFolders);
        var was = _suppressSelection;
        _suppressSelection = true;
        UnstagedList.ItemsSource = rowsU;
        StagedList.ItemsSource = rowsS;
        foreach (var r in rowsU.Where(r => selU.Contains(FileTree.KeyOf(r)))) UnstagedList.SelectedItems.Add(r);
        foreach (var r in rowsS.Where(r => selS.Contains(FileTree.KeyOf(r)))) StagedList.SelectedItems.Add(r);
        _suppressSelection = was;
    }

    private void SetCommitFiles(List<FileItem> files, bool keepSelection)
    {
        var sel = keepSelection ? CommitFiles.SelectedItem is { } o ? FileTree.KeyOf(o) : null : null;
        var rows = FileTree.Rows(files, _fileMode, "c", _collapsedFolders);
        if (keepSelection) _suppressCommitFileSelection = true;
        CommitFiles.ItemsSource = rows;
        var again = sel != null ? rows.FirstOrDefault(r => FileTree.KeyOf(r) == sel) : null;
        if (again != null) CommitFiles.SelectedItem = again;
        _suppressCommitFileSelection = false;
        if (!keepSelection || again == null)
        {
            var first = rows.OfType<FileItem>().FirstOrDefault();
            if (first != null) CommitFiles.SelectedItem = first;
        }
    }

    private bool _suppressCommitFileSelection;

    /// <summary>テスト用: コミットの変更ファイルから path を選ぶ。</summary>
    public void SelectCommitFileForTest(string path)
    {
        var f = _detail?.Files.FirstOrDefault(x => x.Path == path);
        if (f != null) CommitFiles.SelectedItem = f;
    }

    /// <summary>一覧の最初のファイル (フォルダの行は飛ばす) を選ぶ。</summary>
    private static void SelectFirstFile(ListBox lb)
    {
        var first = (lb.ItemsSource as IEnumerable<object>)?.OfType<FileItem>().FirstOrDefault();
        if (first != null) lb.SelectedItem = first;
    }

    /// <summary>▸ / ▾ のクリック: フォルダを開く / 閉じる。</summary>
    private void OnFolderChevronDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FolderRow row }) return;
        e.Handled = true;
        ToggleFolder(row, !row.IsExpanded);
    }

    private void ToggleFolder(FolderRow row, bool expand)
    {
        if (expand) _collapsedFolders.Remove(row.Key);
        else _collapsedFolders.Add(row.Key);
        if (row.List == "c") { if (_detail != null) SetCommitFiles(_detail.Files, keepSelection: true); }
        else SetChangeLists();
    }

    /// <summary>← / → でフォルダを閉じる / 開く (選んでいるのがフォルダの行のとき)。</summary>
    private bool HandleFolderKey(ListBox lb, KeyEventArgs e)
    {
        if (lb.SelectedItems.Count != 1 || lb.SelectedItem is not FolderRow row) return false;
        if (e.Key == Key.Left && row.IsExpanded) { ToggleFolder(row, false); return true; }
        if (e.Key == Key.Right && !row.IsExpanded) { ToggleFolder(row, true); return true; }
        return false;
    }

    private void OnCommitFilesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right && HandleFolderKey(CommitFiles, e)) e.Handled = true;
    }
}
