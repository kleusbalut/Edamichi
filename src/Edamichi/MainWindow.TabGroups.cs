using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Dialogs;

namespace Edamichi;

/// <summary>タブのグループ (名前と色の付いたラベルでまとめ、クリックで折りたたむ)。</summary>
public sealed class TabGroup
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "blue";
    public bool Collapsed { get; set; }

    /// <summary>グループの色 (ダーク・ライトのどちらでも見える中間の明るさ)。</summary>
    public static readonly (string Key, string Label, string Hex)[] Palette =
    {
        ("grey", L("グレー"), "#8B9099"), ("blue", L("青"), "#4C8DF6"), ("red", L("赤"), "#E5534B"), ("yellow", L("黄"), "#D4A72C"),
        ("green", L("緑"), "#3FB950"), ("pink", L("ピンク"), "#DB61A2"), ("purple", L("紫"), "#A371F7"), ("cyan", L("シアン"), "#39C5CF"),
        ("orange", L("オレンジ"), "#F0883E"),
    };

    public static Brush BrushOf(string key)
    {
        var hex = Palette.FirstOrDefault(p => p.Key == key).Hex ?? Palette[1].Hex;
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

/// <summary>設定に保存するタブのグループ。</summary>
public sealed class TabGroupSetting
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "blue";
    public bool Collapsed { get; set; }
    public List<string> Paths { get; set; } = new();
}

public sealed partial class RepoTab
{
    private TabGroup? _group;
    private bool _isGroupStart, _isGroupEnd, _groupCollapsed;
    private int _groupCount;

    public TabGroup? Group
    {
        get => _group;
        set { _group = value; Changed(); }
    }

    /// <summary>グループの最初のタブ (この前にグループのラベルを出す)。</summary>
    public bool IsGroupStart { get => _isGroupStart; set { _isGroupStart = value; Changed(); } }
    public bool IsGroupEnd { get => _isGroupEnd; set { _isGroupEnd = value; Changed(); } }
    public bool GroupCollapsed { get => _groupCollapsed; set { _groupCollapsed = value; Changed(); } }
    public int GroupCount { get => _groupCount; set { _groupCount = value; Changed(); } }

    public Visibility ChipVisibility => _group != null && _isGroupStart ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TabVisibility => _group != null && _groupCollapsed ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GroupLineVisibility => _group != null ? Visibility.Visible : Visibility.Collapsed;
    public Brush GroupBrush => _group != null ? TabGroup.BrushOf(_group.Color) : Brushes.Transparent;
    /// <summary>ラベルの文字 (名前がなければ空。折りたたみ中はタブの数も)。</summary>
    public string ChipText => _group == null ? "" : _group.Name.Length > 0 ? (_groupCollapsed ? $"{_group.Name}  {_groupCount}" : _group.Name) : (_groupCollapsed ? _groupCount.ToString() : "");
    public Thickness ChipPadding => ChipText.Length > 0 ? new Thickness(9, 1, 9, 2) : new Thickness(0);
    public double ChipMinWidth => ChipText.Length > 0 ? 0 : 14;
    public string ChipToolTip => _group == null ? "" : L($"{(_group.Name.Length > 0 ? _group.Name : L("名前のないグループ"))} ({_groupCount} タブ)\nクリックで{(_groupCollapsed ? L("開く") : L("折りたたむ"))} ・ 右クリックで名前・色の変更");

    private void Changed()
    {
        foreach (var n in new[] { nameof(Group), nameof(IsGroupStart), nameof(ChipVisibility), nameof(TabVisibility), nameof(GroupLineVisibility),
                     nameof(GroupBrush), nameof(ChipText), nameof(ChipPadding), nameof(ChipMinWidth), nameof(ChipToolTip) })
            Notify(n);
    }
}

/// <summary>タブのグループの操作。グループのタブは常に隣り合わせに並べる。</summary>
public partial class MainWindow
{
    /// <summary>グループの並び・ラベル・折りたたみの表示を更新する。</summary>
    private void RefreshTabGroups()
    {
        NormalizeGroups();
        for (int i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            var g = t.Group;
            t.IsGroupStart = g != null && (i == 0 || _tabs[i - 1].Group != g);
            t.IsGroupEnd = g != null && (i == _tabs.Count - 1 || _tabs[i + 1].Group != g);
            t.GroupCount = g == null ? 0 : _tabs.Count(x => x.Group == g);
            t.GroupCollapsed = g?.Collapsed == true;
            t.Group = g;   // 表示を更新
        }
    }

    /// <summary>グループのタブを、そのグループの最初のタブの位置にまとめる。</summary>
    private void NormalizeGroups()
    {
        var order = new List<RepoTab>();
        foreach (var t in _tabs)
        {
            if (order.Contains(t)) continue;
            if (t.Group == null) { order.Add(t); continue; }
            order.AddRange(_tabs.Where(x => x.Group == t.Group));
        }
        for (int i = 0; i < order.Count; i++)
        {
            int from = _tabs.IndexOf(order[i]);
            if (from != i) _tabs.Move(from, i);
        }
    }

