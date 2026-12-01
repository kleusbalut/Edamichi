using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>取り込みのプレビューに使う、実際のリポジトリの情報。</summary>
public sealed class IntegrateData
{
    /// <summary>いまのブランチ (例: feature/login)。</summary>
    public required string Cur { get; init; }
    /// <summary>相手のブランチ (追従: 取り込む main / origin/main、入れる: 切り替える先の main)。</summary>
    public required string Other { get; init; }
    public bool OtherRemote { get; init; }
    /// <summary>自分だけのコミット (Other..Cur。新しい順、先頭の数件) と総数。</summary>
    public List<(string Sha, string Subject)> Mine { get; init; } = new();
    public int MineCount { get; init; }
    /// <summary>相手だけのコミット (Cur..Other) と総数。</summary>
    public List<(string Sha, string Subject)> Incoming { get; init; } = new();
    public int IncomingCount { get; init; }
    public (string Sha, string Subject)? Base { get; init; }
    /// <summary>いまのブランチの上流 (origin/feature/login) と、その位置。</summary>
    public string? CurUpstream { get; init; }
    public string? CurUpstreamSha { get; init; }
    /// <summary>リベースで作り直される、プッシュ済みのコミットの数。</summary>
    public int Published { get; init; }

    /// <summary>いまのブランチ cur と相手 other のコミットを読む (自分だけ・相手だけ・共通の祖先・プッシュ済みの数)。</summary>
    public static async Task<IntegrateData> LoadAsync(GitRepo repo, RefsSnapshot refs, BranchInfo cur, string other)
    {
        var mineTask = repo.ListCommitsAsync(3, $"{other}..HEAD");
        var mineCountTask = repo.CountCommitsAsync($"{other}..HEAD");
        var incTask = repo.ListCommitsAsync(3, $"HEAD..{other}");
        var incCountTask = repo.CountCommitsAsync($"HEAD..{other}");
        var baseTask = repo.MergeBaseAsync("HEAD", other);
        await Task.WhenAll(mineTask, mineCountTask, incTask, incCountTask, baseTask);
        int published = 0;
        if (cur.Upstream != null && mineCountTask.Result > 0 && cur.Upstream != other)
        {
            var unpublished = await repo.CountCommitsAsync("HEAD", "^" + other, "^" + cur.Upstream);
            published = Math.Max(0, mineCountTask.Result - unpublished);
        }
        return new IntegrateData
        {
            Cur = cur.Name,
            Other = other,
            OtherRemote = refs.Remotes.Any(r => r.Name == other),
            Mine = mineTask.Result,
            MineCount = mineCountTask.Result,
            Incoming = incTask.Result,
            IncomingCount = incCountTask.Result,
            Base = baseTask.Result,
            CurUpstream = cur.Upstream,
            CurUpstreamSha = cur.Upstream != null ? refs.Remotes.FirstOrDefault(r => r.Name == cur.Upstream)?.Sha : null,
            Published = published,
        };
    }

    /// <summary>
    /// 「入れる」で切り替える先のローカルブランチ。相手がリモートブランチなら、それを追跡しているローカルブランチ。
    /// 使えなければ null と理由。
    /// </summary>
    public static (string? Local, string? Reason) DeliverTarget(RefsSnapshot refs, string other, BranchInfo cur)
    {
        var local = refs.Locals.FirstOrDefault(b => b.Name == other)
                    ?? refs.Locals.FirstOrDefault(b => b.Upstream == other)
                    ?? refs.Locals.FirstOrDefault(b => other.EndsWith("/" + b.Name) && refs.Remotes.Any(r => r.Name == other));
        if (local == null) return (null, L($"{other} のローカルブランチがないため、切り替えて取り込めません"));
        if (local.Name == cur.Name) return (null, L("相手がいまのブランチと同じです"));
        if (refs.Worktrees.FirstOrDefault(w => !w.IsCurrent && w.Branch == local.Name) is { } wt)
            return (null, L($"{local.Name} はワークツリー {wt.Name} でチェックアウト中です (そちらで取り込んでください)"));
        return (local.Name, null);
    }
}

