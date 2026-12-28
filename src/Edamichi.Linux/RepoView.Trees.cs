using Avalonia.Controls;
using Edamichi.Git;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>サイドバーの、ワークツリー・サブモジュール・ブランチのピン留めと、見出し・リモートのメニュー。</summary>
public sealed partial class RepoView
{
    // ---- ピン留め (リポジトリごとに Edamichi の設定に保存する。git の設定は変えない)

    private string PinKey => _repo.Root.TrimEnd('\\', '/').ToLowerInvariant();
    private List<string> Pinned => Program.AppSettings.PinnedBranches.TryGetValue(PinKey, out var l) ? l : new();
    private static string PinName(BranchInfo b) => b.Kind == RefKind.RemoteBranch ? "remote:" + b.Name : b.Name;
    private bool IsPinned(BranchInfo b) => Pinned.Contains(PinName(b));

    /// <summary>ピン留めしたブランチを (ピン留めした順に) 先に並べる。</summary>
    private List<BranchInfo> PinnedFirst(IEnumerable<BranchInfo> branches)
    {
        var pins = Pinned;
        return branches.OrderBy(b => pins.IndexOf(PinName(b)) is >= 0 and var i ? i : int.MaxValue).ToList();
    }

    private Task TogglePinAsync(BranchInfo b)
    {
        var (list, name, all) = (Pinned.ToList(), PinName(b), Program.AppSettings.PinnedBranches);
        if (!list.Remove(name)) list.Add(name);
        if (list.Count == 0) all.Remove(PinKey);
        else all[PinKey] = list;
        Program.AppSettings.Save();
        BuildBranches();
        SetStatus(Terms.T(list.Contains(name) ? L($"{b.Name} をピン留めしました (サイドバーの一番上に表示)") : L($"{b.Name} のピン留めを外しました")));
        return Task.CompletedTask;
    }

    // ---- 見出しとリモートのメニュー

    private ContextMenu? SectionMenu(string? key) => key switch
    {
        "branches" => Menu(Item(L("ブランチを作成…"), NewBranchFromSelectionAsync), Item(L("ワークツリーを追加…"), () => AddWorktreeAsync(null, null))),
        "remotes" => Menu(
            Item(L("リモートを追加 (GitHub に作成 / 既存を選ぶ / URL)…"), () => SetupRemoteAsync()),
            Item(L("リモートの管理 (URL の変更・名前の変更・削除)…"), ManageRemotesAsync)),
        "worktrees" => Menu(
            Item(L("ワークツリーを追加…"), () => AddWorktreeAsync(null, null)),
            Item(L("記録を整理 (フォルダがなくなったものを消す)"), () => RunOp(L("ワークツリーの記録を整理"), _repo.PruneWorktreesAsync), _refs.Worktrees.Any(w => w.IsPrunable))),
        _ => null,
    };

    private ContextMenu RemoteMenu(string name) => Menu(
        Item(L("フェッチ"), () => RunOp(L("フェッチ"), () => _repo.ExecAsync("fetch", "--prune", name))),
        Item(L("編集 (URL・名前)…"), async () =>
        {
            var r = (await _repo.RemoteUrlsAsync()).FirstOrDefault(x => x.Name == name);
            if (r.Name != null) await EditRemoteAsync(_window, r.Name, r.FetchUrl, r.PushUrl);
        }),
        Item(L("GitHub から選び直す…"), () => SetupRemoteAsync(name)),
        Item(L("削除…"), () => RemoveRemoteAsync(_window, name)),
        new Separator(),
        Item(L("リモートの管理…"), ManageRemotesAsync));

    // ---- ワークツリー

    private async Task OpenWorktreeAsync(WorktreeInfo w)
    {
        if (w.IsPrunable || !Directory.Exists(w.Path))
        {
            await Dialog.ShowMessageAsync(_window, L("ワークツリーを開く"), L($"フォルダが見つかりません:\n{w.Path}\n\nサイドバーの「ワークツリー」を右クリック →「記録を整理」で、なくなったワークツリーの記録を消せます。"));
            return;
        }
        await _window.OpenRepoAsync(w.Path);
    }

