using Avalonia.Controls;
using Avalonia.Input.Platform;
using Edamichi.Git;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>ブランチ・タグ・スタッシュ・コミットの操作と、その右クリックのメニュー。</summary>
public sealed partial class RepoView
{
    // ---- メニューの部品

    internal static ContextMenu? LastMenu { get; set; }   // テスト用: 最後に出したメニュー

    /// <summary>右クリックのたびにメニューを作って出す (行ごとに先に作っておくと、長い履歴で無駄が多い)。</summary>
    internal static void LazyMenu(Control target, Func<ContextMenu?> build) => target.ContextRequested += (_, e) =>
    {
        if (e.Handled || build() is not { } menu) return;
        e.Handled = true;
        LastMenu = menu;
        menu.Open(target);
    };

    internal static ContextMenu Menu(params Control[] items) => new() { ItemsSource = items };

    /// <summary>見出しは TextBlock で渡す (文字列だと、ブランチ名の _ がアクセスキーとして消える)。</summary>
    internal static MenuItem Item(string header, Func<Task> action, bool enabled = true)
    {
        var mi = new MenuItem { Header = new TextBlock { Text = Terms.T(header) }, IsEnabled = enabled };
        mi.Click += async (_, _) => await action();
        return mi;
    }

    internal async Task CopyAsync(string text)
    {
        if (_window.Clipboard is { } cb) await cb.SetTextAsync(text);
    }

    private string DefaultRemote() => _refs.RemoteNames.Contains("origin") ? "origin" : _refs.RemoteNames.FirstOrDefault() ?? "origin";

    private ContextMenu? BranchMenu(SideItem s)
    {
        var b = s.Branch!;
        var cur = _refs.CurrentBranch;
        return s.Kind switch
        {
            SideKind.LocalBranch => Menu(new Control[]
            {
                Item(L("チェックアウト"), () => CheckoutWithConfirmAsync(b.Name, b.Name), !b.IsCurrent),
                Item(s.Pinned ? L("ピン留めを外す") : L("ピン留め"), () => TogglePinAsync(b)),
                Item(L("プッシュ…"), () => PushAsync(b.Name)),
                Item(L("分岐を解決…"), ResolveDivergenceAsync, b.IsCurrent && b.Ahead > 0 && b.Behind > 0),
            }.Concat(PullItems(b)).Concat(SyncForkItems(ForkBranchOf(b.Upstream))).Concat(new Control[]
            {
                new Separator(),
                Item(L($"'{b.Name}' を '{cur}' にマージ…"), () => IntegrateAsync(b.Name, rebase: false), !b.IsCurrent && cur != null),
                Item(L($"'{cur}' を '{b.Name}' にリベース…"), () => IntegrateAsync(b.Name, rebase: true), !b.IsCurrent && cur != null),
                new Separator(),
                Item(L("ここから新しいブランチ…"), () => NewBranchAsync(b.Sha, b.Name)),
                Item(L("このブランチのワークツリーを追加…"), () => AddWorktreeAsync(b.Name, null), !b.IsCurrent && _refs.WorktreeOf(b.Name) == null),
                Item(L("名前を変更…"), () => RenameBranchAsync(b)),
                Item(L("削除…"), () => DeleteBranchAsync(b), !b.IsCurrent),
                new Separator(),
                Item(L("ブランチ名をコピー"), () => CopyAsync(b.Name)),
            }).ToArray()),
            SideKind.RemoteBranch => Menu(new Control[]
            {
                Item(L("チェックアウト (ローカルブランチを作成)"), () => CheckoutRemoteAsync(b)),
                Item(s.Pinned ? L("ピン留めを外す") : L("ピン留め"), () => TogglePinAsync(b)),
            }.Concat(PrForBranch(b) != null ? PullItems(b) : Array.Empty<Control>()).Concat(SyncForkItems(ForkBranchOf(b.Name))).Concat(new Control[]
            {
                new Separator(),
                Item(L($"'{b.Name}' を '{cur}' にマージ…"), () => IntegrateAsync(b.Name, rebase: false), cur != null),
                Item(L($"'{cur}' を '{b.Name}' にリベース…"), () => IntegrateAsync(b.Name, rebase: true), cur != null),
                new Separator(),
                Item(L("ここから新しいブランチ…"), () => NewBranchAsync(b.Sha, b.ShortName)),
                Item(L("リモートから削除…"), () => DeleteRemoteBranchAsync(b)),
                new Separator(),
                Item(L("ブランチ名をコピー"), () => CopyAsync(b.Name)),
            }).ToArray()),
            SideKind.Tag => Menu(
                Item(L("このタグをチェックアウト…"), () => CheckoutDetachedAsync(b.Name)),
                Item(L("リモートへプッシュ"), () => RunOp(L("タグをプッシュ"), () => _repo.PushTagAsync(DefaultRemote(), b.Name)), _refs.RemoteNames.Count > 0),
                Item(L("削除…"), () => DeleteTagAsync(b.Name)),
                new Separator(),
                Item(L("タグ名をコピー"), () => CopyAsync(b.Name))),
            _ => null,
        };
    }

