namespace Edamichi.Git;

/// <summary>
/// ブランチに、プルで取り込むリモートブランチ (上流 = branch.名前.merge) が複数設定されているとき。
/// git pull は複数のブランチを取り込もうとして、
/// 「Cannot fast-forward to multiple branches」(--ff-only)・「Cannot rebase onto multiple branches」(--rebase)・
/// 「Cannot merge multiple branches into empty head」(コミットのないブランチ) で止まる (--ff では複数を一度にマージしてしまう)。
/// ほかのツールや git config --add で設定を足したときに起こり、git branch -u では直らない (値がさらに増える)。
/// </summary>
public static class MultipleUpstream
{
    public static bool IsMultiple(string output) =>
        output.Contains("Cannot fast-forward to multiple branches", StringComparison.OrdinalIgnoreCase)
        || output.Contains("Cannot rebase onto multiple branches", StringComparison.OrdinalIgnoreCase)
        || output.Contains("Cannot merge multiple branches into empty head", StringComparison.OrdinalIgnoreCase);

    /// <summary>画面に出す名前 (例: origin/main。リモートが「.」= 手元のブランチなら main)。</summary>
    public static string Display(string remote, string mergeRef)
    {
        var b = mergeRef.StartsWith("refs/heads/", StringComparison.Ordinal) ? mergeRef["refs/heads/".Length..] : mergeRef;
        return remote is "" or "." ? b : remote + "/" + b;
    }

    /// <summary>
    /// 勧めるもの: ブランチと同じ名前のものがあればそれ、なければ最初のもの
    /// (git が上流として表示するのは最初のもの。サイドバーの「→ origin/…」もこれ)。
    /// </summary>
    public static int Recommended(string branch, IReadOnlyList<string> mergeRefs)
    {
        for (int i = 0; i < mergeRefs.Count; i++)
            if (mergeRefs[i] == "refs/heads/" + branch) return i;
        return 0;
    }
}
