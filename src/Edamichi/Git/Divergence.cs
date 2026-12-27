using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Edamichi.Git;

/// <summary>片側だけにあるコミットが、反対側のどれに当たるか。</summary>
public enum CommitRelation
{
    /// <summary>こちら側にしかない新しいコミット。</summary>
    Unique,
    /// <summary>反対側に同じ変更内容のコミットがある (メッセージ変更・リベースなどで作り直された)。</summary>
    SamePatch,
    /// <summary>反対側に同じメッセージのコミットがある (アメンド等で内容も少し変わった)。</summary>
    SameMessage,
}

/// <summary>分岐の原因。</summary>
public enum DivergenceKind
{
    /// <summary>普通の分岐: 両側にそれぞれ別の新しいコミットがある。</summary>
    Normal,
    /// <summary>リモート側で歴史が書き換えられた (強制プッシュされた)。</summary>
    RemoteRewritten,
    /// <summary>手元で歴史を書き換えた (アメンド・リベースしたがまだプッシュしていない)。</summary>
    LocalRewritten,
}

/// <summary>分岐の解決画面に並べるコミット。</summary>
public sealed class DivergenceCommit : INotifyPropertyChanged
{
    private bool _selected;

    public required string Sha { get; init; }
    public required string Subject { get; init; }
    public required string Author { get; init; }
    public required DateTimeOffset AuthorDate { get; init; }
    public required DateTimeOffset CommitDate { get; init; }
    public bool IsMerge { get; init; }
    public CommitRelation Relation { get; set; } = CommitRelation.Unique;
    /// <summary>反対側で対応するコミット。</summary>
    public string? MatchSha { get; set; }

    public string ShortSha => Sha[..8];
    public string DateText => AuthorDate.LocalDateTime.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture);
    public string RelationText => Edamichi.Terms.T(Relation switch
    {
        CommitRelation.SamePatch => L($"反対側と同じ変更 ({MatchSha?[..8]})"),
        CommitRelation.SameMessage => L($"反対側に同じメッセージ ({MatchSha?[..8]}) — 内容は一部違う"),
        _ => IsMerge ? L("マージコミット") : L("こちらだけの新しいコミット"),
    });
    public bool IsUnique => Relation == CommitRelation.Unique;

    /// <summary>付け替え・取り込みの対象にするか (チェックボックス)。</summary>
    public bool Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; OnChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

/// <summary>ローカルブランチと追跡先 (上流) の分岐の状況。</summary>
public sealed class DivergenceInfo
{
    public required string LocalBranch { get; init; }
    public required string Upstream { get; init; }       // origin/main
    public required string Remote { get; init; }         // origin
    public required string RemoteBranch { get; init; }   // main
    public required string LocalSha { get; init; }
    public required string UpstreamSha { get; init; }
    public string? MergeBase { get; init; }
    public string MergeBaseSubject { get; init; } = "";
    /// <summary>手元だけにあるコミット (新しい順)。</summary>
    public List<DivergenceCommit> LocalCommits { get; } = new();
    /// <summary>リモートだけにあるコミット (新しい順)。</summary>
    public List<DivergenceCommit> RemoteCommits { get; } = new();
    public DivergenceKind Kind { get; set; }

    public int LocalUnique => LocalCommits.Count(c => c.IsUnique && !c.IsMerge);
    public int RemoteUnique => RemoteCommits.Count(c => c.IsUnique && !c.IsMerge);
    public int Matched => LocalCommits.Count(c => !c.IsUnique);
    public bool IsDiverged => LocalCommits.Count > 0 && RemoteCommits.Count > 0;
}

public static class DivergenceAnalyzer
{
    private const char US = '\x1f';