    /// <summary>ブランチのプルリクエスト: あれば開く、なければ作る。</summary>
    private IEnumerable<Control> PullItems(BranchInfo b)
    {
        if (_github == null) yield break;
        if (PrForBranch(b) is { } pr) yield return Item(L($"プルリクエスト {pr.NumberText} を開く"), () => OpenGitHubItemAsync(pr.Number, pull: true));
        else yield return Item(L("このブランチでプルリクエストを作成…"), () => CreatePullRequestAsync(b.Name));
    }

    private ContextMenu StashMenu(StashInfo s) => s.IsBackup
        ? Menu(
            Item(L($"この状態にブランチを戻す… ({_refs.CurrentBranch ?? "HEAD"})"), () => UndoToBackupAsync(s), s.BaseSha != null),
            new Separator(),
            Item(L("削除…"), () => DropStashAsync(s)))
        : Menu(
            Item(L("適用"), () => ApplyStashAsync(s, pop: false)),
            Item(L("適用して削除 (ポップ)"), () => ApplyStashAsync(s, pop: true)),
            Item(L("削除…"), () => DropStashAsync(s)));

    private ContextMenu CommitMenu(CommitInfo c)
    {
        var cur = _refs.CurrentBranch;
        var locals = c.Refs.Where(r => r.Kind == RefKind.LocalBranch).ToList();
        var remotes = c.Refs.Where(r => r.Kind == RefKind.RemoteBranch).ToList();
        var items = new List<Control>();
        foreach (var l in locals.Where(l => !l.IsCurrent)) items.Add(Item(L($"'{l.Name}' をチェックアウト"), () => CheckoutWithConfirmAsync(l.Name, l.Name)));
        foreach (var b in remotes.Select(r => _refs.Remotes.FirstOrDefault(x => x.Name == r.Name)).OfType<BranchInfo>())
            items.Add(Item(L($"'{b.Name}' をチェックアウト"), () => CheckoutRemoteAsync(b)));
        var target = locals.FirstOrDefault(l => !l.IsCurrent)?.Name ?? remotes.FirstOrDefault()?.Name ?? c.Sha;
        var label = target == c.Sha ? c.ShortSha : target;
        bool notHead = !c.IsHead;
        var reset = new MenuItem
        {
            Header = new TextBlock { Text = Terms.T(L($"'{cur ?? "HEAD"}' をここまでリセット")) },
            ItemsSource = new[]
            {
                Item(L("soft — 変更をステージに残す"), () => ResetAsync(c, "soft")),
                Item(L("mixed — 変更を作業ツリーに残す"), () => ResetAsync(c, "mixed")),
                Item(L("hard — 変更をすべて破棄"), () => ResetAsync(c, "hard")),
            },
        };
        items.AddRange(new Control[]
        {
            Item(L("このコミットをチェックアウト (切り離し)…"), () => CheckoutDetachedAsync(c.Sha)),
            new Separator(),
            Item(L("ここから新しいブランチ…"), () => NewBranchAsync(c.Sha, null)),
            Item(L("ここから新しいワークツリー…"), () => AddWorktreeAsync(null, c.Sha)),
            Item(L("タグを作成…"), () => NewTagAsync(c.Sha)),
            new Separator(),
            Item(L($"'{label}' を '{cur}' にマージ…"), () => IntegrateAsync(target, rebase: false), notHead && cur != null),
            Item(L($"'{cur}' を '{label}' にリベース…"), () => IntegrateAsync(target, rebase: true), notHead && cur != null),
            Item(L("チェリーピック"), () => RunOp(L("チェリーピック"), () => _repo.CherryPickAsync(c.Sha)), notHead),
            Item(L("このコミットを取り消す… (リバート / リセットを比べて選ぶ)"), () => UndoCommitAsync(c, preferRevert: false)),
            Item(L("リバート (打ち消しコミットを作成)…"), () => UndoCommitAsync(c, preferRevert: true)),
            reset,
            new Separator(),
            Item(L("この時点のファイルを表示"), () => ShowFilesAtAsync(c)),
            Item(L("SHA をコピー"), () => CopyAsync(c.Sha)),
            Item(L("メッセージをコピー"), () => CopyAsync(c.Subject)),
        });
        return Menu(items.ToArray());
    }