public enum IntegrateGoal { Follow, Deliver }

/// <summary>プレビューのアニメーションと、結果の要点 (チップ)・実行ボタンの文言。</summary>
public sealed class IntegrateScenario
{
    public List<PFrame> Frames { get; } = new();
    public List<(string Text, string Kind)> Chips { get; } = new();
    public string OkText { get; set; } = L("実行");
    public bool Disabled { get; set; }

    private const int MaxRows = 3;
    private const int MineColor = 2;    // 緑 (GraphCell の色番号)
    private const int OtherColor = 0;   // 青

    private static string Short(string sha) => sha.Length > 8 ? sha[..8] : sha;

    /// <summary>
    /// 出発点: 上から 自分のコミット (右のレーン) → 相手のコミット (左のレーン) → 共通の祖先。
    /// 多いときは「… ほか n 件」に畳む。
    /// </summary>
    private static PFrame Start(IntegrateData d, bool curIsCurrent)
    {
        var f = new PFrame();
        int r = 0;
        var mineIds = new List<string>();
        foreach (var (sha, subj) in d.Mine.Take(MaxRows))
        {
            var id = "m" + mineIds.Count;
            f.Nodes.Add(new PNode { Id = id, R = r++, L = 1, Subject = subj, Sha = Short(sha), Color = MineColor });
            mineIds.Add(id);
        }
        if (d.MineCount > Math.Min(MaxRows, d.Mine.Count))
        {
            f.Nodes.Add(new PNode { Id = "mMore", R = r++, L = 1, More = true, Subject = L($"… ほか {d.MineCount - Math.Min(MaxRows, d.Mine.Count)} 件"), Color = MineColor });
            mineIds.Add("mMore");
        }
        var incIds = new List<string>();
        foreach (var (sha, subj) in d.Incoming.Take(MaxRows))
        {
            var id = "i" + incIds.Count;
            f.Nodes.Add(new PNode { Id = id, R = r++, L = 0, Subject = subj, Sha = Short(sha), Color = OtherColor });
            incIds.Add(id);
        }
        if (d.IncomingCount > Math.Min(MaxRows, d.Incoming.Count))
        {
            f.Nodes.Add(new PNode { Id = "iMore", R = r++, L = 0, More = true, Subject = L($"… ほか {d.IncomingCount - Math.Min(MaxRows, d.Incoming.Count)} 件"), Color = OtherColor });
            incIds.Add("iMore");
        }
        if (d.Base is { } b) f.Nodes.Add(new PNode { Id = "B", R = r, L = 0, Subject = b.Subject, Sha = Short(b.Sha), Color = OtherColor });

        void Chain(List<string> ids)
        {
            for (int i = 0; i + 1 < ids.Count; i++) f.Edges.Add((ids[i], ids[i + 1], 1));
            if (ids.Count > 0 && d.Base != null) f.Edges.Add((ids[^1], "B", 1));
        }
        Chain(mineIds);
        Chain(incIds);

        var curTip = mineIds.FirstOrDefault() ?? "B";
        var otherTip = incIds.FirstOrDefault() ?? "B";
        f.Find(curTip)?.Badges.Add(new PBadge { Text = d.Cur, Current = curIsCurrent });
        f.Find(otherTip)?.Badges.Add(new PBadge { Text = d.Other, Remote = d.OtherRemote, Current = !curIsCurrent });
        // いまのブランチの上流 (プッシュ済みの位置)
        if (d.CurUpstream != null && d.CurUpstream != d.Other && d.CurUpstreamSha != null)
        {
            var at = f.Nodes.FirstOrDefault(n => n.Sha != null && d.CurUpstreamSha.StartsWith(n.Sha, StringComparison.OrdinalIgnoreCase));
            at?.Badges.Add(new PBadge { Text = d.CurUpstream, Remote = true });
        }
        f.Head = curIsCurrent ? curTip : otherTip;
        return f;
    }