    /// <summary>
    /// local と upstream の分岐を調べる。
    /// 同じ変更のコミットは git patch-id で、メッセージだけ同じものは件名と作者で対応付け、
    /// 対応したコミットのコミット日時の新しい側を「書き換えた側」とみなす。
    /// </summary>
    public static async Task<DivergenceInfo?> AnalyzeAsync(string root, string local, string upstream, string remote)
    {
        async Task<GitResult> G(params string[] a) => await GitRunner.RunAsync(root, a);

        var head = "refs/heads/" + local;   // 短い名前だと、同じ名前のタグがあるときにタグを指す
        var localSha = (await G("rev-parse", "--verify", head)).Stdout.Trim();
        var upSha = (await G("rev-parse", "--verify", upstream)).Stdout.Trim();
        if (localSha.Length == 0 || upSha.Length == 0) return null;
        var mb = await G("merge-base", head, upstream);
        string? mergeBase = mb.Ok ? mb.Stdout.Trim() : null;
        var mbSubject = mergeBase != null ? (await G("log", "-1", "--format=%s", mergeBase)).Stdout.Trim() : "";

        var info = new DivergenceInfo
        {
            LocalBranch = local,
            Upstream = upstream,
            Remote = remote,
            RemoteBranch = upstream.StartsWith(remote + "/", StringComparison.Ordinal) ? upstream[(remote.Length + 1)..] : upstream,
            LocalSha = localSha,
            UpstreamSha = upSha,
            MergeBase = mergeBase,
            MergeBaseSubject = mbSubject,
        };
        info.LocalCommits.AddRange(await ListAsync(root, $"{upstream}..{head}"));
        info.RemoteCommits.AddRange(await ListAsync(root, $"{head}..{upstream}"));

        // 同じ変更内容 (patch-id) で対応付け
        var lp = await PatchIdsAsync(root, $"{upstream}..{head}");
        var rp = await PatchIdsAsync(root, $"{head}..{upstream}");
        var rByPatch = rp.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);
        var lByPatch = lp.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.First().Key);
        foreach (var c in info.LocalCommits)
            if (lp.TryGetValue(c.Sha, out var pid) && rByPatch.TryGetValue(pid, out var other)) { c.Relation = CommitRelation.SamePatch; c.MatchSha = other; }
        foreach (var c in info.RemoteCommits)
            if (rp.TryGetValue(c.Sha, out var pid) && lByPatch.TryGetValue(pid, out var other)) { c.Relation = CommitRelation.SamePatch; c.MatchSha = other; }

        // 残りは件名 + 作者が同じものを対応付け (アメンドで内容も変わった場合)
        var remoteFree = info.RemoteCommits.Where(c => c.IsUnique && !c.IsMerge).ToList();
        foreach (var c in info.LocalCommits.Where(c => c.IsUnique && !c.IsMerge))
        {
            var m = remoteFree.FirstOrDefault(r => r.Subject == c.Subject && r.Author == c.Author);
            if (m == null) continue;
            remoteFree.Remove(m);
            c.Relation = m.Relation = CommitRelation.SameMessage;
            c.MatchSha = m.Sha;
            m.MatchSha = c.Sha;
        }

        // どちら側で書き換えたか: 対応したコミットのコミット日時が新しい側
        int remoteNewer = 0, localNewer = 0;
        var remoteBySha = info.RemoteCommits.ToDictionary(c => c.Sha);
        foreach (var c in info.LocalCommits.Where(c => c.MatchSha != null))
        {
            if (!remoteBySha.TryGetValue(c.MatchSha!, out var r)) continue;
            if (r.CommitDate > c.CommitDate) remoteNewer++;
            else if (c.CommitDate > r.CommitDate) localNewer++;
        }
        info.Kind = info.Matched == 0 ? DivergenceKind.Normal
            : localNewer > remoteNewer ? DivergenceKind.LocalRewritten
            : DivergenceKind.RemoteRewritten;

        // 既定の選択: 対応するものがない「こちらだけの新しいコミット」
        foreach (var c in info.LocalCommits) c.Selected = c.IsUnique && !c.IsMerge;
        foreach (var c in info.RemoteCommits) c.Selected = c.IsUnique && !c.IsMerge;
        return info;
    }

    private static async Task<List<DivergenceCommit>> ListAsync(string root, string range)
    {
        var r = await GitRunner.RunAsync(root, new[] { "log", "--format=%H%x1f%s%x1f%an%x1f%at%x1f%ct%x1f%P", range });
        var list = new List<DivergenceCommit>();
        foreach (var line in r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split(US);
            if (f.Length < 6) continue;
            list.Add(new DivergenceCommit
            {
                Sha = f[0],
                Subject = f[1],
                Author = f[2],
                AuthorDate = DateTimeOffset.FromUnixTimeSeconds(long.Parse(f[3], CultureInfo.InvariantCulture)),
                CommitDate = DateTimeOffset.FromUnixTimeSeconds(long.Parse(f[4], CultureInfo.InvariantCulture)),
                IsMerge = f[5].Trim().Contains(' '),
            });
        }
        return list;
    }

    /// <summary>コミット → patch-id (変更内容から作るハッシュ。メッセージや日時が違っても内容が同じなら同じ値)。</summary>
    private static async Task<Dictionary<string, string>> PatchIdsAsync(string root, string range)
    {
        var log = await GitRunner.RunAsync(root, new[] { "log", "-p", "--no-color", "--no-ext-diff", "--format=commit %H", range });
        var map = new Dictionary<string, string>();
        if (!log.Ok || log.StdoutBytes.Length == 0) return map;
        var pid = await GitRunner.RunAsync(root, new[] { "patch-id", "--stable" }, log.StdoutBytes);
        foreach (var line in pid.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = line.Split(' ');
            if (p.Length == 2) map[p[1].Trim()] = p[0].Trim();
        }
        return map;
    }
}