    // ---- スタッシュ

    private async Task StashAsync()
    {
        if (ChangeCount == 0) { await Dialog.ShowMessageAsync(_window, Terms.T(L("スタッシュ")), Terms.T(L("スタッシュする変更がありません。"))); return; }
        var d = new Dialog(Terms.T(L("スタッシュ")), Terms.T(L("スタッシュ")));
        var msg = d.AddTextBox(L("メッセージ (任意)"), "", L("例: 作業途中の変更"));
        var untracked = d.AddCheckBox(L("未追跡ファイルも含める"), true);
        if (!await d.ShowAsync(_window)) return;
        await RunOp(L("スタッシュ"), () => _repo.StashAsync(msg.Text?.Trim(), untracked.IsChecked == true));
    }

    private async Task PopLatestStashAsync()
    {
        // 「Edamichi 退避」はブランチの状態の記録で、取り出すものではない
        if (_refs.Stashes.FirstOrDefault(s => !s.IsBackup) is { } s) await ApplyStashAsync(s, pop: true);
        else await Dialog.ShowMessageAsync(_window, Terms.T(L("スタッシュ適用")), Terms.T(L("スタッシュはありません。")));
    }

    private async Task ApplyStashAsync(StashInfo s, bool pop)
    {
        var d = new Dialog(Terms.T(pop ? L("スタッシュをポップ") : L("スタッシュを適用")), Terms.T(pop ? L("ポップ") : L("適用")));
        d.AddText($"{s.Name}: {s.Message}");
        var drop = d.AddCheckBox(L("適用後にスタッシュを削除する"), pop);
        if (!await d.ShowAsync(_window)) return;
        // stash@{n} の番号は、ほかで積み降ろしすると別のものを指すので、選んだものか確かめてから使う
        if (drop.IsChecked == true) await RunOp(L("スタッシュをポップ"), async () => await _repo.StashPopAsync(await StashNameAsync(s)));
        else await RunOp(L("スタッシュを適用"), async () => await _repo.StashApplyAsync(await StashNameAsync(s)));
    }

    private async Task DropStashAsync(StashInfo s)
    {
        if (!await Dialog.ConfirmAsync(_window, L("スタッシュを削除"), L($"{s.Name}: {s.Message}\n\nこのスタッシュを削除します。元に戻せません。"), L("削除"), danger: true)) return;
        await RunOp(L("スタッシュを削除"), async () => await _repo.StashDropAsync(await StashNameAsync(s)));
    }

    /// <summary>スタッシュのいまの名前 (stash@{n})。もうなければ例外。</summary>
    private async Task<string> StashNameAsync(StashInfo s) =>
        (await _repo.GetRefsAsync()).Stashes.FirstOrDefault(x => x.Sha == s.Sha)?.Name ?? throw new InvalidOperationException(Terms.T(L("スタッシュはありません。")));

