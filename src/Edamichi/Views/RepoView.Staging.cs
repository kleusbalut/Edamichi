using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// ローカル変更のステージまわり:
/// ・ステージする前に、GitHub の上限を超える大きなファイルを確かめる (Git LFS で管理 / .gitignore に追加 / そのまま)
/// ・.gitignore への追加 (ファイル・フォルダ・複数選択・同じ拡張子)
/// ・未ステージ ⇄ ステージ済みのドラッグ＆ドロップ
/// </summary>
public partial class RepoView
{
    // ================================================================== 大きなファイル

    /// <summary>ステージする前の確認の結果。Paths: ステージするパス。Changed: 元の選択から変えたか (LFS・無視)。</summary>
    private sealed record StagePlan(List<string> Paths, bool Changed);

    /// <summary>テスト用: 大きなファイルとみなす大きさ (既定は GitHub の警告の 50 MB)。</summary>
    public static long LargeFileThreshold { get; set; } = GitIgnore.GitHubWarn;

    /// <summary>
    /// files をステージする前に、大きなファイル (LFS で管理していない 50 MB 以上) を確かめる。
    /// なければ files のパスをそのまま返す。キャンセルなら null。
    /// </summary>
    private async Task<StagePlan?> PlanStageAsync(List<FileItem> files)
    {
        var paths = files.Select(f => f.Path).ToList();
        var big = new List<(FileItem File, long Size)>();
        foreach (var f in files)
        {
            if (f.IsLfs || f.Status == 'D') continue;
            try
            {
                var fi = new FileInfo(FullPath(f.Path));
                if (fi.Exists && fi.Length >= LargeFileThreshold) big.Add((f, fi.Length));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (big.Count == 0) return new StagePlan(paths, false);

        bool hasLfs = await Repo.HasLfsAsync();
        var d = new PromptDialog(Owner, L("大きなファイルがあります"), L("ステージ"), width: 580);
        bool over = big.Any(b => b.Size > GitIgnore.GitHubLimit);
        d.AddText(over
            ? L("GitHub では 100 MB を超えるファイルをプッシュできません (50 MB を超えると警告が出ます)。大きなファイルは Git LFS で管理するか、.gitignore で無視するのがおすすめです。")
            : L("GitHub では 50 MB を超えるファイルをプッシュすると警告が出ます (100 MB を超えるとプッシュできません)。大きなファイルは Git LFS で管理するのがおすすめです。"));
        d.AddElement(BigFileList(big));

        var options = new List<(string, string)>
        {
            (L("Git LFS で管理してステージ"), hasLfs
                ? L("ファイルの中身は LFS のサーバーに置き、リポジトリには小さな目印だけを記録します (.gitattributes に書いて、一緒にステージします)")
                : L("Git LFS がインストールされていません。https://git-lfs.com からインストールすると選べます")),
            (L(".gitignore に追加 (ステージしない)"), L("これらのファイルを無視します。追跡中のファイルはリポジトリから外します (作業フォルダのファイルは残ります)")),
            (L("そのままステージ"), over ? L("100 MB を超えるファイルがあると、GitHub へのプッシュが拒否されます") : L("GitHub へのプッシュで警告が出ます")),
        };
        var choice = d.AddRadios(options, hasLfs ? 0 : 1, translate: false);
        if (!hasLfs) d.LastRadios[0].IsEnabled = false;
        var lfsRadio = d.LastRadios[0];
        var exts = big.Select(b => GitIgnore.ExtensionPattern(b.File.Path)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        CheckBox? byExt = null;
        if (hasLfs && exts.Count > 0)
        {
            byExt = d.AddCheckBox(L($"拡張子ごとに LFS で管理する ({string.Join(", ", exts)})"), true,
                L("同じ拡張子のファイルは、これからもすべて LFS で管理します。オフにすると、選んだファイルだけを登録します"));
            byExt.Margin = new Thickness(26, 0, 0, 8);
            // 「Git LFS で管理してステージ」のすぐ下に置く
            if (lfsRadio.Parent is Panel panel && byExt.Parent == panel)
            {
                panel.Children.Remove(byExt);
                panel.Children.Insert(panel.Children.IndexOf(lfsRadio) + 1, byExt);
            }
            lfsRadio.Checked += (_, _) => byExt.IsEnabled = true;
            lfsRadio.Unchecked += (_, _) => byExt.IsEnabled = false;
        }
        if (!await ShowDialogAsync(d)) return null;

        var bigPaths = big.Select(b => b.File.Path).ToHashSet(StringComparer.Ordinal);
        switch (choice())
        {
            case 0:
                var patterns = big.Select(b => byExt?.IsChecked == true ? GitIgnore.ExtensionPattern(b.File.Path) ?? b.File.Path : b.File.Path)
                                  .Distinct(StringComparer.Ordinal).ToList();
                if (!await RunOp(L("LFS に登録"), () => Repo.LfsTrackAsync(patterns), full: false)) return null;
                if (!paths.Contains(".gitattributes")) paths.Add(".gitattributes");
                return new StagePlan(paths, true);
            case 1:
                var ignored = GitIgnore.PatternsFor(Array.Empty<string>(), bigPaths);
                if (!await IgnorePatternsAsync(ignored, refresh: false)) return null;
                ShowNotice(L($".gitignore に {ignored.Count} 件のパターンを追加しました ({Preview(ignored)})"),
                    new() { (L("編集…"), () => OpenGitIgnoreEditorAsync(null, ignored)) });
                return new StagePlan(paths.Where(p => !bigPaths.Contains(p)).ToList(), true);
            default:
                return new StagePlan(paths, false);
        }
    }

    /// <summary>大きなファイルの一覧 (100 MB を超えるものは赤)。</summary>
    private static FrameworkElement BigFileList(List<(FileItem File, long Size)> big)
    {
        var sp = new StackPanel();
        foreach (var (f, size) in big.Take(10))
        {
            var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
            var sizeText = new TextBlock
            {
                Text = GitIgnore.FormatSize(size),
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                Foreground = size > GitIgnore.GitHubLimit ? (Brush)Application.Current.FindResource("St.Deleted") : (Brush)Application.Current.FindResource("St.Modified"),
                Margin = new Thickness(12, 0, 0, 0),
            };
            DockPanel.SetDock(sizeText, Dock.Right);
            row.Children.Add(sizeText);
            row.Children.Add(new TextBlock { Text = f.Path, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = f.Path });
            sp.Children.Add(row);
        }
        if (big.Count > 10)
            sp.Children.Add(new TextBlock { Text = L($"… ほか {big.Count - 10} 件"), Foreground = (Brush)Application.Current.FindResource("TextDim") });
        return new Border
        {
            Background = (Brush)Application.Current.FindResource("Bg0"),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 0, 12),
            Child = sp,
        };
    }

    // ================================================================== .gitignore

    /// <summary>右クリックのメニューの「.gitignore に追加 ▸」(選んだファイル・フォルダ、フォルダごと、同じ拡張子)。</summary>
    private void AddIgnoreMenu(ContextMenu menu, ListBox lb)
    {
        var rows = lb.SelectedItems.Cast<object>().ToList();
        var folders = rows.OfType<FolderRow>().Select(r => r.Path).ToList();
        var files = rows.OfType<FileItem>().Select(f => f.Path).ToList();
        var selected = GitIgnore.PatternsFor(folders, files);
        if (selected.Count == 0) return;

        var sub = new MenuItem { Header = L(".gitignore に追加") };
        AddPatternsItem(sub, selected.Count == 1 ? selected[0] : L($"選んだ {selected.Count} 件 ({Preview(selected)})"), selected);
        if (folders.Count == 0)
        {
            var dirs = rows.OfType<FileItem>().Select(f => f.Directory).Where(x => x.Length > 0).Distinct().ToList();
            if (dirs.Count is > 0 and <= 5)
            {
                var p = GitIgnore.PatternsFor(dirs, Array.Empty<string>());
                AddPatternsItem(sub, L($"フォルダごと ({Preview(p)})"), p);
            }
        }
        var exts = rows.OfType<FileItem>().Select(f => GitIgnore.ExtensionPattern(f.Path)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders.Count == 0 && exts.Count is > 0 and <= 5)
            AddPatternsItem(sub, L($"同じ拡張子のファイルすべて ({Preview(exts)})"), exts);
        sub.Items.Add(new Separator());
        var edit = new MenuItem { Header = L(".gitignore を編集…"), ToolTip = L(".gitignore のエディタを別のウィンドウで開きます") };
        edit.Click += async (_, _) => await OpenGitIgnoreEditorAsync(null, null);
        sub.Items.Add(edit);
        menu.Items.Add(sub);
    }

    // ================================================================== .gitignore のエディタ

    private GitIgnoreEditor? _ignoreEditor;

    private async void OnOpenGitIgnoreEditor(object sender, RoutedEventArgs e) => await OpenGitIgnoreEditorAsync(null, null);

    /// <summary>
    /// .gitignore のエディタを開く (開いていれば前に出す)。relPath: ルートからのパス (null ならルートの .gitignore)。
    /// select: 開いたあとに選ぶパターン。
    /// </summary>
    public async Task<GitIgnoreEditor> OpenGitIgnoreEditorAsync(string? relPath, IEnumerable<string>? select)
    {
        if (_ignoreEditor is { IsLoaded: true } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            if (relPath != null || select != null) await open.OpenAsync(relPath, select);
            return open;
        }
        var w = new GitIgnoreEditor(Window.GetWindow(this), Repo, RefreshStatusAsync);
        _ignoreEditor = w;
        w.Closed += (_, _) => { if (_ignoreEditor == w) _ignoreEditor = null; };
        w.Show();
        await w.OpenAsync(relPath, select);
        return w;
    }

    /// <summary>.gitignore のファイルか (ダブルクリックでエディタを開く対象)。</summary>
    public static bool IsGitIgnoreFile(string path) => System.IO.Path.GetFileName(path.TrimEnd('/')) == ".gitignore";

    /// <summary>設定でダブルクリックをエディタにしていれば、エディタで開いて true。</summary>
    private bool TryOpenGitIgnoreOnDoubleClick(string relPath)
    {
        if (!IsGitIgnoreFile(relPath) || !AppSettings.OpenGitIgnoreInEditor) return false;
        _ = OpenGitIgnoreEditorAsync(relPath, null);
        return true;
    }

    private static string Preview(List<string> patterns) =>
        string.Join(", ", patterns.Take(3)) + (patterns.Count > 3 ? L($" ほか {patterns.Count - 3} 件") : "");

    private void AddPatternsItem(MenuItem sub, string header, List<string> patterns)
    {
        // パターンは訳さない (Terms.T を通さない)
        var mi = new MenuItem { Header = header, ToolTip = string.Join("\n", patterns) };
        mi.Click += async (_, _) => await IgnorePatternsAsync(patterns, refresh: true);
        sub.Items.Add(mi);
    }

    /// <summary>
    /// .gitignore にパターンを足す (既にある行は足さない)。
    /// 一致するファイルを追跡中なら、追跡をやめるか確かめる (やめないと無視されない)。キャンセルなら false。
    /// </summary>
    private async Task<bool> IgnorePatternsAsync(List<string> patterns, bool refresh)
    {
        var gi = Path.Combine(Repo.Root, ".gitignore");
        var existing = File.Exists(gi) ? await File.ReadAllTextAsync(gi) : "";
        var text = GitIgnore.Append(existing, patterns, out var added);
        if (added.Count > 0) await File.WriteAllTextAsync(gi, text);

        var tracked = await Repo.ListTrackedIgnoredAsync(patterns);
        if (tracked.Count > 0)
        {
            var names = string.Join("\n", tracked.Take(8).Select(p => L("・") + p)) + (tracked.Count > 8 ? L($"\n… ほか {tracked.Count - 8} 件") : "");
            var msg = L($"次のファイルは追跡中のため、.gitignore に書いても無視されません。\nリポジトリから外しますか？ (作業フォルダのファイルは残り、次のコミットで「削除」として記録されます)\n\n{names}");
            if (PromptDialog.Confirm(Owner, L("追跡をやめる"), msg, L("リポジトリから外す")))
            {
                if (!await RunOp(L("追跡を解除"), () => Repo.RemoveCachedAsync(tracked), full: false)) return false;
            }
        }
        if (refresh) await RefreshStatusAsync();
        return true;
    }

    /// <summary>テスト用: 未ステージの一覧で paths (末尾が / ならフォルダの行) を選び、「.gitignore に追加 ▸」の中身をメニューにして返す。</summary>
    public ContextMenu? BuildIgnoreMenuForTest(string[] paths)
    {
        UnstagedList.SelectedItems.Clear();
        foreach (var o in (UnstagedList.ItemsSource as IEnumerable<object> ?? Array.Empty<object>()))
        {
            if ((o is FileItem f && paths.Contains(f.Path)) || (o is FolderRow r && paths.Contains(r.Path + "/")))
                UnstagedList.SelectedItems.Add(o);
        }
        if (UnstagedList.SelectedItems.Count == 0) return null;
        var tmp = new ContextMenu();
        AddIgnoreMenu(tmp, UnstagedList);
        if (tmp.Items.Count == 0 || tmp.Items[0] is not MenuItem sub) return null;
        var menu = new ContextMenu();
        foreach (var item in sub.Items.Cast<object>().ToList())
        {
            sub.Items.Remove(item);
            menu.Items.Add(item);
        }
        return menu;
    }

    /// <summary>テスト用: 「すべてステージ」と同じ (大きなファイルの確認から)。</summary>
    public Task StageAllForTestAsync() => StageAllCheckedAsync();

    // ================================================================== ドラッグ＆ドロップ

    /// <summary>変更ファイルの一覧からドラッグするデータ (未ステージ → ステージ済み、またはその逆)。</summary>
    public sealed class ChangeDragData
    {
        public const string Format = "Edamichi.ChangeFiles";
        /// <summary>"u" 未ステージ / "s" ステージ済み。</summary>
        public required string List { get; init; }
        public required List<FileItem> Files { get; init; }
        /// <summary>選んだフォルダの行 (ツリー表示)。</summary>
        public required List<string> Folders { get; init; }
    }

    private Point? _dragStart;
    private ListBox? _dragList;
    /// <summary>選択中の行を修飾キーなしで押したとき、ドラッグしなければ離したときにその行だけを選ぶ。</summary>
    private object? _pendingSingleSelect;

    private void OnChangeListMouseDown(object sender, MouseButtonEventArgs e)
    {
        var lb = (ListBox)sender;
        _dragStart = null;
        _pendingSingleSelect = null;
        var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item == null || e.ClickCount != 1) return;
        _dragStart = e.GetPosition(lb);
        _dragList = lb;
        // 複数選んだまま掴めるように、押した時点では選択を変えない
        if (item.IsSelected && lb.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            _pendingSingleSelect = item.DataContext;
            item.Focus();
            e.Handled = true;
        }
    }

    private void OnChangeListMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_pendingSingleSelect != null && sender is ListBox lb)
        {
            var o = _pendingSingleSelect;
            _pendingSingleSelect = null;
            lb.SelectedItems.Clear();
            lb.SelectedItem = o;
        }
        _dragStart = null;
    }

    private void OnChangeListMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || sender != _dragList || e.LeftButton != MouseButtonState.Pressed) return;
        var lb = (ListBox)sender;
        var pos = e.GetPosition(lb);
        if (Math.Abs(pos.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null;
        _pendingSingleSelect = null;
        var files = FileTree.Expand(lb.SelectedItems);
        if (files.Count == 0) return;
        var data = new DataObject(ChangeDragData.Format, new ChangeDragData
        {
            List = lb == StagedList ? "s" : "u",
            Files = files,
            Folders = lb.SelectedItems.OfType<FolderRow>().Select(r => r.Path).ToList(),
        });
        // エクスプローラーへのドロップでファイルが動かないよう、ファイルのパス (FileDrop) は載せない
        DragDrop.DoDragDrop(lb, data, DragDropEffects.Move);
        ClearDropHighlight();
    }

    private static ChangeDragData? DragDataOf(DragEventArgs e) =>
        e.Data.GetDataPresent(ChangeDragData.Format) ? e.Data.GetData(ChangeDragData.Format) as ChangeDragData : null;

    private void OnChangeListDragOver(object sender, DragEventArgs e)
    {
        var target = sender == StagedList ? "s" : "u";
        var d = DragDataOf(e);
        bool ok = d != null && d.List != target;
        e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        SetDropHighlight(ok ? (ListBox)sender : null);
    }

    private void OnChangeListDragLeave(object sender, DragEventArgs e) => ClearDropHighlight();

    private async void OnChangeListDrop(object sender, DragEventArgs e)
    {
        ClearDropHighlight();
        var target = sender == StagedList ? "s" : "u";
        var d = DragDataOf(e);
        if (d == null || d.List == target) return;
        e.Handled = true;
        if (target == "s") await StageAsync(d.Files);
        else await UnstageAsync(d.Files);
    }

    private ListBox? _dropHighlighted;

    private void SetDropHighlight(ListBox? lb)
    {
        if (_dropHighlighted == lb) return;
        ClearDropHighlight();
        if (lb == null) return;
        _dropHighlighted = lb;
        lb.BorderBrush = (Brush)FindResource("Accent");
        lb.BorderThickness = new Thickness(2);
    }

    private void ClearDropHighlight()
    {
        if (_dropHighlighted == null) return;
        _dropHighlighted.ClearValue(BorderBrushProperty);
        _dropHighlighted.ClearValue(BorderThicknessProperty);
        _dropHighlighted = null;
    }
}
