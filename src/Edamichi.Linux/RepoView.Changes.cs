using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Edamichi.Git;
using Edamichi.Linux.Views;
using Edamichi.Views;

namespace Edamichi.Linux;

/// <summary>ローカル変更: ファイル・ハンク・行ごとのステージ / 解除 / 破棄と、コンフリクトの解決。</summary>
public sealed partial class RepoView
{
    private bool _syncingSelection;
    private int _changeReq;
    /// <summary>表示中の差分の、リポジトリ (サブモジュールの中のファイルなら、サブモジュール)・ファイル・中身 (ハンク・行の操作の対象)。</summary>
    private (GitRepo Repo, FileItem File, byte[] Bytes)? _shownDiff;
    private FileItem? _conflictFile;

    private int ChangeCount => _unstaged.Concat(_staged).Select(f => f.Path).Distinct().Count();

    private static List<FileItem> SelectedFiles(ListBox list) => list.SelectedItems is { } s ? FileTree.Expand(s) : new();

    private void WireChangeList(ListBox list)
    {
        bool staged = list == _stagedList;
        Task Toggle() => staged ? UnstageAsync(SelectedFiles(list)) : StageAsync(SelectedFiles(list));
        list.SelectionChanged += async (_, _) =>
        {
            if (_syncingSelection) return;
            if (list.SelectedItems?.Count > 0)
            {
                // もう片方の一覧の選択は外す (差分は 1 つだけ)
                _syncingSelection = true;
                (staged ? _unstagedList : _stagedList).SelectedItems?.Clear();
                _syncingSelection = false;
            }
            await ShowSelectedChangeAsync();
        };
        // ダブルクリック・Enter・スペースでステージ / ステージ解除、Delete で破棄
        list.DoubleTapped += async (_, _) =>
        {
            if (list.SelectedItem is FileItem { Module: null } f && await OpenGitIgnoreOnDoubleTapAsync(f.Path)) return;
            await Toggle();
        };
        list.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || SelectedFiles(list).Count == 0) return;
            if (HandleFolderKey(list, e.Key)) { e.Handled = true; return; }
            if (e.Key is Key.Enter or Key.Space) { e.Handled = true; await Toggle(); }
            // Mac のキーボードの delete は Back として届く
            else if (!staged && (e.Key == Key.Delete || e.Key == Key.Back && OperatingSystem.IsMacOS())) { e.Handled = true; await DiscardAsync(SelectedFiles(list)); }
        }, RoutingStrategies.Tunnel);
        LazyMenu(list, () => ChangeMenu(list, staged));
    }

    private ContextMenu? ChangeMenu(ListBox list, bool staged)
    {
        var files = SelectedFiles(list);
        if (files.Count == 0) return null;
        if (files.Count == 1 && files[0].IsNested) return NestedMenu(files[0].Path.TrimEnd('/'));
        files = files.Where(f => !f.IsNested).ToList();
        if (files.Count == 0) return null;
        var items = new List<Control>();
        if (staged) items.Add(Item(L("ステージを解除"), () => UnstageAsync(files)));
        else
        {
            items.Add(Item(L("ステージ"), () => StageAsync(files)));
            items.Add(Item(L("変更を破棄…"), () => DiscardAsync(files), files.Any(f => !f.IsPointer) && files.All(f => !f.IsConflict)));
        }
        // .gitignore は親のリポジトリのもの (サブモジュールの中のファイルには使わない)
        if (!files.Any(f => f.Module != null || f.IsPointer) && IgnoreMenu(list) is { } ignore) items.Add(ignore);
        var modules = files.Select(f => f.Module ?? (f.IsPointer ? f.Path : null)).OfType<string>().Distinct().ToList();
        if (modules.Count == 1) items.Add(Item(L("サブモジュールをタブで開く"), () => OpenSubmoduleAsync(modules[0])));
        items.Add(new Separator());
        if (files.Count == 1)
        {
            if (files[0].Module == null && IsGitIgnoreFile(files[0].Path)) items.Add(Item(L(".gitignore のエディタで開く"), () => OpenGitIgnoreEditorAsync(files[0].Path)));
            items.AddRange(OpenFileItems(files[0].Path));
        }
        items.Add(Item(L("パスをコピー"), () => CopyAsync(string.Join(Environment.NewLine, files.Select(f => f.Path)))));
        return Menu(items.ToArray());
    }

    // ---- ドラッグでステージ・ステージ解除

    private (ListBox List, Avalonia.Point At, List<FileItem> Files)? _press;
    private bool _dragging;

    /// <summary>未ステージとステージ済みの一覧の間で、ファイルをドラッグして移す。</summary>
    private void WireChangeDrag()
    {
        ListBox? ListAt(PointerEventArgs e) => new[] { _unstagedList, _stagedList }.FirstOrDefault(l => new Avalonia.Rect(l.Bounds.Size).Contains(e.GetPosition(l)));
        void End()
        {
            (_press, _dragging) = (null, false);
            _changesPanel.Cursor = null;
        }
        _changesPanel.AddHandler(PointerPressedEvent, (_, e) =>
        {
            End();
            if (!e.GetCurrentPoint(_changesPanel).Properties.IsLeftButtonPressed || ListAt(e) is not { } list) return;
            if ((e.Source as Avalonia.StyledElement)?.DataContext is not { } row || row is not (FileItem or FolderRow)) return;
            // まとめて選んだものを押したら、その全部を動かす (押したことで選択が 1 つになる前に覚える)
            var files = list.SelectedItems!.Contains(row) ? SelectedFiles(list) : FileTree.Expand(new[] { row });
            _press = (list, e.GetPosition(_changesPanel), files);
        }, RoutingStrategies.Tunnel);
        _changesPanel.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_press is not { } p) return;
            var d = e.GetPosition(_changesPanel) - p.At;
            if (!_dragging && Math.Abs(d.X) + Math.Abs(d.Y) < 8) return;
            _dragging = true;
            _changesPanel.Cursor = new Cursor(ListAt(e) is { } over && over != p.List ? StandardCursorType.DragMove : StandardCursorType.No);
        }, RoutingStrategies.Tunnel);
        _changesPanel.AddHandler(PointerReleasedEvent, async (_, e) =>
        {
            var (press, dragged, over) = (_press, _dragging, ListAt(e));
            End();
            if (!dragged || press is not { } p || over == null || over == p.List) return;
            await (over == _stagedList ? StageAsync(p.Files) : UnstageAsync(p.Files));
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>何も選んでいなければ最初のファイルを選び、選んでいるファイルの差分 (コンフリクトなら解決の画面) を出す。</summary>
    private async Task SelectDefaultChangeAsync()
    {
        if (!_changesPanel.IsVisible) return;
        if (SelectedFiles(_unstagedList).Count == 0 && SelectedFiles(_stagedList).Count == 0)
        {
            _syncingSelection = true;
            if (_unstaged.Count > 0) _unstagedList.SelectedIndex = 0;
            else if (_staged.Count > 0) _stagedList.SelectedIndex = 0;
            _syncingSelection = false;
        }
        await ShowSelectedChangeAsync();
    }

    private async Task ShowSelectedChangeAsync()
    {
        var req = ++_changeReq;
        var files = SelectedFiles(_unstagedList);
        if (files.Count == 0) files = SelectedFiles(_stagedList);
        if (files.Count == 1 && files[0].IsConflict) { ShowConflict(files[0]); return; }
        _conflictFile = null;
        _conflict.IsVisible = false;
        _changesDiff.IsVisible = true;
        if (files.Count != 1)
        {
            _changesDiff.Clear(files.Count > 1 ? L($"{files.Count} 個のファイルを選択中") : ChangeCount == 0 ? L("変更はありません") : null);
            return;
        }
        var f = files[0];
        if (f.IsPointer || f.IsNested)
        {
            var text = await _subs.RowTextAsync(f);
            if (req == _changeReq) _changesDiff.Clear(Terms.T(text));
            return;
        }
        var (r, inner) = await _subs.RepoForAsync(f);
        var bytes = await r.GetWorkingDiffAsync(inner);
        if (req != _changeReq) return;
        _shownDiff = (r, inner, bytes);
        // 外部のエディタ: 未ステージ = インデックスと作業フォルダ、ステージ済み = HEAD とインデックス
        if (r != _repo) _changesDiff.SetExternal(null, null);
        else if (f.Staged) SetExternalDiff(_changesDiff, f.OrigPath ?? f.Path, "HEAD", f.Path, "", f.Status != 'A', f.Status != 'D');
        else SetExternalDiff(_changesDiff, f.Path, "", f.Path, null, !f.Untracked, f.Status != 'D');
        _changesDiff.Show(f, bytes, f.Staged ? DiffMode.Staged : DiffMode.Unstaged);
    }

    // ---- ファイル単位

    private async Task StageAsync(List<FileItem> files)
    {
        // 入れ子のリポジトリはステージしない (中身のないサブモジュールになってしまう)
        if (files.Count == 1 && files[0].IsNested) { await RegisterSubmoduleAsync(files[0].Path.TrimEnd('/')); return; }
        files = files.Where(f => !f.IsNested).ToList();
        if (files.Count == 0 || !await ConfirmMarkersAsync(files)) return;
        var own = files.Where(f => f.Module == null).ToList();
        var inner = files.Where(f => f.Module != null).ToList();
        if ((own.Count > 0 ? await PlanStageAsync(own) : (new(), false)) is not { } plan) return;
        if (plan.Paths.Count == 0 && inner.Count == 0) { await RefreshStatusAsync(); return; }
        await RunOp(L("ステージ"), async () =>
        {
            if (plan.Paths.Count > 0) await _repo.StageAsync(plan.Paths);
            await _subs.ForModulesAsync(inner, (r, fs) => r.StageAsync(fs.Select(f => f.Path)));
        }, full: false);
    }

    /// <summary>
    /// すべてステージ (大きなファイルを確かめてから)。キャンセル・失敗なら false。
    /// 入れ子のリポジトリは含めない。サブモジュールの中の変更は、サブモジュールのリポジトリでステージする。
    /// </summary>
    private async Task<bool> StageAllAsync()
    {
        if (_unstaged.Count == 0) return true;
        if (!await ConfirmMarkersAsync(_unstaged)) return false;
        var own = _unstaged.Where(f => f.Module == null && !f.IsNested).ToList();
        var modules = _unstaged.Select(f => f.Module).OfType<string>().Distinct().ToList();
        if ((own.Count > 0 ? await PlanStageAsync(own) : (new(), false)) is not { } plan) return false;
        if (plan.Paths.Count == 0 && modules.Count == 0) { await RefreshStatusAsync(); return true; }
        return await RunOp(L("すべてステージ"), async () =>
        {
            if (!plan.Changed && own.Count > 0) await _repo.StageAllAsync();
            else if (plan.Paths.Count > 0) await _repo.StageAsync(plan.Paths);
            foreach (var m in modules)
                if (await _subs.InnerRepoAsync(m) is { } r) await r.StageAllAsync();
        }, full: false);
    }

    private async Task UnstageAllAsync()
    {
        if (_staged.Count == 0) return;
        bool own = _staged.Any(f => f.Module == null);
        var modules = _staged.Select(f => f.Module).OfType<string>().Distinct().ToList();
        await RunOp(L("すべてのステージを解除"), async () =>
        {
            if (own) await _repo.UnstageAllAsync();
            foreach (var m in modules)
                if (await _subs.InnerRepoAsync(m) is { } r) await r.UnstageAllAsync();
        }, full: false);
    }

    /// <summary>コンフリクトの印が残っているファイルをステージしようとしていたら確認する。</summary>
    private async Task<bool> ConfirmMarkersAsync(IEnumerable<FileItem> files)
    {
        int remaining = files.Where(f => f.IsConflict).Sum(f => ConflictFile.Load(FullPath(f.Path))?.ConflictCount ?? 0);
        return remaining == 0 || await Dialog.ConfirmAsync(_window, L("解決済みにする"),
            L($"まだ {remaining} か所にコンフリクトの印 (<<<<<<< など) が残っています。\nこのままステージすると、印がファイルに残ったままコミットされます。続けますか？"), L("このままステージ"), danger: true);
    }

    private async Task UnstageAsync(List<FileItem> files)
    {
        files = files.Where(f => !f.IsNested).ToList();
        if (files.Count == 0) return;
        // 名前の変更は、元の名前のほうも一緒に戻す
        static IEnumerable<string> Paths(IEnumerable<FileItem> fs) => fs.SelectMany(f => f.OrigPath != null ? new[] { f.Path, f.OrigPath } : new[] { f.Path });
        var own = files.Where(f => f.Module == null).ToList();
        await RunOp(L("ステージ解除"), async () =>
        {
            if (own.Count > 0) await _repo.UnstageAsync(Paths(own));
            await _subs.ForModulesAsync(files, (r, fs) => r.UnstageAsync(Paths(fs)));
        }, full: false);
    }

    private async Task DiscardAsync(List<FileItem> files)
    {
        // サブモジュールの記録・入れ子のリポジトリは対象にしない (中のコミットや中身を消さない)
        files = files.Where(f => !f.IsConflict && !f.IsPointer && !f.IsNested).ToList();
        if (files.Count == 0) return;
        var names = string.Join("\n", files.Take(8).Select(f => L("・") + f.Path)) + (files.Count > 8 ? L($"\n… ほか {files.Count - 8} 件") : "");
        var msg = L($"次のファイルの変更を破棄します。この操作は元に戻せません。\n\n{names}")
                  + (files.Any(f => f.Untracked) ? L("\n\n※ 未追跡 (新規) ファイルは削除されます。") : "");
        if (!await Dialog.ConfirmAsync(_window, L("変更を破棄"), msg, L("破棄する"), danger: true)) return;
        var own = files.Where(f => f.Module == null).ToList();
        await RunOp(L("変更を破棄"), async () =>
        {
            if (own.Count > 0) await _repo.DiscardAsync(own);
            await _subs.ForModulesAsync(files, (r, fs) => r.DiscardAsync(fs));
        }, full: false);
    }

    // ---- ハンク・行単位

    private void WireDiff()
    {
        _changesDiff.HunkRequested += async (diff, hunk, action) => await ApplyHunkAsync(diff, hunk, action);
        _changesDiff.LinesRequested += async (diff, lines, action) => await ApplyLinesAsync(diff, lines, action);
    }

    private async Task ApplyHunkAsync(FileDiff diff, int hunk, HunkAction action)
    {
        if (_shownDiff is not { } shown) return;   // 確認を待つ間に表示が変わっても、押したときの差分を使う
        if (action == HunkAction.Discard && !await Dialog.ConfirmAsync(_window, L("ハンクを破棄"), L("このハンクの変更を作業ツリーから破棄します。元に戻せません。"), L("破棄する"), danger: true)) return;
        var label = action switch { HunkAction.Stage => L("ハンクをステージ"), HunkAction.Unstage => L("ハンクのステージを解除"), _ => L("ハンクを破棄") };
        await RunOp(label, () => shown.Repo.ApplyShownDiffAsync(shown.File, shown.Bytes, diff.BuildHunkPatch(hunk, reverse: action != HunkAction.Stage), action), full: false);
    }

    private async Task ApplyLinesAsync(FileDiff diff, IReadOnlyList<DiffLine> lines, HunkAction action)
    {
        if (_shownDiff is not { } shown) return;
        if (action == HunkAction.Discard &&
            !await Dialog.ConfirmAsync(_window, L("選択行を破棄"), L($"選択した {lines.Count} 行の変更を作業ツリーから取り消します。元に戻せません。"), L("破棄する"), danger: true)) return;
        if (diff.BuildLinesPatch(lines, reverse: action != HunkAction.Stage) is not { } patch) return;
        var label = action switch { HunkAction.Stage => L("選択行をステージ"), HunkAction.Unstage => L("選択行のステージを解除"), _ => L("選択行を破棄") };
        await RunOp(label, () => shown.Repo.ApplyShownDiffAsync(shown.File, shown.Bytes, patch, action, recount: true), full: false);
    }

    // ---- コンフリクトの解決

    private string FullPath(string rel) => Path.Combine(_repo.Root, rel);

    private void ShowConflict(FileItem f)
    {
        _conflictFile = f;
        _changesDiff.IsVisible = false;
        _conflict.IsVisible = true;
        ConflictFile? cf = null;
        try { cf = ConflictFile.Load(FullPath(f.Path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // 画面に「読み込めませんでした」と出る
        _conflict.Show(f, cf, ConflictSides.For(_state, _refs, _repo.GetIncomingName()));
    }

    private void WireConflict()
    {
        _conflict.BlockResolved += async (index, choice) => await ResolveBlockAsync(index, choice);
        _conflict.WholeFileRequested += async ours => await ResolveAsync(p => _repo.TakeSideAsync(p, ours));
        _conflict.KeepFileRequested += async () => await ResolveAsync(p => _repo.KeepFileAsync(p));
        _conflict.DeleteFileRequested += async () =>
        {
            if (_conflictFile is { } f && await Dialog.ConfirmAsync(_window, L("ファイルを削除"), L($"{f.Path} を削除してコンフリクトを解決します。"), L("削除する"), danger: true))
                await ResolveAsync(p => _repo.RemoveFileAsync(p));
        };
        _conflict.MarkResolvedRequested += async _ =>
        {
            // 表示したあとにエディタで変えたかもしれないので、残りはファイルを読み直して数える
            if (_conflictFile is { } f && await ConfirmMarkersAsync(new[] { f })) await ResolveAsync(p => _repo.StageAsync(new[] { p }));
        };
        _conflict.OpenEditorRequested += async () =>
        {
            if (_conflictFile is not { } f) return;
            if (!await _window.Launcher.LaunchFileInfoAsync(new FileInfo(FullPath(f.Path)))) SetStatus(L("ファイルを開けませんでした"));
        };
    }

    private async Task ResolveBlockAsync(int index, ConflictChoice choice)
    {
        if (_conflictFile is not { } f) return;
        var path = FullPath(f.Path);
        try
        {
            if (ConflictFile.Load(path) is not { } cf) return;
            cf.Save(path, cf.Resolve(index, choice));
        }
        catch (Exception ex)
        {
            await Dialog.ShowMessageAsync(_window, Terms.T(L("コンフリクトの解決")), ex.Message);
            return;
        }
        ShowConflict(f);
    }

    /// <summary>1 ファイルを解決して、次のコンフリクトへ。なくなれば次にすることを知らせる。</summary>
    private async Task ResolveAsync(Func<string, Task> op)
    {
        if (_conflictFile is not { } f) return;
        if (!await RunOp(L("コンフリクトの解決"), () => op(f.Path), full: false)) return;
        if (_unstaged.Any(x => x.IsConflict)) OpenFirstConflict();
        else if (_state != RepoState.Normal)
            SetStatus(Terms.T(_state == RepoState.Merging ? L("すべてのコンフリクトを解決しました。「マージをコミット」で完了します") : L("すべてのコンフリクトを解決しました。「続行」で次へ進みます")));
    }

    /// <summary>ローカル変更を開いて、最初のコンフリクトを選ぶ。</summary>
    private void OpenFirstConflict()
    {
        if (_unstaged.FirstOrDefault(f => f.IsConflict) is not { } first) return;
        ShowView(NavKind.Changes);
        _unstagedList.SelectedItem = first;
        _unstagedList.ScrollIntoView(first);
    }
}
