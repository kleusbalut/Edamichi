namespace Edamichi.Git;

/// <summary>分岐の解決方法。</summary>
public enum DivergenceAction
{
    /// <summary>1. マージで取り込む。</summary>
    Merge,
    /// <summary>2. リベースで取り込む (同じ変更のコミットは git が自動で除く)。</summary>
    Rebase,
    /// <summary>3. リモートに合わせてから、選んだ手元のコミットだけを載せ直す。</summary>
    Replant,
    /// <summary>4. リモートに合わせる (手元だけのコミットはスタッシュの「Edamichi 退避」に残る)。</summary>
    MatchRemote,
    /// <summary>5. 手元の内容でリモートを上書き。</summary>
    ForcePush,
    /// <summary>6. リモートの新しいコミットを手元に取り込んでから上書き。</summary>
    TakeRemoteThenForce,
}

/// <summary>
/// 分岐の解決: 診断・おすすめ・選択肢の説明と、選んだ方法の実行 (画面に依存しない部分)。
/// </summary>
public sealed class DivergencePlan
{
    public DivergencePlan(DivergenceInfo info, bool preferRebase, int dirtyFiles)
    {
        Info = info;
        Recommended = Action = Recommend(info, preferRebase);
        Stash = dirtyFiles > 0;
    }

    public DivergenceInfo Info { get; }
    public DivergenceAction Recommended { get; }
    public DivergenceAction Action { get; set; }
    /// <summary>実行前に、今の状態をスタッシュの「Edamichi 退避」に残す。</summary>
    public bool Backup { get; set; } = true;
    /// <summary>コミットしていない変更を一時的にスタッシュし、終わったら戻す。</summary>
    public bool Stash { get; set; }

    public string Diagnosis => Diagnose(Info);

    public static string Diagnose(DivergenceInfo i) => i.Kind switch
    {
        DivergenceKind.Normal =>
            L($"普通の分岐です。手元に {i.LocalCommits.Count} 件、リモートに {i.RemoteCommits.Count} 件、それぞれ別の新しいコミットがあります (歴史の書き換えではありません)。") +
            L("両方を残して取り込めば大丈夫です。"),
        DivergenceKind.RemoteRewritten =>
            L("リモート側で歴史が書き換えられています。誰かがリベースやアメンドをして強制プッシュしたと考えられます。") +
            L($"手元の {i.Matched} 件のコミットは、リモートでは作り直された別のコミットになっています。") +
            (i.LocalUnique > 0 ? L($"手元だけの新しいコミットが {i.LocalUnique} 件あるので、それを残すのがポイントです。")
                               : L("手元だけの新しいコミットはないので、リモートに合わせれば失うものはありません。")),
        _ =>
            L("手元で歴史を書き換えています (アメンドやリベースをして、まだプッシュしていない状態です)。") +
            L($"リモートには書き換え前のコミットが {i.Matched} 件あります。") +
            (i.RemoteUnique > 0 ? L($"ただし、リモートには他の人が追加した新しいコミットが {i.RemoteUnique} 件あるので、上書きする前に取り込む必要があります。")
                                : L("リモートだけの新しいコミットはないので、手元の内容で上書きできます (このブランチを自分しか使っていない場合)。")),
    };

    public static DivergenceAction Recommend(DivergenceInfo i, bool preferRebase) => i.Kind switch
    {
        DivergenceKind.Normal => preferRebase ? DivergenceAction.Rebase : DivergenceAction.Merge,
        DivergenceKind.RemoteRewritten => i.LocalUnique == 0 ? DivergenceAction.MatchRemote : DivergenceAction.Replant,
        _ => i.RemoteUnique == 0 ? DivergenceAction.ForcePush : DivergenceAction.TakeRemoteThenForce,
    };

    public IReadOnlyList<(DivergenceAction Action, string Title, string Desc)> Options { get; } =
        new (DivergenceAction, string, string)[]
        {
            (DivergenceAction.Merge, L("1. マージで取り込む"),
                L("両方のコミットをそのまま残して統合します。何も消えないので一番安全です。")),
            (DivergenceAction.Rebase, L("2. リベースで取り込む"),
                L("手元のコミットをリモートの先頭に付け替えて、履歴を一直線にします。リモートと同じ変更のコミットは自動で取り除かれます。")),
            (DivergenceAction.Replant, L("3. 選んだコミットだけをリモートの上に載せ直す"),
                L("ブランチをリモートと同じ状態にしてから、左で選んだ手元のコミットだけをチェリーピックします。")),
            (DivergenceAction.MatchRemote, L("4. リモートに合わせる"),
                L("手元のブランチをリモートと同じ状態にします (git reset --keep)。手元だけのコミットはスタッシュの「Edamichi 退避」に残ります。作業ツリーの変更は残りますが、ステージは外れます。")),
            (DivergenceAction.ForcePush, L("5. 手元の内容でリモートを上書き"),
                L("リモートのブランチを手元と同じ状態にします (強制プッシュ)。確認した後に誰かがプッシュしていた場合は止まります。")),
            (DivergenceAction.TakeRemoteThenForce, L("6. リモートの新しいコミットを取り込んでから上書き"),
                L("右で選んだリモートのコミットを手元にチェリーピックしてから、手元の内容でリモートを上書きします。")),
        };