    /// <summary>ほかのワークツリーでチェックアウト中のブランチに切り替えようとしたとき: そのワークツリーを開くか確認する。</summary>
    private async Task OfferOpenWorktreeAsync(string branch, WorktreeInfo w)
    {
        var msg = L($"ブランチ '{branch}' はワークツリー {w.Name} でチェックアウト中のため、ここでは切り替えられません (同じブランチは 1 か所でしかチェックアウトできません)。\n\n{w.Path}\n\nそのワークツリーをタブで開きますか？");
        if (await Dialog.ConfirmAsync(_window, L("チェックアウト"), msg, L("ワークツリーを開く"))) await OpenWorktreeAsync(w);
    }

    private ContextMenu WorktreeMenu(WorktreeInfo w)
    {
        var items = new List<Control>
        {
            Item(w.IsCurrent ? L("いま開いています") : L("タブで開く"), () => OpenWorktreeAsync(w), !w.IsCurrent && !w.IsPrunable),
            Item(RepoFoldersPanel.FileManager, () => _window.RevealAsync(w.Path), !w.IsPrunable),
        };
        if (w.Head != null) items.Add(Item(L("チェックアウト中のコミットを表示"), () => { JumpTo(w.Head); return Task.CompletedTask; }));
        items.Add(new Separator());
        if (w.IsLocked) items.Add(Item(L("ロックを解除"), () => RunOp(L("ワークツリーのロックを解除"), () => _repo.UnlockWorktreeAsync(w.Path))));
        items.Add(Item(L("削除…"), () => RemoveWorktreeAsync(w), !w.IsMain && !w.IsCurrent));
        items.Add(new Separator());
        items.Add(Item(L("パスをコピー"), () => CopyAsync(w.Path)));
        return Menu(items.ToArray());
    }

    /// <summary>ワークツリーを追加する。branch: チェックアウトする既存のブランチ (null なら選ぶ)。startPoint: 新しいブランチの起点。</summary>
    private async Task AddWorktreeAsync(string? branch, string? startPoint)
    {
        var free = _refs.Locals.Where(b => !b.IsCurrent && _refs.WorktreeOf(b.Name) == null).Select(b => b.Name).ToList();
        var d = new Dialog(Terms.T(L("ワークツリーを追加")), L("追加"), 600);
        d.AddText(Terms.T(L("別のフォルダにブランチをチェックアウトして、いまの作業はそのままに並行して作業できます (git worktree)。")), dim: true);
        bool isNew = startPoint != null || branch == null && free.Count == 0;
        Action update = () => { };
        d.AddRadios(new[]
        {
            (L("既存のブランチをチェックアウト"), L("チェックアウトしていないローカルブランチを選びます")),
            (L("新しいブランチを作成"), startPoint != null ? L($"{(startPoint.Length == 40 ? startPoint[..8] : startPoint)} から作成します") : L("現在の HEAD (または指定した起点) から作成します")),
        }, isNew ? 1 : 0, i => { isNew = i == 1; update(); });
        if (free.Count == 0) d.LastRadios[0].IsEnabled = false;
        ComboBox existing = null!;
        TextBox newName = null!;
        var existingGroup = d.AddGroup(() => existing = d.AddCombo(L("ブランチ"), free, branch ?? free.FirstOrDefault()));
        var newGroup = d.AddGroup(() => newName = d.AddTextBox(L("新しいブランチ名"), "", L("例: feature/login"), s => isNew ? RefName.Validate(s) : null));
        string Branch() => (isNew ? newName.Text : existing.SelectedItem as string)?.Trim() ?? "";
        var suggested = _refs.DefaultWorktreePath(_repo.Root, branch ?? free.FirstOrDefault() ?? "worktree");
        var path = d.AddTextBox(L("作成するフォルダ"), suggested, null, s =>
            string.IsNullOrWhiteSpace(s) ? L("フォルダを入力してください。")
            : Directory.Exists(s.Trim()) && Directory.EnumerateFileSystemEntries(s.Trim()).Any() ? L("フォルダが空ではありません。別のフォルダを指定してください。") : null);
        var open = d.AddCheckBox(L("追加したらタブで開く"), true);
        update = () =>
        {
            existingGroup.IsVisible = !isNew;
            newGroup.IsVisible = isNew;
            // フォルダを自分で書き換えていなければ、ブランチの名前に合わせる
            if (path.Text != suggested || Branch().Length == 0) return;
            path.Text = suggested = _refs.DefaultWorktreePath(_repo.Root, Branch());
        };
        existing.SelectionChanged += (_, _) => update();
        newName.TextChanged += (_, _) => update();
        update();
        if (!await d.ShowAsync(_window)) return;
        var (target, name) = (path.Text!.Trim(), Branch());
        if (!await RunOp(L("ワークツリーを追加"), () => isNew ? _repo.AddWorktreeAsync(target, startPoint ?? "HEAD", name) : _repo.AddWorktreeAsync(target, name, null))) return;
        SetStatus(Terms.T(L($"✓ ワークツリーを追加しました: {target} ({name})")));
        if (open.IsChecked == true) await _window.OpenRepoAsync(target);
    }