    /// <summary>「Edamichi 退避」に記録した状態に、いまのブランチを戻す。</summary>
    /// <param name="plan">分岐の解決のお知らせから戻すとき、その解決。</param>
    private async Task UndoToBackupAsync(StashInfo s, DivergencePlan? plan = null)
    {
        var now = await _repo.GetHeadStatusAsync();
        if (plan != null && now.Branch != plan.Info.LocalBranch)
        {
            await Dialog.ShowMessageAsync(_window, Terms.T(L("元に戻す")), Terms.T(plan.UndoElsewhereText));
            return;
        }
        if (!await Dialog.ConfirmAsync(_window, L("元に戻す"), DivergencePlan.UndoText(now), L("元に戻す"), danger: true)) return;
        bool popping = false;
        Task<bool> Pop(string sha) => RunOp(L("スタッシュをポップ"), () => { popping = true; return _repo.StashPopByShaAsync(sha); });
        (string, Func<Task>)[] PopButton(string? sha) =>
            _refs.Stashes.Any(x => x.Sha == sha) ? new[] { (L("退避した変更を戻す"), (Func<Task>)(() => Pop(sha!))) } : Array.Empty<(string, Func<Task>)>();
        string? stashed = null;
        if (!await RunOp(L("元に戻す"), () => _repo.UndoToBackupAsync(s.BaseSha!, now, sha => stashed = sha, plan?.PendingStash), onFail: () => PopButton(stashed))) return;
        if (stashed != null && !await Pop(stashed))
        {
            if (popping) return;   // 失敗した理由は、もう知らせている
            // 読み直しの間に別の操作が始まると、取り出しを始められない。その操作の結果に上書きされないように、終わってから知らせる
            while (_busy) await Task.Delay(50);
            await RefreshAllAsync();
            if (PopButton(stashed) is { Length: > 0 } retry)
                ShowNotice(L("⚠ 退避したときの状態に戻しましたが、コミットしていない変更はスタッシュに残っています"), retry);
            return;
        }
        ShowNotice(L("✓ 退避したときの状態に戻しました (スタッシュの「Edamichi 退避」はそのまま残しています)"), PopButton(plan?.PendingStash));
    }

    // ---- ブランチ・タグ

    private Task NewBranchFromSelectionAsync() =>
        _historyPanel.IsVisible && _commitList.SelectedItem is CommitInfo c ? NewBranchAsync(c.Sha, null) : NewBranchAsync("HEAD", null);

    private async Task NewBranchAsync(string startPoint, string? startLabel)
    {
        var label = startLabel ?? (startPoint == "HEAD" ? _refs.CurrentBranch ?? "HEAD" : startPoint[..8]);
        var d = new Dialog(Terms.T(L("ブランチを作成")), L("作成"));
        d.AddText(L($"起点: {label}"), dim: true);
        var name = d.AddTextBox(Terms.T(L("ブランチ名")), "", L("例: feature/login"), RefName.Validate);
        var checkout = d.AddCheckBox(L("作成後にチェックアウトする"), true);
        if (!await d.ShowAsync(_window)) return;
        var n = name.Text!.Trim();
        await RunOp(L("ブランチを作成"), () => _repo.CreateBranchAsync(n, startPoint, checkout.IsChecked == true));
    }

    private async Task NewTagAsync(string sha)
    {
        var d = new Dialog(Terms.T(L("タグを作成")), L("作成"));
        d.AddText(Terms.T(L($"コミット: {sha[..8]}")), dim: true);
        var name = d.AddTextBox(Terms.T(L("タグ名")), "", L("例: v1.0.0"), RefName.Validate);
        var msg = d.AddTextBox(Terms.T(L("メッセージ (指定すると注釈付きタグ)")), "", multiline: true);
        var push = d.AddCheckBox(L("作成後にリモートへプッシュする"), false);
        push.IsEnabled = _refs.RemoteNames.Count > 0;
        if (!await d.ShowAsync(_window)) return;
        var n = name.Text!.Trim();
        if (await RunOp(L("タグを作成"), () => _repo.CreateTagAsync(n, sha, msg.Text?.Trim())) && push.IsChecked == true)
            await RunOp(L("タグをプッシュ"), () => _repo.PushTagAsync(DefaultRemote(), n));
    }

    private async Task DeleteTagAsync(string name)
    {
        if (!await Dialog.ConfirmAsync(_window, L("タグを削除"), L($"ローカルのタグ '{name}' を削除します。"), L("削除"), danger: true)) return;
        await RunOp(L("タグを削除"), () => _repo.DeleteTagAsync(name));
    }

    private async Task RenameBranchAsync(BranchInfo b)
    {
        var d = new Dialog(Terms.T(L("ブランチ名を変更")), L("変更"));
        var name = d.AddTextBox(L("新しい名前"), b.Name, validate: RefName.Validate);
        if (!await d.ShowAsync(_window)) return;
        var n = name.Text!.Trim();
        if (n != b.Name) await RunOp(L("ブランチ名を変更"), () => _repo.RenameBranchAsync(b.Name, n));
    }

