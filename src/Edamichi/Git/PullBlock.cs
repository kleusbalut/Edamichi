namespace Edamichi.Git;

/// <summary>コミットしていない変更のせいでプルが止まる理由。</summary>
public enum PullBlockReason
{
    /// <summary>止まらない見込み。</summary>
    None,
    /// <summary>リベースでのプル: git はコミットしていない変更 (追跡中のファイル) があると始めない。</summary>
    RebaseDirty,
    /// <summary>マージコミットを作るプル: ステージ済みの変更があると git はマージしない。</summary>
    StagedForMerge,
    /// <summary>取り込む変更と、コミットしていない変更が同じファイルにある (上書きされるので止まる)。</summary>
    Overwritten,
    /// <summary>取り込むファイルと同じ名前の未追跡のファイルがある。</summary>
    UntrackedOverwritten,
}

/// <summary>プルする前の、コミットしていない変更の確認の結果。</summary>
public sealed class PullBlockCheck
{
    public PullBlockReason Reason { get; init; }
    /// <summary>止める原因になるファイル (Overwritten / UntrackedOverwritten / StagedForMerge のとき)。</summary>
    public List<string> Files { get; init; } = new();
    /// <summary>コミットしていない変更のあるファイルの数 (未追跡を含む)。</summary>
    public int ChangedFiles { get; init; }
    /// <summary>git の自動スタッシュ (rebase.autoStash / merge.autoStash) に任せるので止まらない。</summary>
    public bool AutoStash { get; init; }

    public bool Blocked => Reason != PullBlockReason.None;

    /// <summary>止まる理由の説明 (止まらないときは null)。</summary>
    public string? Message => Reason switch
    {
        PullBlockReason.RebaseDirty => L($"コミットしていない変更 ({ChangedFiles} ファイル) があるため、このままではリベースでプルできません (リベースは変更のない状態でしか始められません)"),
        PullBlockReason.StagedForMerge => L($"ステージ済みの変更 ({Files.Count} ファイル) があるため、このままではマージコミットを作るプルはできません"),
        PullBlockReason.Overwritten => L($"コミットしていない変更のうち {Files.Count} ファイルが取り込む変更と重なるため、このままではプルできません"),
        PullBlockReason.UntrackedOverwritten => L($"取り込むファイルと同じ名前の未追跡のファイル ({Files.Count} 個) があるため、このままではプルできません"),
        _ => null,
    };
}

/// <summary>
/// プルの前に、コミットしていない変更でプルが止まるかを見積もる (最後のフェッチの時点の上流で)。
/// git pull は、リベースなら変更があるだけで、マージなら取り込む変更と重なるファイルがあるときなどに、何もせずに止まる。
/// プルの画面で「そのままプルできる」ように見えて実行すると失敗する、を防ぐため、実行の前に確かめて選択肢を出す。
/// </summary>
public static class PullBlock
{
    /// <summary>
    /// 見積もる (git を呼ばない部分)。
    /// status: git status の結果 / incomingFiles: 共通の祖先から上流までに変わったファイル (git diff --name-only HEAD...upstream)。
    /// mine / incoming: 自分だけ / 上流だけのコミットの数。autoStash: 選んだやり方の自動スタッシュの設定が有効か。
    /// </summary>
    public static PullBlockCheck Predict(IReadOnlyList<StatusEntry> status, IReadOnlyCollection<string> incomingFiles,
        bool rebase, PullFastForward ff, int mine, int incoming, bool autoStash = false)
    {
        var changed = status.Count;
        if (changed == 0) return new PullBlockCheck { ChangedFiles = 0 };
        if (autoStash) return new PullBlockCheck { ChangedFiles = changed, AutoStash = true };

        var tracked = status.Where(e => !e.IsUntracked).ToList();
        // リベース: 追跡中のファイルに変更があれば、取り込むものがなくても git pull --rebase は始めない
        if (rebase && tracked.Count > 0)
            return new PullBlockCheck { Reason = PullBlockReason.RebaseDirty, ChangedFiles = changed, Files = tracked.Select(e => e.Path).ToList() };
        // 取り込むものがなければ何もしない (マージ)。--ff-only で分岐しているときは、変更に関係なく中止される (画面で別に知らせる)
        if (incoming == 0) return new PullBlockCheck { ChangedFiles = changed };
        if (!rebase && ff == PullFastForward.Only && mine > 0) return new PullBlockCheck { ChangedFiles = changed };

        var inc = new HashSet<string>(incomingFiles, StringComparer.Ordinal);
        var overlap = tracked.SelectMany(e => e.OrigPath != null ? new[] { e.Path, e.OrigPath } : new[] { e.Path })
            .Where(inc.Contains).Distinct().ToList();
        if (overlap.Count > 0)
            return new PullBlockCheck { Reason = PullBlockReason.Overwritten, ChangedFiles = changed, Files = overlap };

        // マージコミットを作るとき (自分のコミットがある / --no-ff)、ステージ済みの変更があると git merge は止まる
        bool mergeCommit = !rebase && (mine > 0 || ff == PullFastForward.Never);
        var staged = tracked.Where(e => e.HasStaged || e.IsConflict).Select(e => e.Path).ToList();
        if (mergeCommit && staged.Count > 0)
            return new PullBlockCheck { Reason = PullBlockReason.StagedForMerge, ChangedFiles = changed, Files = staged };

        var untracked = status.Where(e => e.IsUntracked && inc.Contains(e.Path)).Select(e => e.Path).ToList();
        if (untracked.Count > 0)
            return new PullBlockCheck { Reason = PullBlockReason.UntrackedOverwritten, ChangedFiles = changed, Files = untracked };

        return new PullBlockCheck { ChangedFiles = changed };
    }