    private IEnumerable<TabGroup> Groups => _tabs.Select(t => t.Group).OfType<TabGroup>().Distinct();

    private string NextGroupColor()
    {
        var used = Groups.Select(g => g.Color).ToHashSet();
        return TabGroup.Palette.Select(p => p.Key).Skip(1).FirstOrDefault(k => !used.Contains(k)) ?? "blue";
    }

    private void AddTabToNewGroup(RepoTab tab)
    {
        var g = new TabGroup { Color = NextGroupColor() };
        tab.Group = g;
        RefreshTabGroups();
        SaveOpenRepos();
        EditGroup(g);
    }

    private void AddTabToGroup(RepoTab tab, TabGroup g)
    {
        // グループの最後のタブの後ろへ (並びは RefreshTabGroups でまとめる)
        var last = _tabs.Last(x => x.Group == g && x != tab);
        int from = _tabs.IndexOf(tab), to = _tabs.IndexOf(last);
        _tabs.Move(from, from < to ? to : to + 1);
        tab.Group = g;
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void RemoveTabFromGroup(RepoTab tab)
    {
        var g = tab.Group;
        if (g == null) return;
        tab.Group = null;
        // グループの後ろへ出す
        var last = _tabs.LastOrDefault(x => x.Group == g);
        if (last != null)
        {
            int from = _tabs.IndexOf(tab), to = _tabs.IndexOf(last);
            _tabs.Move(from, from < to ? to : to + 1);
        }
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void Ungroup(TabGroup g)
    {
        foreach (var t in _tabs.Where(x => x.Group == g)) t.Group = null;
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void CloseGroup(TabGroup g)
    {
        var tabs = _tabs.Where(x => x.Group == g).ToList();
        if (!PromptDialog.Confirm(this, L("グループを閉じる"), L($"グループ「{(g.Name.Length > 0 ? g.Name : L("名前なし"))}」の {tabs.Count} 個のタブを閉じます。"), L("閉じる"))) return;
        foreach (var t in tabs) CloseTab(t);
        RefreshTabGroups();
    }

    private void ToggleGroup(TabGroup g)
    {
        g.Collapsed = !g.Collapsed;
        // 折りたたんだグループに表示中のタブがあれば、ほかのタブに移る (なければ新しいタブ)
        if (g.Collapsed && _active?.Group == g)
        {
            var idx = _tabs.IndexOf(_active);
            var next = _tabs.Skip(idx).Concat(_tabs.Take(idx).Reverse()).FirstOrDefault(t => t.Group != g && t.Group?.Collapsed != true);
            if (next != null) Activate(next);
            else NewTab();
        }
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void NewTabInGroup(TabGroup g)
    {
        g.Collapsed = false;
        var tab = new RepoTab(null) { Group = g };
        var last = _tabs.Last(x => x.Group == g);
        _tabs.Insert(_tabs.IndexOf(last) + 1, tab);
        RefreshTabGroups();
        Activate(tab);
    }

    /// <summary>ドラッグで並べ替えたあと: 同じグループのタブに挟まれたら、そのグループに入る。グループから離れたら外れる。</summary>
    private void AdoptGroupAfterDrag(RepoTab tab)
    {
        int i = _tabs.IndexOf(tab);
        var left = i > 0 ? _tabs[i - 1].Group : null;
        var right = i < _tabs.Count - 1 ? _tabs[i + 1].Group : null;
        if (left != null && left == right) tab.Group = left;
        else if (tab.Group != null && left != tab.Group && right != tab.Group) tab.Group = null;
        RefreshTabGroups();
    }

    /// <summary>グループの名前と色を変える (ラベルの右クリック・新しいグループを作ったとき)。</summary>
    private void EditGroup(TabGroup g)
    {
        var d = new PromptDialog(this, L("タブのグループ"), "OK", width: 420);
        var name = d.AddTextBox(L("名前"), g.Name, L("例: 仕事 / 調査中 (空でもかまいません)"));
        d.AddText(L("色"), dim: true).Margin = new Thickness(0, 0, 0, 4);
        var colors = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        string selected = g.Color;
        var swatches = new List<Border>();
        foreach (var (key, label, _) in TabGroup.Palette)
        {
            var sw = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 8, 6),
                Background = TabGroup.BrushOf(key), Cursor = Cursors.Hand, ToolTip = label, Tag = key,
                BorderThickness = new Thickness(3),
            };
            sw.MouseLeftButtonUp += (_, _) => { selected = key; Mark(); };
            swatches.Add(sw);
            colors.Children.Add(sw);
        }
        void Mark()
        {
            foreach (var s in swatches)
                s.BorderBrush = (string)s.Tag == selected ? (Brush)FindResource("Text") : Brushes.Transparent;
        }
        Mark();
        d.AddElement(colors);
        if (!ShowDialogTestable(d)) return;
        g.Name = name.Text.Trim();
        g.Color = selected;
        RefreshTabGroups();
        SaveOpenRepos();
    }

    // ---- 右クリックのメニュー

    private void OnTabContextMenu(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepoTab tab } fe) return;
        // Ctrl / Shift + クリックで選んだタブがあれば、それらをまとめて操作する
        var targets = TargetTabs(tab);
        bool many = targets.Count > 1;
        string Count(string text) => many ? text + L($" ({targets.Count} タブ)") : text;
        var menu = new ContextMenu();
        void Item(string header, Action run, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
        }
        Item(Count(L("新しいグループに追加")), () => AddTabsToNewGroup(targets));
        var others = Groups.Where(g => targets.Any(t => t.Group != g)).ToList();
        if (others.Count > 0)
        {
            var sub = new MenuItem { Header = Count(L("グループに追加")) };
            foreach (var g in others)
            {
                var mi = new MenuItem
                {
                    Header = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = TabGroup.BrushOf(g.Color), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = g.Name.Length > 0 ? g.Name : L($"名前のないグループ ({_tabs.Count(t => t.Group == g)} タブ)") },
                        },
                    },
                };
                var target = g;
                mi.Click += (_, _) => AddTabsToGroup(targets, target);
                sub.Items.Add(mi);
            }
            menu.Items.Add(sub);
        }
        if (targets.Any(t => t.Group != null)) Item(Count(L("グループから外す")), () => { foreach (var t in targets) RemoveTabFromGroup(t); ClearTabSelection(); });
        if (!many && !tab.IsEmpty)
        {
            menu.Items.Add(new Separator());
            Item(L("タブの名前を変更…"), () => RenameTab(tab));
        }
        menu.Items.Add(new Separator());
        Item(many ? Count(L("タブを閉じる")) : L("タブを閉じる"), () => CloseTabs(targets));
        Item(L("ほかのタブを閉じる"), () => CloseTabs(_tabs.Where(t => !targets.Contains(t)).ToList()), _tabs.Count > targets.Count);
        fe.ContextMenu = menu;
    }

    /// <summary>選んだタブをまとめて新しいグループに入れる (並びは最初のタブの位置にまとめる)。</summary>
    private void AddTabsToNewGroup(List<RepoTab> tabs)
    {
        var g = new TabGroup { Color = NextGroupColor() };
        foreach (var t in tabs) t.Group = g;
        ClearTabSelection();
        RefreshTabGroups();
        SaveOpenRepos();
        EditGroup(g);
    }

    private void AddTabsToGroup(List<RepoTab> tabs, TabGroup g)
    {
        foreach (var t in tabs.Where(t => t.Group != g)) AddTabToGroup(t, g);
        ClearTabSelection();
    }

    private void OnGroupChipClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepoTab { Group: { } g } }) return;
        e.Handled = true;
        ToggleGroup(g);
    }

    private void OnGroupChipContextMenu(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepoTab { Group: { } g } } fe) return;
        var menu = new ContextMenu();
        void Item(string header, Action run)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
        }
        Item(L("名前と色を変更…"), () => EditGroup(g));
        Item(g.Collapsed ? L("開く") : L("折りたたむ"), () => ToggleGroup(g));
        Item(L("新しいタブをグループに追加"), () => NewTabInGroup(g));
        menu.Items.Add(new Separator());
        Item(L("グループを解除 (タブは残す)"), () => Ungroup(g));
        Item(L("グループを閉じる (タブも閉じる)"), () => CloseGroup(g));
        fe.ContextMenu = menu;
    }

    // ---- 保存と復元

    private List<TabGroupSetting> GroupSettings() =>
        Groups.Select(g => new TabGroupSetting
        {
            Name = g.Name, Color = g.Color, Collapsed = g.Collapsed,
            Paths = _tabs.Where(t => t.Group == g && !t.IsEmpty).Select(t => t.Path).ToList(),
        }).Where(s => s.Paths.Count > 0).ToList();

    private void RestoreGroups()
    {
        foreach (var spec in App.TestTabGroups)
        {
            var parts = spec.Split(':');
            var g = new TabGroup { Name = parts[0], Color = parts.Length > 1 ? parts[1] : "blue", Collapsed = parts.Length > 3 && parts[3] == "collapsed" };
            if (parts.Length > 2)
                foreach (var n in parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries))
                    if (int.TryParse(n, out var k) && k < _tabs.Count) _tabs[k].Group = g;
        }
        foreach (var s in _settings.TabGroups)
        {
            var g = new TabGroup { Name = s.Name, Color = s.Color, Collapsed = s.Collapsed };
            foreach (var t in _tabs.Where(t => !t.IsEmpty && s.Paths.Contains(t.Path, StringComparer.OrdinalIgnoreCase)))
                t.Group = g;
        }
        RefreshTabGroups();
    }
}