    private async Task DeleteBranchAsync(BranchInfo b)
    {
        var d = new Dialog(Terms.T(L("ブランチを削除")), L("削除"), danger: true);
        d.AddText(Terms.T(L($"ローカルブランチ '{b.Name}' を削除します。")));
        var force = d.AddCheckBox(L("マージされていなくても削除する (-D)"), false);
        var remote = b.Upstream == null ? null : _refs.Remotes.FirstOrDefault(r => r.Name == b.Upstream);
        var alsoRemote = remote == null ? null : d.AddCheckBox(L($"リモートブランチ '{b.Upstream}' も削除する"), false);
        if (!await d.ShowAsync(_window)) return;
        if (await RunOp(L("ブランチを削除"), () => _repo.DeleteBranchAsync(b.Name, force.IsChecked == true)) && alsoRemote?.IsChecked == true)
            await RunOp(L("リモートブランチを削除"), () => _repo.DeleteRemoteBranchAsync(remote!.Remote!, remote.ShortName));
    }

    private async Task DeleteRemoteBranchAsync(BranchInfo b)
    {
        if (!await Dialog.ConfirmAsync(_window, L("リモートブランチを削除"), L($"リモート '{b.Remote}' からブランチ '{b.ShortName}' を削除します。\n他の人にも影響します。"), L("削除"), danger: true)) return;
        await RunOp(L("リモートブランチを削除"), () => _repo.DeleteRemoteBranchAsync(b.Remote!, b.ShortName));
    }

    // ---- チェックアウト

    /// <summary>チェックアウトする (args は checkout の後ろの引数)。ローカルの変更で止められたら、どうするかを聞いてから続ける。</summary>
    private async Task<bool> CheckoutWithConfirmAsync(string target, params string[] args)
    {
        if (args.Length == 1 && _refs.WorktreeOf(args[0]) is { } elsewhere) { await OfferOpenWorktreeAsync(args[0], elsewhere); return false; }
        string? blocked = null;
        bool ok = await RunOp(L("チェックアウト"), async () =>
        {
            try { await _repo.ExecAsync(args.Prepend("checkout").ToArray()); }
            catch (GitException ex) when (CheckoutBlock.IsBlocked(ex.Result.Message)) { blocked = ex.Result.Message; }
        });
        if (blocked == null) return ok;
        SetStatus("");
        return await ResolveBlockedCheckoutAsync(target, args, blocked);
    }

    private async Task<bool> ResolveBlockedCheckoutAsync(string target, string[] args, string output)
    {
        var files = CheckoutBlock.Files(output);
        var d = new Dialog(Terms.T(L("チェックアウト")), L("切り替える"), 600);
        d.AddText(L($"ローカルの変更が '{target}' の内容と重なるため、このままでは切り替えられません。"));
        if (files.Count > 0)
            d.AddText(string.Join("\n", files.Take(12)) + (files.Count > 12 ? L($"\n… ほか {files.Count - 12} ファイル") : ""), dim: true).FontFamily = Palette.MonoFont;
        TextBlock? warn = null;
        var choice = d.AddRadios(new[]
        {
            (L("スタッシュしてから切り替える"), L("変更をスタッシュに退避してから切り替えます。あとで「スタッシュ適用」で戻せます (おすすめ)")),
            (L("スタッシュして切り替え、切り替え先で戻す"), L("切り替えたあとにスタッシュを取り出します (git stash pop)。重なる部分はコンフリクトになることがあります")),
            (L("変更を破棄して切り替える"), L("ローカルの変更を捨てて切り替えます (git checkout --force)。元に戻せません")),
        }, 0, i => warn!.IsVisible = i == 2);
        warn = d.AddText(L("⚠ 変更は元に戻せません。必要なものがないか確認してください。"));
        warn.Foreground = Palette.StDeleted;
        warn.IsVisible = false;
        if (!await d.ShowAsync(_window)) return false;

        var how = choice();
        if (how == 2)
        {
            if (!await Dialog.ConfirmAsync(_window, L("変更を破棄して切り替える"), L($"ローカルの変更を破棄して '{target}' に切り替えます。元に戻せません。"), L("破棄して切り替える"), danger: true)) return false;
            return await RunOp(L("チェックアウト"), () => _repo.ExecAsync(new[] { "checkout", "--force" }.Concat(args).ToArray()));
        }
        // 退避するのは追跡中のファイルの変更と、切り替えを止めている未追跡のファイルだけ (ビルドの出力などは巻き込まない)
        var message = L($"Edamichi: {_refs.CurrentBranch ?? "HEAD"} から {target} への切り替え前の変更");
        bool stashed = false;
        if (!await RunOp(L("スタッシュ"), async () => stashed = await _repo.StashForSwitchAsync(message, GitRepo.UntrackedBlockingFiles(output)))) return false;
        if (!await RunOp(L("チェックアウト"), () => _repo.ExecAsync(args.Prepend("checkout").ToArray()))) return false;
        if (!stashed) return true;
        if (how == 1) return await RunOp(L("スタッシュをポップ"), () => _repo.StashPopAsync("stash@{0}"));
        SetStatus(Terms.T(L($"✓ 変更をスタッシュして '{target}' に切り替えました。戻すときはサイドバーのスタッシュから「適用」")));
        return true;
    }