    /// <summary>見積もりに使う情報 (git status・上流で変わったファイル・自動スタッシュの設定) を読む。</summary>
    public static async Task<PullBlockInputs> LoadAsync(GitRepo repo, string upstream)
    {
        var statusTask = repo.GetStatusAsync();
        var filesTask = GitRunner.RunAsync(repo.Root, new[] { "diff", "--name-only", "--no-renames", "-z", $"HEAD...{upstream}", "--" });
        var rebaseAutoTask = GitRunner.RunAsync(repo.Root, new[] { "config", "--type=bool", "--get", "rebase.autoStash" });
        var mergeAutoTask = GitRunner.RunAsync(repo.Root, new[] { "config", "--type=bool", "--get", "merge.autoStash" });
        await Task.WhenAll(statusTask, filesTask, rebaseAutoTask, mergeAutoTask);
        var files = filesTask.Result.Ok
            ? filesTask.Result.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim('\n', '\r')).Where(f => f.Length > 0).ToList()
            : new List<string>();
        return new PullBlockInputs(statusTask.Result, files,
            rebaseAutoTask.Result.Ok && rebaseAutoTask.Result.Stdout.Trim() == "true",
            mergeAutoTask.Result.Ok && mergeAutoTask.Result.Stdout.Trim() == "true");
    }

    /// <summary>git の出力が「コミットしていない変更があるのでプルできない」か (プルの実行後の判定)。</summary>
    public static bool IsBlockedOutput(string output)
    {
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        return Has("would be overwritten by merge") || Has("would be overwritten by checkout")
               || Has("cannot pull with rebase") || Has("cannot rebase: You have unstaged changes")
               || Has("Your index contains uncommitted changes") || Has("commit your changes or stash them")
               || Has("Please commit or stash them");
    }

    /// <summary>
    /// 出力から、止める原因になったファイルを取り出す
    /// (「… would be overwritten by merge:」の後ろの、タブか空白で字下げされた行)。
    /// </summary>
    public static List<string> BlockingFiles(string output)
    {
        var list = new List<string>();
        bool inList = false;
        foreach (var line in output.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Contains("would be overwritten by", StringComparison.OrdinalIgnoreCase)) { inList = true; continue; }
            if (!inList) continue;
            if (line.StartsWith('\t') || line.StartsWith("  ", StringComparison.Ordinal))
            {
                var p = line.Trim();
                if (p.Length > 0 && !list.Contains(p)) list.Add(p);
            }
            else inList = false;
        }
        return list;
    }
}

/// <summary>見積もりに使う情報。</summary>
public sealed record PullBlockInputs(List<StatusEntry> Status, List<string> IncomingFiles, bool RebaseAutoStash, bool MergeAutoStash)
{
    public PullBlockCheck Predict(bool rebase, PullFastForward ff, int mine, int incoming) =>
        PullBlock.Predict(Status, IncomingFiles, rebase, ff, mine, incoming, rebase ? RebaseAutoStash : MergeAutoStash);
}
