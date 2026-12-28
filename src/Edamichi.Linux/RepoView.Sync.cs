using Edamichi.Git;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>リモートとのやり取り: プル・プッシュ・分岐の解決。</summary>
public sealed partial class RepoView
{
    /// <summary>上流 (origin/main) のリモートの名前。</summary>
    private string RemoteOfUpstream(string? upstream) =>
        upstream == null ? DefaultRemote()
        : _refs.RemoteNames.Where(rn => upstream.StartsWith(rn + "/", StringComparison.Ordinal)).OrderByDescending(rn => rn.Length).FirstOrDefault() ?? DefaultRemote();

    // ---- プル

    private async Task PullAsync()
    {
        if (_refs.Current is not { } cur) return;
        if (cur.Upstream == null)
        {
            await Dialog.ShowMessageAsync(_window, Terms.T(L("プル")), Terms.T(L($"'{cur.Name}' には追跡するリモートブランチ (上流) が設定されていません。\n先にプッシュして上流を設定してください。")));
            return;
        }
        // 取り込み元 (上流) が複数あると、git pull は止まる: 先に 1 つにしてもらう (直したらそのままプルし直す)
        if ((await _repo.GetPullSourcesAsync(cur.Name)).MergeRefs.Count > 1) { await ResolveMultipleUpstreamAsync(); return; }
        var s = Program.AppSettings;
        var d = new IntegrateDialog(_repo, _refs, cur, null, rebase: s.PullRebase, deliver: false, pull: true);
        var choice = await d.ShowAsync(_window);
        if (d.WantsDivergence) { await ResolveDivergenceAsync(); return; }
        if (choice == null) return;
        (s.PullRebase, s.PullFastForward) = (choice.Rebase, choice.Ff);   // 次もこのやり方を選んだ状態で出す
        s.Save();
        await ExecuteIntegrateAsync(cur, choice, pull: true);
    }

    /// <summary>
    /// プルする。local でプルの前にスタッシュ / コミットする。
    /// local = None で、コミットしていない変更のせいで止まったときは、どうするかを聞いてから続ける。
    /// </summary>
    private async Task<bool> PullWithLocalActionAsync(bool rebase, PullFastForward ff, PullLocalAction local, string commitMessage)
    {
        if (local == PullLocalAction.Commit)
        {
            if (!await RunOp(L("コミット"), async () => { await _repo.StageAllAsync(); await _repo.CommitAsync(commitMessage, amend: false); }, full: false)) return false;
            return await RunOp(L("プル"), () => _repo.PullAsync(rebase, ff));
        }
        if (local != PullLocalAction.None)
        {
            // 退避するのは追跡中のファイルの変更と、取り込むファイルと同じ名前の未追跡のファイルだけ (ビルドの出力などは巻き込まない)
            bool stashed = false;
            // 調べるところから RunOp の中で行う: 外で待つと、その間は「操作中」にならず、別の操作を始められてしまう
            if (!await RunOp(L("スタッシュ"), async () => stashed = await _repo.StashForSwitchAsync(L($"Edamichi: {_refs.CurrentBranch ?? "HEAD"} のプル前の変更"), await _repo.UntrackedIncomingAsync()), full: false)) return false;
            // 途中で止まっても (コンフリクトなど)、退避した変更はスタッシュに残っている
            if (!await RunOp(L("プル"), () => _repo.PullAsync(rebase, ff), onFail: () => stashed ? new[] { (L("退避した変更を戻す"), (Func<Task>)PopLatestStashAsync) } : Array.Empty<(string, Func<Task>)>())) return false;
            if (!stashed) return true;
            if (local == PullLocalAction.Stash)
            {
                ShowNotice(L("✓ 変更をスタッシュしてプルしました。戻すときはサイドバーのスタッシュから「適用」"), (L("変更を戻す"), PopLatestStashAsync));
                return true;
            }
            // 戻す: 重なる部分がコンフリクトしたら、git はスタッシュを残したまま止まる (コンフリクトの解決の画面を開く)
            if (!await RunOp(L("スタッシュをポップ"), () => _repo.StashPopAsync("stash@{0}"))) return false;
            ShowNotice(L("✓ 変更を退避してプルし、退避した変更を戻しました"));
            return true;
        }
        string? blocked = null;
        bool ok = await RunOp(L("プル"), async () =>
        {
            try { await _repo.PullAsync(rebase, ff); }
            catch (GitException ex) when (PullBlock.IsBlockedOutput(ex.Result.Message)) { blocked = ex.Result.Message; }   // エラーにはしない (下で確認する)
        });
        if (blocked == null) return ok;
        SetStatus(Terms.T(L("コミットしていない変更があるため、プルできませんでした")));
        var d = new Dialog(Terms.T(L("プル")), Terms.T(L("プルする")), 600);
        d.AddText(Terms.T(L("コミットしていない変更があるため、プルは何もせずに中止されました。どうするかを選んでください。")));
        var ui = new PullLocalOptions(d);
        ui.Show(PullBlock.BlockingFiles(blocked), null, commitAllowed: rebase || ff != PullFastForward.Only);
        return await d.ShowAsync(_window) && await PullWithLocalActionAsync(rebase, ff, ui.Action, ui.CommitMessage);
    }

