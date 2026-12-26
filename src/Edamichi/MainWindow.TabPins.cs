namespace Edamichi;

/// <summary>
/// タブのピン留め。ピン留めしたタブはタブバーの左端に並べ、スクロールしない (‹ はその右に出る)。
/// グループは、グループのタブをまとめてピン留めする (グループのタブは常に同じ状態にして、隣り合わせに並べる)。
/// </summary>
public partial class MainWindow
{
    private int PinnedCount => _tabs.Count(t => t.IsPinned);

    /// <summary>タブをピン留めする / 外す。ピン留めしたタブの最後 (外すときはピン留めしていないタブの最初) に移す。</summary>
    private void SetTabsPinned(IEnumerable<RepoTab> targets, bool pinned)
    {
        SetTabOrder(TabLayout.SetPinned(_tabs, targets, pinned));
        ClearTabSelection();
        RefreshTabGroups();
        SaveOpenRepos();
        if (_active != null) BringTabIntoView(_active);
    }

    private void SetGroupPinned(TabGroup g, bool pinned) => SetTabsPinned(_tabs.Where(t => t.Group == g).ToList(), pinned);

    private bool IsGroupPinned(TabGroup g) => TabLayout.IsPinned(_tabs, g);

    private void NormalizePins() => SetTabOrder(TabLayout.NormalizePins(_tabs));

    private void BringTabIntoView(RepoTab tab) =>
        Dispatcher.BeginInvoke(() => TabPart(tab, "tab")?.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
}
