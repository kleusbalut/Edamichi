namespace Edamichi;

/// <summary>タブのグループ (名前と色の付いたラベルでまとめ、クリックで折りたたむ)。</summary>
public sealed class TabGroup
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "blue";
    public bool Collapsed { get; set; }

    /// <summary>
    /// グループの色。ラベルは白い文字で書くので、どの色も白とのコントラスト比が 4.5 以上 (WCAG AA) になる濃さにしている
    /// (ダーク・ライトのどちらの背景でも、ラベルや下線が見分けられる)。
    /// </summary>
    public static (string Key, string Label, string Hex)[] Palette => new[]
    {
        ("grey", L("グレー"), "#70757F"), ("blue", L("青"), "#196DF3"), ("red", L("赤"), "#DF2D23"), ("yellow", L("黄"), "#8F701D"),
        ("green", L("緑"), "#2D8439"), ("pink", L("ピンク"), "#D13387"), ("purple", L("紫"), "#8C4DF5"), ("cyan", L("シアン"), "#218086"),
        ("orange", L("オレンジ"), "#BC570F"),
    };

    /// <summary>色の名前 → #RRGGBB (知らない名前は青)。</summary>
    public static string HexOf(string key) => Palette.FirstOrDefault(p => p.Key == key).Hex ?? Palette[1].Hex;

    public static string LabelOf(string name) => name.Length > 0 ? name : L("名前のないグループ");
}

/// <summary>タブ 1 つ (並べ方の計算に要る部分だけ)。</summary>
public interface ITabEntry
{
    TabGroup? Group { get; set; }
    bool IsPinned { get; set; }
    /// <summary>リポジトリのフォルダ (「新しいタブ」は空)。</summary>
    string Path { get; }
}

/// <summary>
/// タブの並べ方の計算 (並べ替え・グループ・ピン留め・保存と復元)。Windows 版と Linux・macOS 版で共用する。
/// 並びは変えずに新しい並びを返すので、呼び出し側で画面に反映する (Group と IsPinned はここで書き換える)。
/// 決まり: グループのタブは隣り合わせ・ピン留めは同じ状態。ピン留めしたタブは先頭に寄せる。
/// </summary>
public static class TabLayout
{
    public static IEnumerable<TabGroup> Groups<T>(IEnumerable<T> tabs) where T : class, ITabEntry =>
        tabs.Select(t => t.Group).OfType<TabGroup>().Distinct();

    /// <summary>移動元を除いた位置にタブをまとめて差し込む。index は移動前の並びの境界。</summary>
    public static List<T> Move<T>(IReadOnlyList<T> tabs, IReadOnlyCollection<T> moved, int index) where T : class, ITabEntry
    {
        var order = tabs.Where(t => !moved.Contains(t)).ToList();
        order.InsertRange(tabs.Take(index).Count(t => !moved.Contains(t)), moved);
        return order;
    }

    /// <summary>
    /// ピン留めを整える: グループのタブは同じ状態にし (1 つでもピン留めしていればグループごと)、ピン留めしたタブを先頭に寄せる (順は保つ)。
    /// </summary>
    public static List<T> NormalizePins<T>(IReadOnlyList<T> tabs) where T : class, ITabEntry
    {
        foreach (var g in Groups(tabs).ToList())
        {
            var members = tabs.Where(t => t.Group == g).ToList();
            if (members.Any(t => t.IsPinned)) foreach (var t in members) t.IsPinned = true;
        }
        return tabs.Where(t => t.IsPinned).Concat(tabs.Where(t => !t.IsPinned)).ToList();
    }

    /// <summary>タブをグループごとピン留めする / 外す。ピン留めしたタブの最後 (外すときはピン留めしていないタブの最初) に移す。</summary>
    public static List<T> SetPinned<T>(IReadOnlyList<T> tabs, IEnumerable<T> targets, bool pinned) where T : class, ITabEntry
    {
        var set = targets.ToHashSet();
        foreach (var g in Groups(set).ToList()) set.UnionWith(tabs.Where(t => t.Group == g));
        var moved = tabs.Where(t => set.Contains(t) && t.IsPinned != pinned).ToList();
        var order = Move(tabs, moved, tabs.Count(t => t.IsPinned));
        foreach (var t in moved) t.IsPinned = pinned;
        return order;
    }

    public static bool IsPinned<T>(IEnumerable<T> tabs, TabGroup g) where T : class, ITabEntry => tabs.FirstOrDefault(t => t.Group == g)?.IsPinned == true;

    /// <summary>新しいグループの色 (まだ使っていない色)。</summary>
    public static string NextColor<T>(IEnumerable<T> tabs) where T : class, ITabEntry
    {
        var used = Groups(tabs).Select(g => g.Color).ToHashSet();
        return TabGroup.Palette.Select(p => p.Key).FirstOrDefault(k => !used.Contains(k)) ?? TabGroup.Palette[0].Key;
    }

    /// <summary>targets (1 つ以上) を新しいグループ g にまとめる。最初のタブの位置に置く (別のグループにいたら、そのグループのすぐ後ろ)。</summary>
    public static List<T> AddToNewGroup<T>(IReadOnlyList<T> tabs, IReadOnlyList<T> targets, TabGroup g) where T : class, ITabEntry
    {
        var list = tabs.ToList();
        var first = targets[0];
        int index = first.Group is { } old ? list.FindLastIndex(t => t.Group == old) + 1 : list.IndexOf(first);
        var order = Move(tabs, targets, index);
        bool pinned = first.IsPinned;   // 最初のタブがある側 (ピン留めの有無) にまとめる
        foreach (var t in targets) { t.Group = g; t.IsPinned = pinned; }
        return NormalizePins(order);
    }