    // ---- プッシュ

    private async Task PushAsync(string? branchName)
    {
        if (_refs.RemoteNames.Count == 0)
        {
            if (await Dialog.ConfirmAsync(_window, L("プッシュ"), L("リモートが登録されていません。\nGitHub にリポジトリを作成するか、既存のリポジトリ・URL を指定してリモートを設定しますか？"), L("リモートを設定…")))
                await SetupRemoteAsync();
            return;
        }
        var b = branchName != null ? _refs.Locals.FirstOrDefault(x => x.Name == branchName) : _refs.Current;
        if (b == null || !await ConfirmSubmodulesPushedAsync()) return;
        var remote = RemoteOfUpstream(b.Upstream);
        // 上流があればそのブランチ名、なければ同じ名前でプッシュする
        var target = b.Upstream?.StartsWith(remote + "/", StringComparison.Ordinal) == true ? b.Upstream[(remote.Length + 1)..] : b.Name;
        bool isNew = !_refs.Remotes.Any(r => r.Name == $"{remote}/{target}");

        var d = new Dialog(Terms.T(L("プッシュ")), Terms.T(L("プッシュ")));
        d.AddText(Terms.T(L($"ローカルブランチ: {b.Name}") + (b.Upstream == null ? "" : L($"   (追跡先: {b.Upstream})"))));
        d.AddText(Terms.T(b.Ahead > 0 ? L($"{b.Ahead} 件のコミットをプッシュします") : isNew ? L("新しいブランチとしてリモートに作成します") : L("プッシュするコミットはありません")), dim: true);
        var remoteBox = d.AddCombo(L("リモート"), _refs.RemoteNames, remote);
        var branchBox = d.AddTextBox(Terms.T(L("リモートのブランチ名")), target, null, RefName.Validate);
        var upstream = d.AddCheckBox(L("上流ブランチとして追跡する (-u)"), b.Upstream == null);
        var tags = d.AddCheckBox(L("タグもプッシュする (--follow-tags: プッシュするコミットに付いた注釈付きタグ)"), false);
        var force = d.AddCheckBox(L("強制プッシュ (--force-with-lease)"), false);
        var warn = d.AddText(Terms.T(L("⚠ 強制プッシュはリモートの履歴を上書きします。共有ブランチでは使わないでください。")));
        warn.Foreground = Palette.StModified;
        warn.IsVisible = false;
        force.IsCheckedChanged += (_, _) => warn.IsVisible = force.IsChecked == true;
        (string Remote, string Branch) To() => ((string)remoteBox.SelectedItem!, branchBox.Text!.Trim());
        d.Confirming = async () => force.IsChecked != true
            || await Dialog.ConfirmAsync(d, L("強制プッシュ"), L($"'{To().Remote}/{To().Branch}' を強制的に上書きします。よろしいですか？"), L("強制プッシュ"), danger: true);
        if (!await d.ShowAsync(_window)) return;
        await RunOp(L("プッシュ"), () => _repo.PushAsync(To().Remote, b.Name, To().Branch, upstream.IsChecked == true, force.IsChecked == true, tags.IsChecked == true));
    }

    /// <summary>いまのブランチを、追跡先 (なければ既定のリモートの同じ名前のブランチ) にもう一度プッシュする。</summary>
    private async Task<bool> RetryPushAsync()
    {
        if (_refs.Current is not { } b || _refs.RemoteNames.Count == 0) return false;
        var remote = RemoteOfUpstream(b.Upstream);
        var target = b.Upstream?.StartsWith(remote + "/", StringComparison.Ordinal) == true ? b.Upstream[(remote.Length + 1)..] : b.Name;
        return await RunOp(L("プッシュ"), () => _repo.PushAsync(remote, b.Name, target, b.Upstream == null, force: false, followTags: false));
    }

