using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Edamichi.Git;
using Edamichi.Linux.Views;
using Edamichi.Views;

namespace Edamichi.Linux;

/// <summary>一覧まわり: 変更ファイルのツリー表示・コミットの検索・戻る / 進む・ファイルの画面・外部のエディタ。</summary>
public sealed partial class RepoView
{
    // ---- 変更ファイルの一覧 (ツリー表示では、フォルダの行を挟む)

    private readonly HashSet<string> _collapsedFolders = new();

    /// <summary>未ステージ・ステージ済みの一覧を作り直す (選択は引き継ぐ)。</summary>
    private void SetChangeLists()
    {
        _syncingSelection = true;
        foreach (var (list, files, key) in new[] { (_unstagedList, _unstaged, "u"), (_stagedList, _staged, "s") })
        {
            var keep = list.SelectedItems!.OfType<object>().Select(FileTree.KeyOf).ToHashSet();
            var rows = FileTree.Rows(files, Program.AppSettings.FilePathMode, key, _collapsedFolders);
            list.ItemsSource = rows;
            foreach (var r in rows.Where(r => keep.Contains(FileTree.KeyOf(r)))) list.SelectedItems!.Add(r);
        }
        _syncingSelection = false;
    }

    private void SetCommitFiles(bool keepSelection)
    {
        if (_detail == null) return;
        var selected = keepSelection && _commitFiles.SelectedItem is { } o ? FileTree.KeyOf(o) : null;
        var rows = FileTree.Rows(_detail.Files, Program.AppSettings.FilePathMode, "c", _collapsedFolders);
        _commitFiles.ItemsSource = rows;
        _commitFiles.SelectedItem = rows.FirstOrDefault(r => FileTree.KeyOf(r) == selected) ?? rows.OfType<FileItem>().FirstOrDefault();
    }