    /// <summary>targets をグループ g に入れる。g より前にあったタブは先頭へ、後ろにあったタブは最後へ。</summary>
    public static List<T> AddToGroup<T>(IReadOnlyList<T> tabs, IReadOnlyList<T> targets, TabGroup g) where T : class, ITabEntry
    {
        var list = tabs.ToList();
        int first = list.FindIndex(t => t.Group == g), last = list.FindLastIndex(t => t.Group == g);
        var after = targets.Where(t => list.IndexOf(t) > last).ToList();
        var before = targets.Where(t => list.IndexOf(t) < first).ToList();
        bool pinned = IsPinned(tabs, g);   // ピン留めしたグループに入れるとピン留め
        var order = Move(Move(tabs, after, last + 1), before, first);
        foreach (var t in targets) { t.Group = g; t.IsPinned = pinned; }
        return NormalizePins(order);
    }

    /// <summary>targets をグループから外す。グループの前半にあったタブは前、後半にあったタブは後ろに出す。</summary>
    public static List<T> RemoveFromGroups<T>(IReadOnlyList<T> tabs, IReadOnlyCollection<T> targets) where T : class, ITabEntry
    {
        var order = tabs.ToList();
        foreach (var g in Groups(targets).ToList())
        {
            var members = order.Where(t => t.Group == g).ToList();
            int first = order.IndexOf(members[0]);
            int middle = members.Count / 2;
            var removed = members.Where(targets.Contains).ToList();
            var left = members.Take(middle).Where(targets.Contains);
            var right = members.Skip(middle).Where(targets.Contains);
            order = Move(order, left.Concat(members.Except(removed)).Concat(right).ToList(), first);
            foreach (var t in removed) t.Group = null;
        }
        return order;
    }

    /// <summary>
    /// 表示中のタブ (active) を含めて closing を閉じたあとに表示するタブ: 右隣、なければ左隣。
    /// 同じグループのタブを優先し、折りたたんだグループのタブは最後に選ぶ。tabs は閉じる前の並び。
    /// </summary>
    public static T? NextActive<T>(IReadOnlyList<T> tabs, T active, IReadOnlyCollection<T> closing) where T : class, ITabEntry
    {
        int idx = tabs.TakeWhile(t => t != active).Count(t => !closing.Contains(t));
        var rest = tabs.Where(t => !closing.Contains(t)).ToList();
        var nearby = rest.Skip(idx).Concat(rest.Take(idx).Reverse()).ToList();
        return nearby.FirstOrDefault(t => active.Group != null && t.Group == active.Group)
            ?? nearby.FirstOrDefault(t => t.Group?.Collapsed != true)
            ?? nearby.FirstOrDefault();
    }

    /// <summary>表示中のタブのグループを折りたたんだときに、代わりに表示するタブ (なければ null)。</summary>
    public static T? AfterCollapse<T>(IReadOnlyList<T> tabs, T active) where T : class, ITabEntry
    {
        int idx = tabs.TakeWhile(t => t != active).Count();
        return tabs.Skip(idx).Concat(tabs.Take(idx).Reverse()).FirstOrDefault(t => t.Group != active.Group && t.Group?.Collapsed != true);
    }

    /// <summary>閉じたグループ・保存用の設定。</summary>
    public static TabGroupSetting Setting<T>(TabGroup g, IReadOnlyList<T> members) where T : class, ITabEntry => new()
    {
        Name = g.Name, Color = g.Color, Collapsed = g.Collapsed, Pinned = members.Count > 0 && members[0].IsPinned, Paths = members.Select(t => t.Path).ToList(),
    };

    public static List<TabGroupSetting> Settings<T>(IReadOnlyList<T> tabs) where T : class, ITabEntry =>
        Groups(tabs).Select(g =>
        {
            var members = tabs.Where(t => t.Group == g).ToList();
            var saved = Setting(g, members);
            saved.StartIndex = tabs.TakeWhile(t => t != members[0]).Count();
            return saved;
        }).ToList();

    /// <summary>
    /// 保存したグループを戻す。restored は保存した並びの順のタブ (開けなかったリポジトリは null)。
    /// bySavedOrder = false なら、位置ではなくフォルダでグループのタブを探す (引数で開いたときなど)。
    /// </summary>
    public static List<T> RestoreGroups<T>(IReadOnlyList<T> tabs, IReadOnlyList<T?> restored, IEnumerable<TabGroupSetting> groups, bool bySavedOrder) where T : class, ITabEntry
    {
        foreach (var s in groups)
        {
            var g = new TabGroup { Name = s.Name, Color = s.Color, Collapsed = s.Collapsed };
            var members = s.StartIndex is int start && bySavedOrder
                ? restored.Skip(start).Take(s.Paths.Count).OfType<T>()
                : tabs.Where(t => t.Path.Length > 0 && s.Paths.Contains(t.Path, StringComparer.OrdinalIgnoreCase));
            foreach (var t in members) t.Group = g;
        }
        var seen = new HashSet<TabGroup>();
        return NormalizePins(tabs.SelectMany(t => t.Group == null ? new[] { t }
            : seen.Add(t.Group) ? tabs.Where(member => member.Group == t.Group) : Enumerable.Empty<T>()).ToList());
    }
}