    /// <summary>この状況でその方法を選ぶときの注意 (なければ null)。</summary>
    public string? Warning(DivergenceAction a)
    {
        int sameMsg = Info.LocalCommits.Count(c => c.Relation == CommitRelation.SameMessage);
        return a switch
        {
            DivergenceAction.Merge when Info.Kind != DivergenceKind.Normal => L("⚠ 歴史の書き換えが原因なので、同じ内容のコミットが新旧 2 つずつ履歴に残ってしまいます。"),
            DivergenceAction.Rebase when sameMsg > 0 => L($"⚠ 内容が一部違う同名のコミットが {sameMsg} 件あり、コンフリクトになる可能性があります。"),
            DivergenceAction.MatchRemote when Info.LocalUnique > 0 => L($"⚠ 手元だけの新しいコミット {Info.LocalUnique} 件はブランチから外れます (スタッシュの「Edamichi 退避」からあとで戻せます)。"),
            DivergenceAction.ForcePush when Info.RemoteUnique > 0 => L($"⚠ リモートだけの新しいコミット {Info.RemoteUnique} 件が消えます。共有ブランチでは使わないでください。"),
            DivergenceAction.TakeRemoteThenForce => L("⚠ リモートの履歴を書き換えます。同じブランチを使っている人には、取り込み直してもらう必要があります。"),
            _ => null,
        };
    }

    /// <summary>コミットを外したり上書きしたりする (退避なしなら確認する)。</summary>
    public bool Destructive => Action is DivergenceAction.MatchRemote or DivergenceAction.Replant or DivergenceAction.ForcePush or DivergenceAction.TakeRemoteThenForce;
    /// <summary>リモートを上書きする。</summary>
    public bool Overwrites => Action is DivergenceAction.ForcePush or DivergenceAction.TakeRemoteThenForce;

    public string RunText => Action switch
    {
        DivergenceAction.Merge => L("マージする"),
        DivergenceAction.Rebase => L("リベースする"),
        DivergenceAction.Replant => L("載せ直す"),
        DivergenceAction.MatchRemote => L("リモートに合わせる"),
        _ => L("上書きプッシュする"),
    };

    public IReadOnlyList<string> SelectedLocalOldestFirst =>
        Info.LocalCommits.Where(c => c.Selected && !c.IsMerge).Reverse().Select(c => c.Sha).ToList();

    public IReadOnlyList<string> SelectedRemoteOldestFirst =>
        Info.RemoteCommits.Where(c => c.Selected && !c.IsMerge).Reverse().Select(c => c.Sha).ToList();

    /// <summary>実行するコマンドの並び (表示と実行で同じものを使う)。</summary>
    public List<string[]> BuildCommands()
    {
        var i = Info;
        var list = new List<string[]>();
        if (Stash) list.Add(new[] { "stash", "push", "-u", "-m", L("分岐の解決の前に一時退避") });
        switch (Action)
        {
            case DivergenceAction.Merge:
                list.Add(new[] { "merge", "--no-edit", i.Upstream });
                break;
            case DivergenceAction.Rebase:
                list.Add(new[] { "rebase", i.Upstream });
                break;
            case DivergenceAction.Replant:
                list.Add(ResetToUpstream);
                var sel = SelectedLocalOldestFirst;
                if (sel.Count > 0) list.Add(new[] { "cherry-pick" }.Concat(sel).ToArray());
                break;
            case DivergenceAction.MatchRemote:
                list.Add(ResetToUpstream);
                break;
            case DivergenceAction.ForcePush:
                list.Add(GitRepo.ForcePushArgs(i.Remote, i.LocalBranch, i.RemoteBranch, i.UpstreamSha));
                break;
            case DivergenceAction.TakeRemoteThenForce:
                var rsel = SelectedRemoteOldestFirst;
                if (rsel.Count > 0) list.Add(new[] { "cherry-pick" }.Concat(rsel).ToArray());
                list.Add(GitRepo.ForcePushArgs(i.Remote, i.LocalBranch, i.RemoteBranch, i.UpstreamSha));
                break;
        }
        if (Stash) list.Add(new[] { "stash", "pop" });
        return list;
    }

    /// <summary>--no-recurse-submodules: 設定 (submodule.recurse) によっては、サブモジュールの中のコミットしていない変更まで消すため。</summary>
    private string[] ResetToUpstream => new[] { "reset", "--keep", "--no-recurse-submodules", Info.Upstream };