    private static string CurTip(PFrame f) => f.Nodes.FirstOrDefault(n => n.Id.StartsWith("m"))?.Id ?? "B";
    private static string OtherTip(PFrame f) => f.Nodes.FirstOrDefault(n => n.Id.StartsWith("i"))?.Id ?? "B";
    private static PBadge? Badge(PFrame f, string text) => f.Nodes.SelectMany(n => n.Badges).FirstOrDefault(b => b.Text == text);

    private static void EditBadge(PFrame f, string text, Action<PBadge> edit)
    {
        if (Badge(f, text) is { } b) edit(b);
    }

    private static void MoveBadge(PFrame f, string text, string toId, Action<PBadge>? edit = null)
    {
        PBadge? found = null;
        foreach (var n in f.Nodes)
        {
            var b = n.Badges.FirstOrDefault(x => x.Text == text);
            if (b != null) { n.Badges.Remove(b); found = b; }
        }
        var nb = found?.Clone() ?? new PBadge { Text = text };
        nb.O = 1;
        edit?.Invoke(nb);
        (f.Find(toId) ?? f.Nodes.FirstOrDefault())?.Badges.Insert(0, nb);
    }

    private static void ShiftDown(PFrame f, int by = 1)
    {
        foreach (var n in f.Nodes) { n.R += by; n.Glow = 0; n.Lift = 0; }
    }

    /// <summary>git の既定のマージコミットのメッセージ (main / master へのマージでは「into …」を付けない)。</summary>
    private static string MergeMessage(string merged, bool remote, string into) =>
        (remote ? $"Merge remote-tracking branch '{merged}'" : $"Merge branch '{merged}'")
        + (into is "main" or "master" ? "" : $" into {into}");

    public static IntegrateScenario Build(IntegrateData d, IntegrateGoal goal, bool rebase, MergeMode mode)
    {
        var s = new IntegrateScenario();
        if (goal == IntegrateGoal.Follow) { if (rebase) s.FollowRebase(d); else s.FollowMerge(d, mode); }
        else { if (rebase) s.DeliverRebase(d); else s.DeliverMerge(d, mode); }
        return s;
    }

    // ---------------------------------------------------------------- 追従 (相手の最新をいまのブランチに)

