namespace Edamichi;

/// <summary>
/// タブのピン留め。ピン留めしたタブはタブバーの左端に並べ、スクロールしない (‹ はその右に出る)。
/// グループは、グループのタブをまとめてピン留めする (グループのタブは常に同じ状態にして、隣り合わせに並べる)。
/// </summary>
public partial class MainWindow
{
    private int PinnedCount => _tabs.Count(t => t.IsPinned);

    /// <summary>グループのタブも含めて広げる (グループのタブは一緒にピン留めする)。</summary>
    private List<RepoTab> WithGroups(IEnumerable<RepoTab> tabs)
    {
        var set = tabs.ToHashSet();
        foreach (var g in set.Select(t => t.Group).OfType<TabGroup>().Distinct().ToList())
            set.UnionWith(_tabs.Where(t => t.Group == g));
        return _tabs.Where(set.Contains).ToList();
    }

    /// <summary>タブをピン留めする / 外す。ピン留めしたタブの最後 (外すときはピン留めしていないタブの最初) に移す。</summary>
    private void SetTabsPinned(IEnumerable<RepoTab> targets, bool pinned)
    {
        var tabs = WithGroups(targets).Where(t => t.IsPinned != pinned).ToList();
        if (tabs.Count == 0) return;
        MoveTabs(tabs, PinnedCount);
        foreach (var t in tabs) t.IsPinned = pinned;
        ClearTabSelection();
        RefreshTabGroups();
        SaveOpenRepos();
        if (_active != null) BringTabIntoView(_active);
    }

    private void SetGroupPinned(TabGroup g, bool pinned) => SetTabsPinned(_tabs.Where(t => t.Group == g).ToList(), pinned);

    private bool IsGroupPinned(TabGroup g) => _tabs.FirstOrDefault(t => t.Group == g)?.IsPinned == true;

    /// <summary>
    /// ピン留めを整える: グループのタブは同じ状態にし (1 つでもピン留めしていればグループごと)、ピン留めしたタブを先頭に寄せる (順は保つ)。
    /// </summary>
    private void NormalizePins()
    {
        foreach (var g in Groups.ToList())
        {
            var members = _tabs.Where(t => t.Group == g).ToList();
            if (members.Any(t => t.IsPinned)) foreach (var t in members) t.IsPinned = true;
        }
        SetTabOrder(_tabs.Where(t => t.IsPinned).Concat(_tabs.Where(t => !t.IsPinned)).ToList());
    }

    private void BringTabIntoView(RepoTab tab) =>
        Dispatcher.BeginInvoke(() => TabPart(tab, "tab")?.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
}
