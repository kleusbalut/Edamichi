using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>「このコミットを取り消す」のプレビューに使う情報。</summary>
public sealed class UndoData
{
    public required string Branch { get; init; }
    public required (string Sha, string Subject) Target { get; init; }
    /// <summary>取り消すコミットの変更の量 (+追加 / −削除)。</summary>
    public int Added { get; init; }
    public int Deleted { get; init; }
    public (string Sha, string Subject)? Parent { get; init; }
    /// <summary>取り消すコミットより新しいコミット (新しい順、先頭の数件) と総数。</summary>
    public List<(string Sha, string Subject)> Above { get; init; } = new();
    public int AboveCount { get; init; }
    /// <summary>取り消すコミットがいまのブランチの履歴にあるか (リセットはそのときだけ)。</summary>
    public bool OnBranch { get; init; }
    /// <summary>プッシュ済み (リモートのブランチに含まれる) か。</summary>
    public bool TargetPushed { get; init; }
    public bool HeadPushed { get; init; }
    public string? Upstream { get; init; }
    public bool IsMerge { get; init; }
    /// <summary>リセットで取り消せるか (いまのブランチの履歴にあり、最初のコミットではない)。</summary>
    public bool CanReset => OnBranch && Parent != null;
    /// <summary>おすすめ: プッシュ済み (かリセットできない) ならリバート、手元だけならリセット。</summary>
    public bool RecommendRevert => HeadPushed || TargetPushed || !CanReset;

    /// <summary>コミットを取り消すときの情報を git から読む。</summary>
    public static async Task<UndoData> LoadAsync(GitRepo repo, RefsSnapshot refs, CommitInfo c)
    {
        var parentSha = c.Parents.FirstOrDefault();
        var onBranch = await repo.IsAncestorAsync(c.Sha, "HEAD");
        var aboveTask = onBranch ? repo.ListCommitsAsync(3, $"{c.Sha}..HEAD") : Task.FromResult(new List<(string, string)>());
        var aboveCountTask = onBranch ? repo.CountCommitsAsync($"{c.Sha}..HEAD") : Task.FromResult(0);
        var parentTask = parentSha != null ? repo.ListCommitsAsync(1, parentSha) : Task.FromResult(new List<(string, string)>());
        var statTask = repo.ShortStatAsync(c.Sha);
        var pushedTask = repo.IsOnRemoteAsync(c.Sha);
        var headPushedTask = refs.HeadSha != null ? repo.IsOnRemoteAsync(refs.HeadSha) : Task.FromResult(false);
        await Task.WhenAll(aboveTask, aboveCountTask, parentTask, statTask, pushedTask, headPushedTask);
        return new UndoData
        {
            Branch = refs.CurrentBranch ?? "HEAD",
            Target = (c.Sha, c.Subject),
            Added = statTask.Result.Added,
            Deleted = statTask.Result.Deleted,
            Parent = parentTask.Result.Count > 0 ? parentTask.Result[0] : null,
            Above = aboveTask.Result,
            AboveCount = aboveCountTask.Result,
            OnBranch = onBranch,
            TargetPushed = pushedTask.Result,
            HeadPushed = onBranch && headPushedTask.Result,
            Upstream = refs.Current?.Upstream,
            IsMerge = c.IsMerge,
        };
    }
}

/// <summary>取り消し方 (リバート / リセット) ごとのアニメーションと要点。</summary>
public static class UndoScenario
{
    private static string Short(string sha) => sha.Length > 8 ? sha[..8] : sha;
    private const int Max = 3;

    private static PFrame Start(UndoData d)
    {
        var f = new PFrame();
        int r = 0;
        var ids = new List<string>();
        foreach (var (sha, subj) in d.Above.Take(Max))
        {
            var id = "a" + ids.Count;
            f.Nodes.Add(new PNode { Id = id, R = r++, L = 0, Subject = subj, Sha = Short(sha) });
            ids.Add(id);
        }
        if (d.AboveCount > Math.Min(Max, d.Above.Count))
        {
            f.Nodes.Add(new PNode { Id = "aMore", R = r++, L = 0, More = true, Subject = L($"… ほか {d.AboveCount - Math.Min(Max, d.Above.Count)} 件") });
            ids.Add("aMore");
        }
        var stat = d.Added + d.Deleted > 0 ? $"   +{d.Added} −{d.Deleted}" : "";
        f.Nodes.Add(new PNode { Id = "T", R = r++, L = 0, Subject = d.Target.Subject + stat, Sha = Short(d.Target.Sha), Bold = true });
        ids.Add("T");
        if (d.Parent is { } p)
        {
            f.Nodes.Add(new PNode { Id = "P", R = r, L = 0, Subject = p.Subject, Sha = Short(p.Sha) });
            ids.Add("P");
        }
        for (int i = 0; i + 1 < ids.Count; i++) f.Edges.Add((ids[i], ids[i + 1], 1));
        var top = f.Nodes[0];
        if (d.OnBranch) top.Badges.Add(new PBadge { Text = d.Branch, Current = true });
        if (d.Upstream != null && d.HeadPushed && d.OnBranch) top.Badges.Add(new PBadge { Text = d.Upstream, Remote = true });
        f.Head = top.Id;
        return f;
    }