    private void FollowMerge(IntegrateData d, MergeMode mode)
    {
        OkText = L("マージ");
        var f0 = Start(d, curIsCurrent: true);
        if (d.IncomingCount == 0)
        {
            f0.Caption = L($"**{d.Other}** の変更はすべて **{d.Cur}** に入っています。取り込むものはありません");
            Frames.Add(f0);
            Chips.Add((L("取り込むものはありません"), ""));
            Disabled = true;
            return;
        }
        f0.Caption = L($"いまのブランチは **{d.Cur}**。**{d.Other}** に新しいコミットが {d.IncomingCount} 件あります");
        var f1 = f0.Clone();
        foreach (var n in f1.Nodes.Where(n => n.Id.StartsWith("i"))) n.Glow = 1;
        EditBadge(f1, d.Other, b => b.Lock = true);
        f1.Caption = L($"取り込むのは **{d.Other} の {d.IncomingCount} 件**。{d.Other} は変わりません");
        f1.Dur = 600;
        Frames.Add(f0);
        Frames.Add(f1);

        bool ff = d.MineCount == 0 && mode == MergeMode.Default;
        var f2 = f1.Clone();
        if (ff)
        {
            foreach (var n in f2.Nodes) n.Glow = 0;
            MoveBadge(f2, d.Cur, OtherTip(f2));
            f2.Head = OtherTip(f2);
            f2.Caption = L($"**fast-forward**: 新しいコミットは作らず、{d.Cur} の位置を進めるだけです");
            f2.Dur = 900;
            Frames.Add(f2);
            Chips.Add((L("コミットは増えない"), "ok"));
            Chips.Add((L("履歴は一直線のまま"), "ok"));
        }
        else if (mode == MergeMode.Squash)
        {
            var curTip = CurTip(f2);
            ShiftDown(f2);
            f2.Nodes.Insert(0, new PNode { Id = "X", R = 0, L = d.MineCount == 0 ? 0 : 1, Staged = true, Color = MineColor,
                Subject = L($"{d.Other} の {d.IncomingCount} 件をまとめた変更 (ステージ済み・まだコミットではない)") });
            f2.Edges.Add(("X", curTip, 1));
            f2.Head = "X";
            f2.Caption = L($"{d.Other} の変更を **1 つにまとめてステージ** します。コミットは自分で行います");
            f2.Dur = 1000;
            Frames.Add(f2);
            Chips.Add((L("あとで自分でコミット"), "warn"));
            Chips.Add((L($"{d.Other} と合流した記録は残らない"), ""));
        }
        else
        {
            var curTip = CurTip(f2);
            var otherTip = OtherTip(f2);
            ShiftDown(f2);
            f2.Nodes.Insert(0, new PNode { Id = "X", R = 0, L = 1, Merge = true, Bold = true, Color = MineColor,
                Subject = MergeMessage(d.Other, d.OtherRemote, d.Cur), Sha = L("(新規)") });
            MoveBadge(f2, d.Cur, "X", b => b.Current = true);
            f2.Edges.Add(("X", curTip, 1));
            f2.Edges.Add(("X", otherTip, 1));
            f2.Head = "X";
            f2.Caption = L("**マージコミットが 1 つ** 増えて、2 本の線が合流します");
            f2.Dur = 1100;
            Frames.Add(f2);
            Chips.Add((L("コミット +1 (マージコミット)"), "ok"));
            Chips.Add((L("既存のコミットの SHA は変わらない"), "ok"));
            Chips.Add((L("履歴は分岐したまま残る"), ""));
        }
        var f3 = Frames[^1].Clone();
        f3.Caption = mode == MergeMode.Squash
            ? L("完了後: ローカル変更の画面でメッセージを確認して **コミット** してください")
            : L($"完了: **{d.Cur}** に {d.Other} の変更が入りました。{(ff ? "" : L("既存のコミットはそのままです"))}");
        f3.Dur = 300;
        f3.Hold = 1200;
        Frames.Add(f3);
        Chips.Add((L($"{d.Other} は変わらない"), "lock"));
    }