    // ---- 分岐の解決

    /// <summary>手元とリモートが分岐したとき: 原因とおすすめの対応を示して、選んだ方法で解決する。</summary>
    private async Task ResolveDivergenceAsync()
    {
        Task Say(string text) => Dialog.ShowMessageAsync(_window, Terms.T(L("分岐の解決")), Terms.T(text));
        if (_refs.Current is not { Upstream: { } upstream } cur) { await Say(L("現在のブランチに追跡先 (上流ブランチ) が設定されていません。")); return; }
        if (_state != RepoState.Normal) { await Say(L("マージやリベースの途中です。先に完了するか中止してください。")); return; }

        var remote = RemoteOfUpstream(upstream);
        SetStatus(Terms.T(L($"{upstream} の最新の状態を確認しています…")));
        var fetched = await _repo.FetchBranchQuietAsync(remote, upstream[(remote.Length + 1)..]);
        await RefreshAllAsync();
        SetStatus(Terms.T(fetched.Ok ? L($"✓ {upstream} の最新の状態を確認しました") : L("⚠ フェッチできなかったため、前回フェッチした時点の情報で調べます")));

        var info = await _repo.AnalyzeDivergenceAsync(cur.Name, upstream, remote);
        if (info == null) { await Say(L("ブランチの状態を調べられませんでした。")); return; }
        if (!info.IsDiverged)
        {
            if (info.RemoteCommits.Count > 0)
            {
                if (await Dialog.ConfirmAsync(_window, L("分岐の解決"), L($"分岐はしていません。リモートが {info.RemoteCommits.Count} 件進んでいるだけなので、そのままプルで取り込めます (fast-forward)。"), L("プルする")))
                    await RunOp(L("プル"), () => _repo.PullAsync(false, PullFastForward.Only));
            }
            else if (info.LocalCommits.Count > 0)
            {
                if (await Dialog.ConfirmAsync(_window, L("分岐の解決"), L($"分岐はしていません。手元の {info.LocalCommits.Count} 件のコミットを、そのままプッシュできます。"), L("プッシュへ")))
                    await PushAsync(null);
            }
            else await Say(L($"手元の {cur.Name} と {upstream} は同じ状態です。"));
            return;
        }

        var plan = new DivergencePlan(info, Program.AppSettings.PullRebase, ChangeCount);
        if (!await new DivergenceDialog(plan, ChangeCount).ShowAsync(_window)) return;
        // 失敗しても成功しても、プッシュしていなければ実行前の状態に戻せる
        IEnumerable<(string, Func<Task>)> Undo()
        {
            if (plan.BackupSha is { } sha && !plan.Pushed) yield return (L("元に戻す"), () => UndoToBackupAsync(sha, plan));
        }
        // いちばん新しいスタッシュとは限らない (止まったあとに、ほかで積まれることがある) ので、SHA で指定する
        IEnumerable<(string, Func<Task>)> OnFail() =>
            (plan.PendingStash is { } pending ? new[] { (L("退避した変更を戻す"), (Func<Task>)(() => RunOp(L("スタッシュをポップ"), () => _repo.StashPopByShaAsync(pending)))) } : Array.Empty<(string, Func<Task>)>()).Concat(Undo());
        if (!await RunOp(L("分岐の解決"), () => plan.ExecuteAsync(_repo), onFail: OnFail)) return;
        bool canPush = plan.Action is DivergenceAction.Merge or DivergenceAction.Rebase || plan.Action == DivergenceAction.Replant && plan.SelectedLocalOldestFirst.Count > 0;
        ShowNotice("✓ " + plan.DoneText, (canPush ? new[] { (L("プッシュ"), (Func<Task>)(() => PushAsync(null))) } : Array.Empty<(string, Func<Task>)>()).Concat(Undo()).ToArray());
    }

    /// <summary>退避した状態 (スタッシュの「Edamichi 退避」) の SHA から戻す。</summary>
    private async Task UndoToBackupAsync(string stashSha, DivergencePlan plan)
    {
        if (_refs.Stashes.FirstOrDefault(s => s.Sha == stashSha) is { BaseSha: not null } s) await UndoToBackupAsync(s, plan);
    }
}
