using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// ブランチのピン留め: よく使うブランチをサイドバーの「ブランチ」(リモートブランチはそのリモート) の一番上に並べる。
/// リポジトリごとに Edamichi の設定に保存する (git の設定は変えない)。
/// </summary>
public partial class RepoView
{
    private string PinKey => Repo.Root.TrimEnd('\\', '/').ToLowerInvariant();

    /// <summary>ピン留めしたブランチ (ピン留めした順)。ローカルは "main"、リモートは "origin/main"。</summary>
    private List<string> Pinned => AppSettings.PinnedBranches.TryGetValue(PinKey, out var l) ? l
        : App.TestPins.Count > 0 ? App.TestPins : new List<string>();

    private bool IsPinned(BranchInfo b) => Pinned.Contains(PinName(b));

    private static string PinName(BranchInfo b) => b.Kind == RefKind.RemoteBranch ? "remote:" + b.Name : b.Name;

    private void TogglePin(BranchInfo b)
    {
        var list = Pinned.ToList();
        var name = PinName(b);
        if (!list.Remove(name)) list.Add(name);
        if (list.Count == 0) AppSettings.PinnedBranches.Remove(PinKey);
        else AppSettings.PinnedBranches[PinKey] = list;
        AppSettings.Save();
        BuildSidebar();
        SetStatus(list.Contains(name) ? L($"📌 {b.Name} をピン留めしました (サイドバーの一番上に表示)") : L($"{b.Name} のピン留めを外しました"), busy: false);
    }

    /// <summary>ピン留めしたローカルブランチ (ピン留めした順)。</summary>
    private List<BranchInfo> PinnedLocals() =>
        Pinned.Select(n => _refs.Locals.FirstOrDefault(b => b.Name == n)).OfType<BranchInfo>().ToList();

    private List<BranchInfo> PinnedRemotes(string remote) =>
        Pinned.Where(n => n.StartsWith("remote:", StringComparison.Ordinal)).Select(n => _refs.Remotes.FirstOrDefault(b => b.Name == n[7..] && b.Remote == remote)).OfType<BranchInfo>().ToList();
}