    private void FollowRebase(IntegrateData d)
    {
        OkText = L("リベース");
        var f0 = Start(d, curIsCurrent: true);
        if (d.IncomingCount == 0)
        {
            f0.Caption = L($"**{d.Cur}** はすでに **{d.Other}** の先頭の上にあります。付け替えるものはありません");
            Frames.Add(f0);
            Chips.Add((L("付け替えるものはありません"), ""));
            Disabled = true;
            return;
        }
        f0.Caption = L($"いまのブランチは **{d.Cur}**。**{d.Other}** に新しいコミットが {d.IncomingCount} 件あります");
        Frames.Add(f0);
        if (d.MineCount == 0)
        {
            var g = f0.Clone();
            MoveBadge(g, d.Cur, OtherTip(g));
            g.Head = OtherTip(g);
            g.Caption = L($"自分のコミットがないので、{d.Cur} の位置を **{d.Other} の先頭へ進める** だけです");
            Frames.Add(g);
            Chips.Add((L("コミットは作り直されない"), "ok"));
            Chips.Add((L("履歴は一直線"), "ok"));
            Chips.Add((L($"{d.Other} は変わらない"), "lock"));
            return;
        }

        var f1 = f0.Clone();
        foreach (var n in f1.Nodes.Where(n => n.Id.StartsWith("m"))) n.Lift = 1;
        EditBadge(f1, d.Other, b => b.Lock = true);
        f1.Caption = L($"**自分のコミット {d.MineCount} 件** を持ち上げます");
        f1.Dur = 600;
        Frames.Add(f1);

        // 付け替え: 自分のコミットを相手の先頭の上 (左のレーン) へ。元の場所には点線の抜け殻
        var f2 = f1.Clone();
        var mine = f2.Nodes.Where(n => n.Id.StartsWith("m")).ToList();
        var inc = f2.Nodes.Where(n => n.Id.StartsWith("i")).ToList();
        var otherTip = OtherTip(f2);
        var upstream = d.CurUpstream != null ? Badge(f2, d.CurUpstream) : null;
        var upstreamNode = upstream != null ? f2.Nodes.First(n => n.Badges.Contains(upstream)) : null;
        int r = 0;
        foreach (var n in mine)
        {
            n.R = r++; n.L = 0; n.Lift = 0; n.Color = OtherColor;
            if (!n.More) { n.Sha = L("新しい SHA"); n.ShaHi = true; }
            n.Badges.RemoveAll(b => b.Text == d.CurUpstream);
        }
        foreach (var n in inc) { n.R = r++; n.Glow = 0; }
        var ghosts = new List<PNode>();
        foreach (var src in f1.Nodes.Where(n => n.Id.StartsWith("m")))
        {
            var gnode = new PNode { Id = "g" + src.Id, R = r++, L = 1, Ghost = true, O = 0.55, Subject = src.Subject, Sha = src.Sha, Color = MineColor, More = src.More };
            if (upstreamNode != null && upstreamNode.Id == src.Id) gnode.Badges.Add(new PBadge { Text = d.CurUpstream!, Remote = true });
            ghosts.Add(gnode);
        }
        f2.Nodes.AddRange(ghosts);
        if (f2.Find("B") is { } bnode) bnode.R = r;
        f2.Edges.Clear();
        var chainMine = mine.Select(n => n.Id).ToList();
        for (int i = 0; i + 1 < chainMine.Count; i++) f2.Edges.Add((chainMine[i], chainMine[i + 1], 1));
        f2.Edges.Add((chainMine[^1], otherTip, 1));
        var chainInc = inc.Select(n => n.Id).ToList();
        for (int i = 0; i + 1 < chainInc.Count; i++) f2.Edges.Add((chainInc[i], chainInc[i + 1], 1));
        if (chainInc.Count > 0 && d.Base != null) f2.Edges.Add((chainInc[^1], "B", 1));
        var chainG = ghosts.Select(n => n.Id).ToList();
        for (int i = 0; i + 1 < chainG.Count; i++) f2.Edges.Add((chainG[i], chainG[i + 1], 1));
        if (d.Base != null) f2.Edges.Add((chainG[^1], "B", 1));
        f2.Head = chainMine[0];
        f2.Caption = L($"{d.Other} の先頭に付け替えて **作り直し** ます。**SHA が変わります**");
        f2.Dur = 1300;
        Frames.Add(f2);

        var f3 = f2.Clone();
        bool pushed = d.Published > 0 && upstreamNode != null;
        if (pushed)
        {
            foreach (var gnode in f3.Nodes.Where(n => n.Ghost)) foreach (var b in gnode.Badges) b.Warn = true;
            f3.Caption = L($"リモート ({d.CurUpstream}) には元のコミットが残るので、**強制プッシュ** が必要になります");
        }
        else
        {
            foreach (var gnode in f3.Nodes.Where(n => n.Ghost)) gnode.O = 0;
            f3.Edges = f3.Edges.Where(e => !e.From.StartsWith("g")).ToList();
            if (f3.Find("B") is { } b3) b3.R = chainMine.Count + chainInc.Count;
            f3.Caption = L($"完了: 履歴が **1 本の線** になりました ({d.Cur} の {d.MineCount} 件は作り直し)");
        }
        f3.Dur = 700;
        f3.Hold = 1200;
        Frames.Add(f3);

        Chips.Add((L("履歴が一直線になる"), "ok"));
        Chips.Add((L($"自分の {d.MineCount} 件の SHA が変わる"), "warn"));
        if (d.Published > 0) Chips.Add((L($"プッシュ済み {d.Published} 件 → 強制プッシュが必要"), "bad"));
        Chips.Add((L($"{d.Other} は変わらない"), "lock"));
    }