    private Control FolderRowView(FolderRow r)
    {
        var chevron = new Border { Width = 18, Height = 24, Background = Brushes.Transparent, Child = Icons.Create(r.IsExpanded ? "down" : "right", 8, Palette.TextDim, 1.6) };
        chevron.PointerPressed += (_, e) => { e.Handled = true; ToggleFolder(r, !r.IsExpanded); };
        var count = Palette.Label(r.Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), 11, Palette.TextDim);
        DockPanel.SetDock(count, Dock.Right);
        DockPanel.SetDock(chevron, Dock.Left);
        var icon = new Border { Width = 20, Child = Icons.Create("open", 13, Palette.TextDim) };
        DockPanel.SetDock(icon, Dock.Left);
        var row = new DockPanel { Height = 26, Margin = new Thickness(6 + r.TreeIndent, 0, 10, 0), Background = Brushes.Transparent, Children = { count, chevron, icon, Palette.Label(r.Name) } };
        ToolTip.SetTip(row, r.Path + "/");
        return row;
    }

    private void ToggleFolder(FolderRow r, bool expand)
    {
        if (expand) _collapsedFolders.Remove(r.Key);
        else _collapsedFolders.Add(r.Key);
        if (r.List == "c") SetCommitFiles(keepSelection: true);
        else SetChangeLists();
    }

    /// <summary>← / → でフォルダを閉じる / 開く (選んでいるのがフォルダの行のとき)。</summary>
    private bool HandleFolderKey(ListBox list, Key key)
    {
        if (list.SelectedItems is not { Count: 1 } || list.SelectedItem is not FolderRow r) return false;
        if (key == Key.Left && r.IsExpanded || key == Key.Right && !r.IsExpanded) { ToggleFolder(r, key == Key.Right); return true; }
        return false;
    }

    private ContextMenu? CommitFileMenu()
    {
        if (_commitFiles.SelectedItem is not FileItem f) return null;
        var items = new List<Control> { Item(L("パスをコピー"), () => CopyAsync(f.Path)) };
        items.AddRange(GitHubFileItems(f));
        items.AddRange(OpenFileItems(f.Path));
        return Menu(items.ToArray());
    }

    // ---- ファイルを開く・外部のエディタ

    /// <summary>ファイルを開く・エディタで開く・フォルダを見る、のメニュー (いまの作業フォルダにあるときだけ)。</summary>
    internal IEnumerable<Control> OpenFileItems(string path)
    {
        var full = FullPath(path);
        if (!File.Exists(full)) yield break;
        yield return Item(L("ファイルを開く"), async () =>
        {
            if (!await _window.Launcher.LaunchFileInfoAsync(new FileInfo(full))) SetStatus(L("ファイルを開けませんでした"));
        });
        foreach (var ed in ExternalEditors.Installed)
        {
            yield return Item(L($"{ed.Name} で開く"), () => StartEditorAsync(() => ed.OpenFile(full)));
            yield return Item(L($"{ed.Name} で開く (フォルダ)"), () => StartEditorAsync(() => ed.OpenFolder(_repo.Root, full)));
        }
        yield return Item(L("入っているフォルダを開く"), () => _window.RevealAsync(Path.GetDirectoryName(full)!));
    }

    private async Task StartEditorAsync(Action start)
    {
        try { start(); }
        catch (Exception ex) { await Dialog.ShowMessageAsync(_window, L("エディタを起動できませんでした"), ex.Message); }
    }

    /// <summary>
    /// 設定した外部のエディタ (VS Code など) で差分を表示するボタン。
    /// leftRev / rightRev: "" = インデックス、null = 作業フォルダのファイル、それ以外はコミット。ない側は空のファイルと比べる。
    /// </summary>
    private void SetExternalDiff(DiffPanel panel, string leftPath, string? leftRev, string rightPath, string? rightRev, bool leftExists, bool rightExists)
    {
        if (ExternalEditors.Find(Program.AppSettings.DiffEditor) is not { } ed) { panel.SetExternal(null, null); return; }
        async Task<string> Side(string path, string? rev, bool exists, string label)
        {
            if (exists && rev == null) return FullPath(path);
            var bytes = exists ? (await _repo.ReadFileAsync(rev, path, 64 * 1024 * 1024))?.Bytes : null;
            return ExternalEditors.WriteTemp(label + (rev switch { null => "working", "" => "index", { Length: > 8 } => rev[..8], _ => rev }), path, bytes ?? Array.Empty<byte>());
        }
        panel.SetExternal(ed.Name, async () =>
        {
            var (left, right) = (await Side(leftPath, leftRev, leftExists, "a_"), await Side(rightPath, rightRev, rightExists, "b_"));
            await StartEditorAsync(() => ed.Diff(left, right));
        });
    }

    // ---- コミットの検索

    private readonly TextBox _search = new()
    {
        PlaceholderText = L("検索 (件名・作者・SHA・ブランチ)"), Width = 250, MinHeight = 0, Height = 22, Padding = new Thickness(8, 1), FontSize = 11.5, VerticalContentAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _searchInfo = Palette.Label("", 11, Palette.TextDim);

    private bool Searching => !string.IsNullOrWhiteSpace(_search.Text);

    private void BuildSearch(Grid header)
    {
        _searchInfo.Margin = new Thickness(0, 0, 8, 0);
        header.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Children = { _searchInfo, _search } });
        _search.TextChanged += (_, _) => RefreshSearch((_commitList.SelectedItem as CommitInfo)?.Sha);
        _search.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && Searching) { e.Handled = true; _search.Text = ""; }
            else if (e.Key is Key.Escape or Key.Down or Key.Enter) { e.Handled = true; _commitList.Focus(); }
        }, RoutingStrategies.Tunnel);
        _commitList.KeyDown += (_, e) =>
        {
            // J / K で下 / 上へ
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.J or Key.K)) return;
            e.Handled = true;
            int to = Math.Clamp(_commitList.SelectedIndex + (e.Key == Key.J ? 1 : -1), 0, Math.Max(0, _commitList.ItemCount - 1));
            _commitList.SelectedIndex = to;
            _commitList.ScrollIntoView(to);
        };
    }

    /// <summary>検索に一致するコミットだけを出す (空ならすべて)。選んでいたコミットが残っていれば選んだままにする。</summary>
    private void RefreshSearch(string? selectedSha)
    {
        var q = _search.Text?.Trim() ?? "";
        bool Match(CommitInfo c) => c.Subject.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Author.Contains(q, StringComparison.OrdinalIgnoreCase)
            || c.Sha.StartsWith(q, StringComparison.OrdinalIgnoreCase) || c.Refs.Any(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        var hits = q.Length == 0 ? _commits : _commits.Where(Match).ToList();
        _commitList.ItemsSource = hits;
        _searchInfo.Text = q.Length == 0 ? "" : hits.Count == 0 ? L("見つかりません") : L($"{hits.Count:N0} 件");
        var again = hits.FirstOrDefault(c => c.Sha == selectedSha) ?? (q.Length > 0 ? hits.FirstOrDefault() : null);
        if (again == null) return;
        _commitList.SelectedItem = again;
        _commitList.ScrollIntoView(again);
    }

    internal void FocusSearch()
    {
        ShowView(NavKind.History);
        _search.Focus();
        _search.SelectAll();
    }

    // ---- 戻る / 進む

    private readonly ViewNavHistory _visited = new();
    private bool _goingBack;

    private void Visit(NavKind view, string? key)
    {
        if (!_goingBack) _visited.Visit(view.ToString(), key);
    }

    /// <summary>見た場所の履歴で戻る (-1) / 進む (+1)。</summary>
    internal async Task GoAsync(int delta)
    {
        if (_goingBack || _visited.Move(delta) is not { } e) return;
        _goingBack = true;
        try
        {
            var view = Enum.Parse<NavKind>(e.View);
            ShowView(view);
            if (view == NavKind.History && e.Key != null) SelectCommit(_commits.FindIndex(c => c.Sha == e.Key));
            else if (view is NavKind.Pulls or NavKind.Issues && e.Key != null) await OpenGitHubItemAsync(int.Parse(e.Key, System.Globalization.CultureInfo.InvariantCulture), view == NavKind.Pulls);
            else if (view == NavKind.Files) { await RefreshFilesAsync(); if (e.Key != null) await _files.SelectAsync(e.Key); }
        }
        finally { _goingBack = false; }
    }

    private void WireNavigation()
    {
        // マウスの「戻る」「進む」のボタン
        AddHandler(PointerReleasedEvent, async (_, e) =>
        {
            if (e.InitialPressMouseButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
            e.Handled = true;
            await GoAsync(e.InitialPressMouseButton == MouseButton.XButton1 ? -1 : 1);
        }, RoutingStrategies.Tunnel);
        _files.FileShown += path => Visit(NavKind.Files, path);
        foreach (var panel in new[] { _commitDiff, _changesDiff }) panel.ViewModeChanged += _window.SetDiffSideBySide;
    }

    internal void SetDiffSideBySide(bool side)
    {
        _commitDiff.SetSideBySide(side);
        _changesDiff.SetSideBySide(side);
        _githubPanel.FileDiff.SetSideBySide(side);
    }

    /// <summary>表示中の差分で前後のハンクへ移る。</summary>
    internal void JumpHunk(int direction) => (_githubPanel.IsVisible ? _githubPanel.FileDiff : _changesPanel.IsVisible ? _changesDiff : _commitDiff).JumpHunk(direction);

    // ---- ファイルの画面

    private (string Sha, string Label)? _filesAt;

    private Task RefreshFilesAsync()
    {
        if (_filesAt is { } at) return _files.ShowAsync(_repo, at.Sha, at.Label, null);
        var status = new Dictionary<string, string>();
        foreach (var f in _unstaged.Concat(_staged)) status[f.Path] = f.Untracked ? "?" : f.Status == 'A' ? "A" : "M";
        return _files.ShowAsync(_repo, null, "", status);
    }

    /// <summary>コミットの時点のファイルを見る (null なら作業フォルダに戻る)。</summary>
    internal Task ShowFilesAtAsync(CommitInfo? c)
    {
        _filesAt = c == null ? null : (c.Sha, c.ShortSha);
        if (CurrentView == NavKind.Files) return RefreshFilesAsync();
        ShowView(NavKind.Files);
        return Task.CompletedTask;
    }
}