    private async Task RemoveWorktreeAsync(WorktreeInfo w)
    {
        var d = new Dialog(Terms.T(L("ワークツリーを削除")), L("削除"), danger: true);
        d.AddText(Terms.T(L($"ワークツリー {w.Name} を削除します。フォルダも削除されます (ブランチ{(w.Branch != null ? $" '{w.Branch}'" : "")} とコミットは残ります)。")));
        d.AddText(w.Path, dim: true, mono: true);
        var force = d.AddCheckBox(L("コミットしていない変更があっても削除する (--force)"), false);
        d.AddText(Terms.T(L("ワークツリーに未コミットの変更や未追跡のファイルがあると、通常は削除が止まります。チェックすると、それらも含めて削除します。元に戻せません。")), dim: true);
        if (!await d.ShowAsync(_window)) return;
        if (!await RunOp(L("ワークツリーを削除"), () => _repo.RemoveWorktreeAsync(w.Path, force.IsChecked == true))) return;
        _window.CloseRepo(w.Path);
        SetStatus(Terms.T(L($"✓ ワークツリーを削除しました: {w.Path}")));
    }

    // ---- サブモジュールと入れ子のリポジトリ

    private readonly SubmoduleChanges _subs;

    private Task OpenSubmoduleAsync(string path) => _repo.FullPathOf(path) is { } full ? _window.OpenRepoAsync(full) : Task.CompletedTask;
    private Task RevealSubmoduleAsync(string path) => _repo.FullPathOf(path) is { } full ? _window.RevealAsync(full) : Task.CompletedTask;

    private ContextMenu SubmoduleMenu(SubmoduleInfo s)
    {
        var items = new List<Control> { Item(L("タブで開く"), () => OpenSubmoduleAsync(s.Path), s.HasRepo) };
        if (s.State is SubmoduleState.Nested or SubmoduleState.Unregistered) items.Add(Item(L("サブモジュールとして登録…"), () => RegisterSubmoduleAsync(s.Path)));
        if (s.State == SubmoduleState.NotCheckedOut)
            items.Add(Item(L("中身を取得 (submodule update --init)"), () => RunOp(L("サブモジュールの取得"), () => _repo.UpdateSubmoduleAsync(s.Path))));
        if (s.State == SubmoduleState.Moved) items.Add(Item(L("中のコミットを親の記録としてステージ"), () => StagePointersAsync(new[] { s.Path })));
        items.Add(new Separator());
        items.Add(Item(RepoFoldersPanel.FileManager, () => RevealSubmoduleAsync(s.Path), Directory.Exists(_repo.FullPathOf(s.Path))));
        items.Add(Item(L("パスをコピー"), () => CopyAsync(s.Path)));
        if (s.Url != null) items.Add(Item(L("URL をコピー"), () => CopyAsync(s.Url)));
        return Menu(items.ToArray());
    }