    // ---------------------------------------------------------------- 入れる (いまのブランチを相手に)

    private void DeliverMerge(IntegrateData d, MergeMode mode)
    {
        OkText = L($"{d.Other} に切り替えてマージ");
        var f0 = Start(d, curIsCurrent: true);
        if (d.MineCount == 0)
        {
            f0.Caption = L($"**{d.Cur}** の変更はすべて **{d.Other}** に入っています。入れるものはありません");
            Frames.Add(f0);
            Chips.Add((L("入れるものはありません"), ""));
            Disabled = true;
            return;
        }
        f0.Caption = L($"**{d.Cur}** の作業 ({d.MineCount} 件) を **{d.Other}** に入れます");
        Frames.Add(f0);

        var f1 = f0.Clone();
        EditBadge(f1, d.Cur, b => b.Current = false);
        EditBadge(f1, d.Other, b => b.Current = true);
        f1.Head = OtherTip(f1);
        f1.Caption = L($"まず **{d.Other} に切り替え** ます");
        f1.Dur = 700;
        Frames.Add(f1);

        var f2 = f1.Clone();
        foreach (var n in f2.Nodes.Where(n => n.Id.StartsWith("m"))) n.Glow = 1;
        EditBadge(f2, d.Cur, b => b.Lock = true);
        f2.Caption = L($"取り込むのは **{d.Cur} の {d.MineCount} 件**。{d.Cur} は変わりません");
        f2.Dur = 600;
        Frames.Add(f2);

        bool ff = d.IncomingCount == 0 && mode == MergeMode.Default;
        var f3 = f2.Clone();
        if (ff)
        {
            foreach (var n in f3.Nodes) n.Glow = 0;
            MoveBadge(f3, d.Other, CurTip(f3), b => b.Current = true);
            f3.Head = CurTip(f3);
            f3.Caption = L($"**fast-forward**: {d.Other} の位置を {d.Cur} の先頭まで進めるだけです");
            Chips.Add((L("コミットは増えない"), "ok"));
        }
        else if (mode == MergeMode.Squash)
        {
            var otherTip = OtherTip(f3);
            ShiftDown(f3);
            f3.Nodes.Insert(0, new PNode { Id = "X", R = 0, L = 0, Staged = true, Color = OtherColor,
                Subject = L($"{d.Cur} の {d.MineCount} 件をまとめた変更 (ステージ済み・まだコミットではない)") });
            f3.Edges.Add(("X", otherTip, 1));
            f3.Head = "X";
            f3.Caption = L($"{d.Cur} の変更を **1 つにまとめてステージ** します。コミットは自分で行います");
            Chips.Add((L("あとで自分でコミット"), "warn"));
        }
        else
        {
            var curTip = CurTip(f3);
            var otherTip = OtherTip(f3);
            ShiftDown(f3);
            f3.Nodes.Insert(0, new PNode { Id = "X", R = 0, L = 0, Merge = true, Bold = true, Color = OtherColor,
                Subject = MergeMessage(d.Cur, false, d.Other), Sha = L("(新規)") });
            MoveBadge(f3, d.Other, "X", b => b.Current = true);
            f3.Edges.Add(("X", otherTip, 1));
            f3.Edges.Add(("X", curTip, 1));
            f3.Head = "X";
            f3.Caption = L($"{d.Other} に **マージコミット** ができて、{d.Cur} の線が合流します");
            Chips.Add((L("コミット +1 (マージコミット)"), "ok"));
        }
        f3.Dur = 1100;
        Frames.Add(f3);
        var f4 = f3.Clone();
        f4.Caption = L($"完了: **{d.Other}** に {d.Cur} の変更が入りました。次はプッシュ (または PR でマージ)");
        f4.Dur = 300;
        f4.Hold = 1200;
        Frames.Add(f4);
        Chips.Insert(0, (L($"{d.Other} に切り替える"), "warn"));
        Chips.Add((L($"{d.Cur} は変わらない"), "lock"));
    }