    private async Task CheckoutDetachedAsync(string rev)
    {
        var label = rev.Length == 40 ? rev[..8] : rev;
        if (!await Dialog.ConfirmAsync(_window, L("チェックアウト"), L($"'{label}' をチェックアウトします。\nHEAD がブランチから切り離された状態になります。"), L("チェックアウト"))) return;
        await CheckoutWithConfirmAsync(label, rev);
    }

    private async Task CheckoutRemoteAsync(BranchInfo remote)
    {
        // 追跡しているか同じ名前のローカルブランチがあればそれに、なければ追跡するブランチを作って切り替える
        var local = _refs.Locals.FirstOrDefault(l => l.Upstream == remote.Name) ?? _refs.Locals.FirstOrDefault(l => l.Name == remote.ShortName);
        if (local != null)
        {
            if (!local.IsCurrent) await CheckoutWithConfirmAsync(local.Name, local.Name);
            return;
        }
        var d = new Dialog(Terms.T(L("リモートブランチをチェックアウト")), Terms.T(L("チェックアウト")));
        d.AddText(Terms.T(L($"'{remote.Name}' を追跡するローカルブランチを作成します。")));
        var name = d.AddTextBox(Terms.T(L("ローカルブランチ名")), remote.ShortName, validate: RefName.Validate);
        if (!await d.ShowAsync(_window)) return;
        var n = name.Text!.Trim();
        await CheckoutWithConfirmAsync(n, "-b", n, "--track", remote.Name);
    }

    // ---- 取り消し・リセット

    private async Task UndoCommitAsync(CommitInfo c, bool preferRevert)
    {
        var d = new UndoDialog(_repo, _refs, c, preferRevert, ChangeCount);
        if (!await d.ShowAsync(_window)) return;
        if (d.Revert) { await RunOp(L("リバート"), () => _repo.RevertAsync(c.Sha, c.IsMerge)); return; }
        await ResetToAsync(d.Data!.Parent!.Value.Sha, d.KeepChanges ? "mixed" : "hard");
    }

    private async Task ResetAsync(CommitInfo c, string mode)
    {
        var modes = new[] { "soft", "mixed", "hard" };
        var d = new Dialog(Terms.T(L("リセット")), Terms.T(L("リセット")), danger: mode == "hard");
        d.AddText(Terms.T(L($"'{_refs.CurrentBranch ?? "HEAD"}' を {c.ShortSha} 「{c.Subject}」 までリセットします。")));
        var sel = d.AddRadios(new[]
        {
            ("soft", L("コミットだけを取り消し、変更はステージに残します")),
            ("mixed", L("コミットとステージを取り消し、変更は作業ツリーに残します")),
            ("hard", L("コミット・ステージ・作業ツリーの変更をすべて破棄します (元に戻せません)")),
        }, Array.IndexOf(modes, mode));
        if (await d.ShowAsync(_window)) await ResetToAsync(c.Sha, modes[sel()]);
    }

    private async Task ResetToAsync(string sha, string mode)
    {
        if (mode == "hard" && ChangeCount > 0 &&
            !await Dialog.ConfirmAsync(_window, L("リセット (hard)"), L("コミットされていない変更がすべて失われます。続行しますか？"), L("破棄してリセット"), danger: true)) return;
        await RunOp(L("リセット"), () => _repo.ResetAsync(sha, mode));
    }
}
