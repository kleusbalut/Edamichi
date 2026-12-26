using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Edamichi.Git;
using Edamichi.Linux.Views;
using Edamichi.Views;

namespace Edamichi.Linux;

/// <summary>ローカル変更: ファイル・ハンク・行ごとのステージ / 解除 / 破棄と、コンフリクトの解決。</summary>
public sealed partial class MainWindow
{
    private bool _syncingSelection;
    private int _changeReq;
    private FileItem? _conflictFile;

    private int ChangeCount => _unstaged.Concat(_staged).Select(f => f.Path).Distinct().Count();

    private static List<FileItem> SelectedFiles(ListBox list) => list.SelectedItems?.OfType<FileItem>().ToList() ?? new();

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
        list.DoubleTapped += async (_, _) => await Toggle();
        list.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || SelectedFiles(list).Count == 0) return;
            if (e.Key is Key.Enter or Key.Space) { e.Handled = true; await Toggle(); }
            // Mac のキーボードの delete は Back として届く
            else if (!staged && (e.Key == Key.Delete || e.Key == Key.Back && OperatingSystem.IsMacOS())) { e.Handled = true; await DiscardAsync(SelectedFiles(list)); }
        }, RoutingStrategies.Tunnel);
        LazyMenu(list, () =>
        {
            var files = SelectedFiles(list);
            if (files.Count == 0) return null;
            var paths = string.Join(Environment.NewLine, files.Select(f => f.Path));
            return staged
                ? Menu(Item(L("ステージを解除"), () => UnstageAsync(files)), new Separator(), Item(L("パスをコピー"), () => CopyAsync(paths)))
                : Menu(Item(L("ステージ"), () => StageAsync(files)), Item(L("変更を破棄…"), () => DiscardAsync(files), files.All(f => !f.IsConflict)),
                    new Separator(), Item(L("パスをコピー"), () => CopyAsync(paths)));
        });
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
        if (_repo is not { } repo) return;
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
        var bytes = await repo.GetWorkingDiffAsync(f);
        if (req == _changeReq) _changesDiff.Show(f, bytes, f.Staged ? DiffMode.Staged : DiffMode.Unstaged);
    }

    // ---- ファイル単位

    private async Task StageAsync(List<FileItem> files)
    {
        if (files.Count == 0 || !await ConfirmMarkersAsync(files)) return;
        await RunOp(L("ステージ"), () => _repo!.StageAsync(files.Select(f => f.Path)), full: false);
    }

    private async Task StageAllAsync()
    {
        if (_unstaged.Count == 0 || !await ConfirmMarkersAsync(_unstaged)) return;
        await RunOp(L("ステージ"), () => _repo!.StageAllAsync(), full: false);
    }

    /// <summary>コンフリクトの印が残っているファイルをステージしようとしていたら確認する。</summary>
    private async Task<bool> ConfirmMarkersAsync(IEnumerable<FileItem> files)
    {
        int remaining = files.Where(f => f.IsConflict).Sum(f => ConflictFile.Load(FullPath(f.Path))?.ConflictCount ?? 0);
        return remaining == 0 || await Dialog.ConfirmAsync(this, L("解決済みにする"),
            L($"まだ {remaining} か所にコンフリクトの印 (<<<<<<< など) が残っています。\nこのままステージすると、印がファイルに残ったままコミットされます。続けますか？"), L("このままステージ"), danger: true);
    }

    private async Task UnstageAsync(List<FileItem> files)
    {
        if (files.Count == 0) return;
        // 名前の変更は、元の名前のほうも一緒に戻す
        var paths = files.SelectMany(f => f.OrigPath != null ? new[] { f.Path, f.OrigPath } : new[] { f.Path }).ToList();
        await RunOp(L("ステージ解除"), () => _repo!.UnstageAsync(paths), full: false);
    }

    private async Task DiscardAsync(List<FileItem> files)
    {
        files = files.Where(f => !f.IsConflict).ToList();
        if (files.Count == 0) return;
        var names = string.Join("\n", files.Take(8).Select(f => L("・") + f.Path)) + (files.Count > 8 ? L($"\n… ほか {files.Count - 8} 件") : "");
        var msg = L($"次のファイルの変更を破棄します。この操作は元に戻せません。\n\n{names}")
                  + (files.Any(f => f.Untracked) ? L("\n\n※ 未追跡 (新規) ファイルは削除されます。") : "");
        if (!await Dialog.ConfirmAsync(this, L("変更を破棄"), msg, L("破棄する"), danger: true)) return;
        await RunOp(L("変更を破棄"), () => _repo!.DiscardAsync(files), full: false);
    }

    // ---- ハンク・行単位

    private void WireDiff()
    {
        _changesDiff.HunkRequested += async (diff, hunk, action) => await ApplyHunkAsync(diff, hunk, action);
        _changesDiff.LinesRequested += async (diff, lines, action) => await ApplyLinesAsync(diff, lines, action);
    }

    private async Task ApplyHunkAsync(FileDiff diff, int hunk, HunkAction action)
    {
        if (action == HunkAction.Discard && !await Dialog.ConfirmAsync(this, L("ハンクを破棄"), L("このハンクの変更を作業ツリーから破棄します。元に戻せません。"), L("破棄する"), danger: true)) return;
        var label = action switch { HunkAction.Stage => L("ハンクをステージ"), HunkAction.Unstage => L("ハンクのステージを解除"), _ => L("ハンクを破棄") };
        await RunOp(label, () => _repo!.ApplyPatchAsync(diff.BuildHunkPatch(hunk), cached: action != HunkAction.Discard, reverse: action != HunkAction.Stage), full: false);
    }

    private async Task ApplyLinesAsync(FileDiff diff, IReadOnlyList<DiffLine> lines, HunkAction action)
    {
        if (action == HunkAction.Discard &&
            !await Dialog.ConfirmAsync(this, L("選択行を破棄"), L($"選択した {lines.Count} 行の変更を作業ツリーから取り消します。元に戻せません。"), L("破棄する"), danger: true)) return;
        if (diff.BuildLinesPatch(lines, reverse: action != HunkAction.Stage) is not { } patch) return;
        var label = action switch { HunkAction.Stage => L("選択行をステージ"), HunkAction.Unstage => L("選択行のステージを解除"), _ => L("選択行を破棄") };
        await RunOp(label, () => _repo!.ApplyPatchAsync(patch, cached: action != HunkAction.Discard, reverse: action != HunkAction.Stage, recount: true), full: false);
    }

    // ---- コンフリクトの解決

    private string FullPath(string rel) => Path.Combine(_repo!.Root, rel);

    private void ShowConflict(FileItem f)
    {
        _conflictFile = f;
        _changesDiff.IsVisible = false;
        _conflict.IsVisible = true;
        ConflictFile? cf = null;
        try { cf = ConflictFile.Load(FullPath(f.Path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // 画面に「読み込めませんでした」と出る
        _conflict.Show(f, cf, ConflictSides.For(_state, _refs, _repo!.GetIncomingName()));
    }

    private void WireConflict()
    {
        _conflict.BlockResolved += async (index, choice) => await ResolveBlockAsync(index, choice);
        _conflict.WholeFileRequested += async ours => await ResolveAsync(p => _repo!.TakeSideAsync(p, ours));
        _conflict.KeepFileRequested += async () => await ResolveAsync(p => _repo!.KeepFileAsync(p));
        _conflict.DeleteFileRequested += async () =>
        {
            if (_conflictFile is { } f && await Dialog.ConfirmAsync(this, L("ファイルを削除"), L($"{f.Path} を削除してコンフリクトを解決します。"), L("削除する"), danger: true))
                await ResolveAsync(p => _repo!.RemoveFileAsync(p));
        };
        _conflict.MarkResolvedRequested += async _ =>
        {
            // 表示したあとにエディタで変えたかもしれないので、残りはファイルを読み直して数える
            if (_conflictFile is { } f && await ConfirmMarkersAsync(new[] { f })) await ResolveAsync(p => _repo!.StageAsync(new[] { p }));
        };
        _conflict.OpenEditorRequested += async () =>
        {
            if (_conflictFile is not { } f) return;
            if (!await Launcher.LaunchFileInfoAsync(new FileInfo(FullPath(f.Path)))) SetStatus(L("ファイルを開けませんでした"));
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
            await Dialog.ShowMessageAsync(this, Terms.T(L("コンフリクトの解決")), ex.Message);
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