    private void DeliverRebase(IntegrateData d)
    {
        OkText = L("実行できません");
        Disabled = true;
        var f0 = Start(d, curIsCurrent: true);
        f0.Caption = L($"**{d.Cur}** を **{d.Other}** に入れる、をリベースで行うと…");
        Frames.Add(f0);
        var f1 = f0.Clone();
        EditBadge(f1, d.Cur, b => b.Current = false);
        EditBadge(f1, d.Other, b => b.Current = true);
        f1.Head = OtherTip(f1);
        foreach (var n in f1.Nodes.Where(n => n.Id.StartsWith("i"))) n.Lift = 1;
        f1.Danger = 1;
        f1.Dur = 700;
        f1.Caption = L($"⛔ 共有の **{d.Other}** のコミットを作り直すことになります。ふつうは使いません。マージにするか、追従でリベースしてから PR でマージしてください");
        Frames.Add(f1);
        Chips.Add((L($"{d.Other} の履歴を書き換える"), "bad"));
        Chips.Add((L("同じブランチを使う全員に影響"), "bad"));
    }

    // ---------------------------------------------------------------- プルリクエストのマージ (GitHub で行う)

    /// <summary>
    /// プルリクエストのマージのプレビュー。d.Cur = プルリクエストのブランチ (head)、d.Other = 取り込み先 (base)。
    /// method: merge (マージコミット) / squash (1 つにまとめる) / rebase (付け直す)。マージは GitHub で行うので、手元の HEAD は動かない。
    /// そのあと head のブランチを消す・取り込み先をチェックアウトする、も順に見せる。
    /// </summary>
    public static IntegrateScenario PullRequestMerge(IntegrateData d, string method, string number, string? squashTitle, bool deleteBranch, bool checkoutBase)
    {
        var s = new IntegrateScenario();
        var head = d.Cur;
        var @base = d.Other;
        var f0 = Start(d, curIsCurrent: false);
        f0.Head = null;   // GitHub で行うので、手元のいまの位置は関係ない
        EditBadge(f0, @base, b => { b.Current = false; b.Remote = true; });
        EditBadge(f0, head, b => b.Remote = true);
        f0.Caption = L($"プルリクエスト {number}: **{head}** のコミット {d.MineCount} 件を **{@base}** に入れます (GitHub で行います)");
        s.Frames.Add(f0);

        var f1 = f0.Clone();
        foreach (var n in f1.Nodes.Where(n => n.Id.StartsWith("m"))) n.Glow = 1;
        EditBadge(f1, head, b => b.Lock = true);
        f1.Caption = L($"取り込むのは **{head} の {d.MineCount} 件**。{head} は変わりません");
        f1.Dur = 600;
        s.Frames.Add(f1);

        var f2 = f1.Clone();
        foreach (var n in f2.Nodes) n.Glow = 0;
        var curTip = CurTip(f2);
        var otherTip = OtherTip(f2);
        if (method == "squash")
        {
            ShiftDown(f2);
            f2.Nodes.Insert(0, new PNode { Id = "X", R = 0, L = 0, Bold = true, Color = OtherColor,
                Subject = squashTitle is { Length: > 0 } t ? t : L($"{head} の {d.MineCount} 件をまとめたコミット ({number})"), Sha = L("(新規)") });
            f2.Edges.Add(("X", otherTip, 1));
            MoveBadge(f2, @base, "X", b => { b.Remote = true; b.Current = false; });
            f2.Caption = L($"{head} の {d.MineCount} 件を **1 つのコミットにまとめて** {@base} に追加します");
            s.Chips.Add((L($"コミット +1 ({d.MineCount} 件をまとめたもの)"), "ok"));
            s.Chips.Add((L($"{head} の個々のコミットは {@base} の履歴に残らない"), ""));
        }
        else if (method == "rebase")
        {
            // head のコミットを、取り込み先の先頭に 1 つずつ付け直す (SHA が変わる)
            var mine = f2.Nodes.Where(n => n.Id.StartsWith("m")).ToList();
            ShiftDown(f2, mine.Count);
            string below = otherTip;
            for (int i = mine.Count - 1; i >= 0; i--)
            {
                var id = "r" + i;
                f2.Nodes.Insert(0, new PNode { Id = id, R = i, L = 0, Color = OtherColor, More = mine[i].More, Subject = mine[i].Subject,
                    Sha = mine[i].More ? null : L("(新規)"), ShaHi = !mine[i].More });
                f2.Edges.Add((id, below, 1));
                below = id;
            }
            MoveBadge(f2, @base, "r0", b => { b.Remote = true; b.Current = false; });
            f2.Caption = L($"{head} のコミットを {@base} の先頭に **1 つずつ付け直し** ます。付け直したコミットは SHA が変わります");
            s.Chips.Add((L($"コミット +{d.MineCount} (付け直したもの)"), "ok"));
            s.Chips.Add((L("付け直したコミットは SHA が変わる"), "warn"));
            s.Chips.Add((L("マージコミットは作らない"), ""));
        }
        else
        {
            ShiftDown(f2);
            f2.Nodes.Insert(0, new PNode { Id = "X", R = 0, L = 0, Merge = true, Bold = true, Color = OtherColor,
                Subject = $"Merge pull request {number} from {head}", Sha = L("(新規)") });
            f2.Edges.Add(("X", otherTip, 1));
            f2.Edges.Add(("X", curTip, 1));
            MoveBadge(f2, @base, "X", b => { b.Remote = true; b.Current = false; });
            f2.Caption = L($"{@base} に **マージコミット** ができて、{head} の線が合流します");
            s.Chips.Add((L("コミット +1 (マージコミット)"), "ok"));
            s.Chips.Add((L("既存のコミットの SHA は変わらない"), "ok"));
        }
        f2.Dur = 1100;
        s.Frames.Add(f2);

        var last = f2;
        if (deleteBranch)
        {
            var f3 = last.Clone();
            EditBadge(f3, head, b => b.O = 0);
            f3.Caption = L($"マージしたあと、リモートの **{head}** を削除します (GitHub のページからあとで復元できます)");
            f3.Dur = 700;
            s.Frames.Add(f3);
            s.Chips.Add((L($"{head} を削除"), "warn"));
            last = f3;
        }
        if (checkoutBase)
        {
            var f4 = last.Clone();
            var top = f4.Nodes.FirstOrDefault(n => n.Badges.Any(b => b.Text == @base))?.Id;
            EditBadge(f4, @base, b => { b.Current = true; b.Remote = false; });
            f4.Head = top;
            f4.Caption = L($"手元を **{@base}** に切り替えて、プルで最新にします");
            f4.Dur = 700;
            s.Frames.Add(f4);
            s.Chips.Add((L($"手元を {@base} に切り替える"), ""));
            last = f4;
        }
        var fEnd = last.Clone();
        fEnd.Caption = L($"完了: **{@base}** に {head} の変更が入りました");
        fEnd.Dur = 300;
        fEnd.Hold = 1400;
        s.Frames.Add(fEnd);
        s.Chips.Add((L($"{head} は変わらない"), "lock"));
        return s;
    }
}