    public static IntegrateScenario Revert(UndoData d)
    {
        var s = new IntegrateScenario { OkText = L("リバート") };
        var f0 = Start(d);
        f0.N("T").Glow = 1;
        f0.Caption = L($"取り消したいのは **{d.Target.Subject}**") + (d.Added + d.Deleted > 0 ? $" (+{d.Added} −{d.Deleted})" : "");
        f0.Dur = 600;
        s.Frames.Add(f0);

        var f1 = f0.Clone();
        var oldTop = f1.Nodes[0].Id;
        foreach (var n in f1.Nodes) n.R += 1;
        f1.N("T").Glow = 0.5;
        var inverse = d.Added + d.Deleted > 0 ? $"   −{d.Added} +{d.Deleted}" : "";
        var x = new PNode
        {
            Id = "X", R = 0, L = 0, Color = 2, Bold = true, Sha = L("(新規)"), ShaHi = true,
            Subject = $"↩ Revert \"{d.Target.Subject}\"{inverse}",
        };
        foreach (var b in f1.Nodes[0].Badges.Where(b => b.Current).ToList()) { f1.Nodes[0].Badges.Remove(b); x.Badges.Add(b.Clone()); }
        f1.Nodes.Insert(0, x);
        f1.Edges.Add(("X", oldTop, 1));
        f1.Head = "X";
        f1.Caption = L("変更を **打ち消すコミット** を一番上に追加します (追加した行は削除、削除した行は元に戻る)");
        f1.Dur = 1000;
        s.Frames.Add(f1);

        var f2 = f1.Clone();
        f2.Caption = L($"完了: **{d.Target.Subject}** の変更は消え、元のコミットも履歴に残ります。そのままプッシュできます");
        f2.Dur = 300;
        f2.Hold = 1200;
        s.Frames.Add(f2);

        s.Chips.Add((L("元のコミットは履歴に残る"), "ok"));
        s.Chips.Add((L("コミット +1 (打ち消し)"), "ok"));
        s.Chips.Add((d.TargetPushed ? L("プッシュ済みでも安全 (強制プッシュ不要)") : L("強制プッシュ不要"), "ok"));
        if (d.IsMerge) s.Chips.Add((L("マージの取り消し: 取り込んだ側の変更を外す (第 1 親に戻す)"), "warn"));
        return s;
    }

    public static IntegrateScenario Reset(UndoData d, bool keepChanges)
    {
        var s = new IntegrateScenario { OkText = keepChanges ? L("リセット (変更は残す)") : L("リセット (変更も消す)") };
        var f0 = Start(d);
        if (!d.OnBranch || d.Parent == null)
        {
            f0.Caption = !d.OnBranch
                ? L($"このコミットは **{d.Branch}** の履歴にないので、リセットでは取り消せません。リバートを使ってください")
                : L("最初のコミットはリセットで取り消せません。リバートを使ってください");
            f0.Danger = 1;
            s.Frames.Add(f0);
            s.Chips.Add((L("リセットは使えません"), "bad"));
            s.Disabled = true;
            return s;
        }
        f0.N("T").Glow = 1;
        f0.Caption = L($"取り消したいのは **{d.Target.Subject}**") + (d.AboveCount > 0 ? L($" (その上に {d.AboveCount} 件)") : "");
        f0.Dur = 600;
        s.Frames.Add(f0);

        // ブランチの位置を、取り消すコミットの 1 つ前へ。上のコミットは履歴から外れる (点線)
        var f1 = f0.Clone();
        foreach (var n in f1.Nodes.Where(n => n.Id != "P"))
        {
            n.Ghost = true;
            n.O = 0.5;
            n.Glow = 0;
            n.Lift = 0.6;
        }
        var top = f1.Nodes[0];
        var cur = top.Badges.FirstOrDefault(b => b.Current);
        if (cur != null) { top.Badges.Remove(cur); f1.N("P").Badges.Insert(0, cur.Clone()); }
        var remote = top.Badges.FirstOrDefault(b => b.Remote);
        if (remote != null) remote.Warn = true;
        f1.Head = "P";
        var removed = d.AboveCount + 1;
        f1.Caption = L($"**{d.Branch}** を 1 つ前のコミットまで戻します。{removed} 件のコミットが履歴から外れます");
        f1.Dur = 1100;
        s.Frames.Add(f1);

        var f2 = f1.Clone();
        foreach (var n in f2.Nodes.Where(n => n.Ghost)) { n.O = 0.3; n.Lift = 0; }
        f2.Caption = keepChanges
            ? L("完了: コミットは消えますが、**変更はローカル変更に残ります** (直してコミットし直せます)")
            : L("完了: コミットも **変更も消えます**");
        f2.Dur = 500;
        f2.Hold = 1200;
        s.Frames.Add(f2);

        s.Chips.Add((L($"コミット {removed} 件が履歴から外れる"), "warn"));
        s.Chips.Add(keepChanges ? (L("変更はローカル変更に残る"), "ok") : (L("変更も消える (元に戻せない)"), "bad"));
        if (d.HeadPushed) s.Chips.Add((L("プッシュ済み → 強制プッシュが必要 (共有ブランチでは避ける)"), "bad"));
        else s.Chips.Add((L("まだプッシュしていないので安全"), "ok"));
        return s;
    }
}