    /// <summary>入れ子のリポジトリの行の右クリック。</summary>
    private ContextMenu NestedMenu(string path) => Menu(
        Item(L("サブモジュールとして登録…"), () => RegisterSubmoduleAsync(path)),
        Item(L(".gitignore に追加 (親とは別に管理)"), () => IgnorePatternsAsync(new() { "/" + path + "/" }, refresh: true)),
        new Separator(),
        Item(L("タブで開く"), () => OpenSubmoduleAsync(path)),
        Item(RepoFoldersPanel.FileManager, () => RevealSubmoduleAsync(path)),
        Item(L("パスをコピー"), () => CopyAsync(path)));

    /// <summary>サブモジュールの中のコミットを、親の記録としてステージする。</summary>
    private Task StagePointersAsync(IEnumerable<string> paths) => RunOp(L("ステージ"), () => _repo.StageAsync(paths), full: false);

    /// <summary>入れ子のリポジトリ、または .gitmodules に登録のないサブモジュールを、サブモジュールとして登録する。</summary>
    private async Task RegisterSubmoduleAsync(string path)
    {
        if (_subs.All.FirstOrDefault(x => x.Path == path) is not { } s) return;
        if (s.InnerHead == null)
        {
            await Dialog.ShowMessageAsync(_window, Terms.T(L("サブモジュールとして登録")), Terms.T(L($"{path} にはまだコミットがありません。\nタブで開いて最初のコミットをしてから登録してください。")));
            return;
        }
        var remotes = await _subs.InnerRepoAsync(path) is { } inner ? await inner.RemoteUrlsAsync() : new();
        var origin = remotes.FirstOrDefault(r => r.Name == "origin").FetchUrl ?? remotes.FirstOrDefault().FetchUrl;
        var d = new Dialog(Terms.T(L("サブモジュールとして登録")), L("登録"));
        d.AddText(Terms.T(L($"{path} を、このリポジトリのサブモジュールとして登録します。\n親のリポジトリには中のファイルではなく「どのリポジトリの、どのコミットを使うか」だけを記録します。.gitmodules と記録をステージするので、コミットすると確定します。")));
        if (origin == null)
            d.AddText(Terms.T(L("このリポジトリにはリモートがありません。ほかの人やほかの PC から中身を取得できるよう、先に GitHub などにプッシュしてから、その URL を入力するのがおすすめです。")), dim: true);
        var url = d.AddTextBox(L("取得先の URL"), origin ?? "", L("例: https://github.com/user/repo"), v => string.IsNullOrWhiteSpace(v) ? L("URL を入力してください") : null);
        if (!await d.ShowAsync(_window)) return;
        var u = url.Text!.Trim();
        if (await RunOp(L("サブモジュールとして登録"), () => s.IsNested ? _repo.AddSubmoduleAsync(u, path) : _repo.RegisterSubmoduleAsync(path, u), full: false))
            SetStatus(Terms.T(L($"{path} をサブモジュールとして登録しました。.gitmodules と記録をステージしたので、コミットすると確定します")));
    }

    /// <summary>
    /// 親に記録したサブモジュールのコミットが、サブモジュールのリモートにあるか確かめる。
    /// なければ (中でコミットしてプッシュしていない)、ほかの人が取得できないので、このまま親をプッシュするか確かめる。
    /// </summary>
    private async Task<bool> ConfirmSubmodulesPushedAsync()
    {
        var missing = await _subs.UnpushedAsync();
        if (missing.Count == 0) return true;
        var list = string.Join("\n", missing);
        return await Dialog.ConfirmAsync(_window, L("プッシュ"),
            L($"次のサブモジュールで、親に記録したコミットがまだプッシュされていません。\nこのまま親をプッシュすると、ほかの人やほかの PC ではサブモジュールの中身を取得できません。\n先にサブモジュールをタブで開いてプッシュするのがおすすめです。\n\n{list}"),
            L("このままプッシュ"));
    }
}