    /// <summary>
    /// ブランチを指定した reset --keep が、コミットしていない変更とぶつかって止まった。
    /// merge --abort なども同じ文で止まるが (HEAD か SHA に戻すので見分けられる)、コンフリクト中はスタッシュできないので、同じ説明は出さない。
    /// </summary>
    public static bool IsKeepBlocked(string output) => System.Text.RegularExpressions.Regex.IsMatch(output,
        @"not uptodate\. Cannot merge[\s\S]*Could not reset index file to revision '(?!HEAD'|[0-9a-f]{40,}')");

    // ---- 実行

    /// <summary>作った退避 (スタッシュ) の SHA。</summary>
    public string? BackupSha { get; private set; }
    /// <summary>一時的にスタッシュして、まだ戻していない変更 (途中で止まった) の SHA。</summary>
    public string? PendingStash { get; private set; }
    public bool StillStashed => PendingStash != null;
    public bool Pushed { get; private set; }

    public async Task ExecuteAsync(GitRepo repo)
    {
        // 画面を開いている間に、ターミナルなどで変わることがある。そのまま進めると、別のブランチやコミットを書き換える
        // (未解決のファイルがあっても、強制プッシュはできる)
        if ((await repo.GetHeadStatusAsync()) with { HasConflicts = false } != new HeadStatus(Info.LocalBranch, Info.LocalSha, RepoState.Normal, false))
            throw new InvalidOperationException(Terms.T(L("確認したあとにブランチの状態が変わったため、何もせずに中止しました。「分岐を解決」を開き直してください")));
        if (Backup) BackupSha = await repo.CreateBackupStashAsync(Info.LocalBranch, Info.LocalSha, L("分岐の解決の前"));
        foreach (var c in BuildCommands())
        {
            if (c[0] == "stash" && c[1] == "push")
            {
                // 退避するものがないと stash push は何も積まずに成功する (サブモジュールの中だけの変更など)。
                // そのまま pop すると、前からあった別のスタッシュや直前の「Edamichi 退避」を取り出して消してしまう
                var before = await repo.StashTopAsync();
                await repo.ExecAsync(c);
                var top = await repo.StashTopAsync();
                PendingStash = top != before ? top : null;
                continue;
            }
            if (c[0] == "stash" && c[1] == "pop")
            {
                if (PendingStash is not { } mine) continue;
                await repo.StashPopByShaAsync(mine);
                PendingStash = null;
                continue;
            }
            if (c[0] == "reset") await repo.RefreshIndexAsync();
            await repo.ExecAsync(c);
            if (c[0] == "push") Pushed = true;
        }
    }

    /// <summary>「元に戻す」(GitRepo.UndoToBackupAsync) の確認の文。いまの状態によって、残るものと失われるものが違う。</summary>
    public static string UndoText(HeadStatus now) =>
        L($"現在のブランチ ({now.Branch ?? "HEAD"}) を、退避したときの状態に戻します。そのあとのコミットは、ブランチから外れます。") + "\n" +
        (now.State != RepoState.Normal ? L("途中の操作は中止し、そこで行った編集は失われます。スタッシュは残ります。")
         : now.HasConflicts ? L("コンフリクトが残っているため、コミットしていない変更は失われます。スタッシュは残ります。")
         : L("コミットしていない変更は、いったんスタッシュしてから戻します (ステージは外れます)。"));

    /// <summary>お知らせの「元に戻す」を押したときに、解決したブランチを開いていない。</summary>
    public string UndoElsewhereText =>
        L($"開いているブランチが {Info.LocalBranch} ではないため、何もせずに中止しました。{Info.LocalBranch} に切り替えてから、スタッシュの「Edamichi 退避」を右クリックして戻してください。");

    /// <summary>終わったときのお知らせ。</summary>
    public string DoneText => Action switch
    {
        DivergenceAction.Merge => L($"{Info.Upstream} をマージで取り込みました。プッシュできます"),
        DivergenceAction.Rebase => L($"{Info.Upstream} の先頭に付け替えました。プッシュできます"),
        DivergenceAction.Replant => L($"{Info.Upstream} の上に {SelectedLocalOldestFirst.Count} 件のコミットを載せ直しました")
                                    + (SelectedLocalOldestFirst.Count > 0 ? L("。通常のプッシュで送れます") : ""),
        DivergenceAction.MatchRemote => L($"{Info.Upstream} と同じ状態にしました"),
        _ => L($"{Info.Upstream} を手元の内容で上書きしました"),
    } + (BackupSha != null ? L($" (今までの状態はスタッシュの「{GitRepo.BackupPrefix} {Info.LocalBranch} @ {Info.LocalSha[..8]}」に退避しています)") : "");
}
