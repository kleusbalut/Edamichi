using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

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
    public static readonly (string Key, string Label, string Hex)[] Palette =
    {
        ("grey", L("グレー"), "#70757F"), ("blue", L("青"), "#196DF3"), ("red", L("赤"), "#DF2D23"), ("yellow", L("黄"), "#8F701D"),
        ("green", L("緑"), "#2D8439"), ("pink", L("ピンク"), "#D13387"), ("purple", L("紫"), "#8C4DF5"), ("cyan", L("シアン"), "#218086"),
        ("orange", L("オレンジ"), "#BC570F"),
    };

    public static Brush BrushOf(string key)
    {
        var hex = Palette.FirstOrDefault(p => p.Key == key).Hex ?? Palette[1].Hex;
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

public sealed partial class RepoTab
{
    private TabGroup? _group;
    private bool _isGroupStart;
    private int _groupCount;

    public TabGroup? Group { get => _group; set => _group = value; }

    public Visibility ChipVisibility => _group != null && _isGroupStart ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TabVisibility => _group?.Collapsed == true ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GroupLineVisibility => _group != null ? Visibility.Visible : Visibility.Collapsed;
    public Brush GroupBrush => _group != null ? TabGroup.BrushOf(_group.Color) : Brushes.Transparent;
    /// <summary>ラベルの文字 (名前。名前がなければ空で、色の丸だけ。タブの数はツールチップに出す)。</summary>
    public string ChipText => _group?.Name ?? "";
    public Thickness ChipPadding => ChipText.Length > 0 ? new Thickness(9, 1, 9, 2) : new Thickness(0);
    public double ChipMinWidth => ChipText.Length > 0 ? 0 : 14;
    /// <summary>ラベルのピンの印の余白 (名前があるときは名前との間を空ける)。</summary>
    public Thickness ChipPinMargin => ChipText.Length > 0 ? new Thickness(0, 1, 5, 0) : new Thickness(3, 1, 3, 0);
    public string ChipToolTip => _group == null ? "" : L($"{GroupLabel(_group.Name)} ({_groupCount} タブ)\nクリックで{(_group.Collapsed ? L("開く") : L("折りたたむ"))} ・ 右クリックで名前・色の変更");

    internal static string GroupLabel(string name) => name.Length > 0 ? name : L("名前のないグループ");

    internal void RefreshGroup(bool isStart, int count)
    {
        _isGroupStart = isStart;
        _groupCount = count;
        foreach (var n in new[] { nameof(ChipVisibility), nameof(TabVisibility), nameof(GroupLineVisibility),
                     nameof(GroupBrush), nameof(ChipText), nameof(ChipPadding), nameof(ChipMinWidth), nameof(ChipPinMargin), nameof(ChipToolTip) })
            Notify(n);
    }
}

/// <summary>タブのグループの操作。グループのタブは常に隣り合わせに並べる。</summary>
public partial class MainWindow
{
    /// <summary>グループの並び・ラベル・折りたたみの表示を更新する。</summary>
    private void RefreshTabGroups()
    {
        var counts = _tabs.Where(t => t.Group != null).GroupBy(t => t.Group!).ToDictionary(g => g.Key, g => g.Count());
        for (int i = 0; i < _tabs.Count; i++)
        {
            var t = _tabs[i];
            var g = t.Group;
            t.RefreshGroup(g != null && (i == 0 || _tabs[i - 1].Group != g), g == null ? 0 : counts[g]);
        }
    }

    private void SetTabOrder(IReadOnlyList<RepoTab> order)
    {
        for (int i = 0; i < order.Count; i++)
        {
            int from = _tabs.IndexOf(order[i]);
            if (from != i) _tabs.Move(from, i);
        }
    }

    /// <summary>移動元を除いた位置にタブをまとめて差し込む。index は移動前の並びの境界。</summary>
    private void MoveTabs(IReadOnlyList<RepoTab> tabs, int index)
    {
        var order = _tabs.Where(t => !tabs.Contains(t)).ToList();
        int destination = _tabs.Take(index).Count(t => !tabs.Contains(t));
        order.InsertRange(destination, tabs);
        SetTabOrder(order);
    }

    private IEnumerable<TabGroup> Groups => _tabs.Select(t => t.Group).OfType<TabGroup>().Distinct();

    private string NextGroupColor()
    {
        var used = Groups.Select(g => g.Color).ToHashSet();
        return TabGroup.Palette.Select(p => p.Key).FirstOrDefault(k => !used.Contains(k)) ?? TabGroup.Palette[0].Key;
    }

    private void RemoveTabsFromGroups(List<RepoTab> tabs)
    {
        foreach (var g in tabs.Select(t => t.Group).OfType<TabGroup>().Distinct().ToList())
        {
            var members = _tabs.Where(t => t.Group == g).ToList();
            int first = _tabs.IndexOf(members[0]);
            int middle = members.Count / 2;
            var removed = members.Where(tabs.Contains).ToList();
            var left = members.Take(middle).Where(tabs.Contains);
            var right = members.Skip(middle).Where(tabs.Contains);
            MoveTabs(left.Concat(members.Except(removed)).Concat(right).ToList(), first);
            foreach (var t in removed) t.Group = null;
        }
        ClearTabSelection();
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void Ungroup(TabGroup g)
    {
        if (!PromptDialog.Confirm(this, L("グループを解除 (タブは残す)"),
            L($"グループ「{RepoTab.GroupLabel(g.Name)}」を解除しますか？"), L("グループを解除"))) return;
        foreach (var t in _tabs.Where(x => x.Group == g)) t.Group = null;
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void CloseGroup(TabGroup g, bool delete = false)
    {
        var tabs = _tabs.Where(x => x.Group == g).ToList();
        if (tabs.Count == 0) return;
        if (!delete) _settings.ClosedTabGroups.Insert(0, GroupSetting(g, tabs));
        UpdateClosedGroupsButton();
        ClearTabSelection();
        RemoveTabs(tabs, keepNewTab: true);
    }

    private void ToggleGroup(TabGroup g)
    {
        g.Collapsed = !g.Collapsed;
        if (g.Collapsed) ClearTabSelection();
        // 折りたたんだグループに表示中のタブがあれば、ほかのタブに移る (なければ新しいタブ)
        if (g.Collapsed && _active?.Group == g)
        {
            var idx = _tabs.IndexOf(_active);
            var next = _tabs.Skip(idx).Concat(_tabs.Take(idx).Reverse()).FirstOrDefault(t => t.Group != g && t.Group?.Collapsed != true);
            if (next != null) Activate(next);
            else NewTab();
            return;
        }
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void NewTabInGroup(TabGroup g)
    {
        g.Collapsed = false;
        var tab = new RepoTab(null) { Group = g, IsPinned = IsGroupPinned(g) };
        var last = _tabs.Last(x => x.Group == g);
        _tabs.Insert(_tabs.IndexOf(last) + 1, tab);
        ClearTabSelection();
        Activate(tab);
    }

    private Popup EditGroup(TabGroup g, FrameworkElement chip, bool open = true)
    {
        var panel = new StackPanel { Width = 300, Margin = new Thickness(12, 10, 12, 8) };
        // 角丸の外側を透明にする (AllowsTransparency がないと、角の外が黒く塗られる)。影の分だけ余白を取る
        var popup = new Popup
        {
            PlacementTarget = chip, Placement = PlacementMode.Bottom, StaysOpen = false, VerticalOffset = 2,
            AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade,
            Child = new Border
            {
                Child = panel, Background = (Brush)FindResource("Bg1"), BorderBrush = (Brush)FindResource("BorderBrush"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Margin = new Thickness(8, 0, 8, 10),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black },
            },
        };
        var originalName = g.Name;
        var originalColor = g.Color;
        panel.Children.Add(new TextBlock { Text = L("グループ名"), Foreground = (Brush)FindResource("TextDim"), FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
        var name = new TextBox { Text = g.Name, Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetName(name, L("グループ名"));
        AutomationProperties.SetAutomationId(name, "TabGroupName");
        panel.Children.Add(name);
        name.TextChanged += (_, _) => { g.Name = name.Text.Trim(); RefreshTabGroups(); };
        var colors = new WrapPanel { Margin = new Thickness(-3, 0, 0, 6) };
        panel.Children.Add(colors);
        var swatches = new List<(Border Ring, TextBlock Check, string Key)>();
        foreach (var (key, label, _) in TabGroup.Palette)
        {
            // 選んでいる色は、外側のリングとチェックで示す (薄くするだけだと見分けにくい)
            var check = new TextBlock
            {
                Style = (Style)FindResource("Icon"), Text = "\uE73E", FontSize = 10, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var swatch = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = TabGroup.BrushOf(key), Child = check,
            };
            var ring = new Border
            {
                Padding = new Thickness(1.5), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Child = swatch,
            };
            var button = new Button
            {
                Content = ring, Style = (Style)FindResource("LinkButton"), Focusable = true, ToolTip = label, Padding = new Thickness(1),
            };
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) => { g.Color = key; MarkColor(); RefreshTabGroups(); };
            colors.Children.Add(button);
            swatches.Add((ring, check, key));
        }
        void MarkColor()
        {
            foreach (var (ring, check, key) in swatches)
            {
                bool on = key == g.Color;
                ring.BorderBrush = on ? (Brush)FindResource("Text") : Brushes.Transparent;
                check.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        MarkColor();
        // 操作はメニューと同じ見た目 (本文の色の文字・行全体にマウスを合わせると背景が変わる)。削除だけ赤
        void ActionButton(string label, Action action, bool danger = false)
        {
            var button = new Button
            {
                Content = new TextBlock
                {
                    Text = label, Margin = new Thickness(4, 4, 4, 4),
                    Foreground = (Brush)FindResource(danger ? "Diff.DelFg" : "Text"),
                },
                Style = (Style)FindResource("LinkButton"), Focusable = true, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(-4, 0, -4, 0),
            };
            button.Click += (_, _) => { popup.IsOpen = false; action(); };
            panel.Children.Add(button);
        }
        panel.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("BorderBrush"), Margin = new Thickness(0, 2, 0, 4) });
        ActionButton(L("新しいタブをグループに追加"), () => NewTabInGroup(g));
        ActionButton(IsGroupPinned(g) ? L("グループのピン留めを外す") : L("グループをピン留め"), () => SetGroupPinned(g, !IsGroupPinned(g)));
        ActionButton(L("グループを解除 (タブは残す)"), () => Ungroup(g));
        ActionButton(L("グループを閉じる"), () => CloseGroup(g));
        ActionButton(L("グループを削除"), () => ConfirmDeleteGroup(g.Name, () => CloseGroup(g, delete: true)), danger: true);
        panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape && (e.Key != Key.Enter || !name.IsKeyboardFocusWithin)) return;
            popup.IsOpen = false;
            e.Handled = true;
        };
        popup.Closed += (_, _) =>
        {
            if (g.Name != originalName || g.Color != originalColor) SaveOpenRepos();
        };
        popup.Opened += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
        };
        popup.IsOpen = open;
        return popup;
    }

    /// <summary>テスト用: 最初のグループの編集ポップアップの中身 (開かずに描画する)。</summary>
    internal FrameworkElement? BuildGroupEditorForTest()
    {
        if (Groups.FirstOrDefault() is not { } g) return null;
        var popup = EditGroup(g, this, open: false);
        var child = popup.Child;
        popup.Child = null;
        return child as FrameworkElement;
    }

    // ---- 右クリックのメニュー

    private void OnTabContextMenu(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepoTab tab } fe) return;
        // Ctrl / Shift + クリックで選んだタブがあれば、それらをまとめて操作する
        var targets = TargetTabs(tab);
        bool many = targets.Count > 1;
        string Count(string text) => many ? text + L($" ({targets.Count} タブ)") : text;
        var menu = fe.ContextMenu!;
        menu.Items.Clear();
        void Item(string header, Action run, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
        }
        var others = Groups.Where(g => targets.Any(t => t.Group != g)).ToList();
        if (others.Count == 0)
            Item(Count(L("新しいグループに追加")), () => AddTabsToNewGroup(targets));
        else
        {
            var sub = new MenuItem { Header = Count(L("グループに追加")) };
            var create = new MenuItem { Header = L("新しいグループ") };
            create.Click += (_, _) => AddTabsToNewGroup(targets);
            sub.Items.Add(create);
            sub.Items.Add(new Separator());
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
        if (targets.Any(t => t.Group != null)) Item(Count(L("グループから外す")), () => RemoveTabsFromGroups(targets));
        menu.Items.Add(new Separator());
        // グループのタブは、グループごとピン留めする
        bool unpin = targets.All(t => t.IsPinned);
        bool grouped = targets.Any(t => t.Group != null);
        string pinLabel = unpin
            ? grouped ? L("ピン留めを外す (グループごと)") : L("ピン留めを外す")
            : grouped ? L("ピン留め (グループごと)") : L("ピン留め");
        Item(Count(pinLabel), () => SetTabsPinned(targets, !unpin));
        if (!many && !tab.IsEmpty)
        {
            menu.Items.Add(new Separator());
            Item(L("タブの名前を変更…"), () => RenameTab(tab));
        }
        menu.Items.Add(new Separator());
        Item(many ? Count(L("タブを閉じる")) : L("タブを閉じる"), () => CloseTabs(targets));
        // ピン留めしたタブは残す
        var otherTabs = _tabs.Where(t => !targets.Contains(t) && !t.IsPinned).ToList();
        Item(L("ほかのタブを閉じる"), () => CloseTabs(otherTabs), otherTabs.Count > 0);
    }

    private void AddTabsToNewGroup(List<RepoTab> tabs)
    {
        var g = new TabGroup { Color = NextGroupColor() };
        var first = tabs[0];
        int index = first.Group is { } old ? _tabs.IndexOf(_tabs.Last(t => t.Group == old)) + 1 : _tabs.IndexOf(first);
        MoveTabs(tabs, index);
        foreach (var t in tabs)
        {
            t.Group = g;
            t.IsPinned = first.IsPinned;   // 最初のタブがある側 (ピン留めの有無) にまとめる
        }
        NormalizePins();
        ClearTabSelection();
        RefreshTabGroups();
        SaveOpenRepos();
        Dispatcher.InvokeAsync(() =>
        {
            if (TabPart(first, "chip") is { IsVisible: true } chip) EditGroup(g, chip);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void AddTabsToGroup(List<RepoTab> tabs, TabGroup g)
    {
        int first = _tabs.IndexOf(_tabs.First(t => t.Group == g));
        int last = _tabs.IndexOf(_tabs.Last(t => t.Group == g));
        MoveTabs(tabs.Where(t => _tabs.IndexOf(t) > last).ToList(), last + 1);
        MoveTabs(tabs.Where(t => _tabs.IndexOf(t) < first).ToList(), first);
        bool pinned = IsGroupPinned(g);
        foreach (var t in tabs)
        {
            t.Group = g;
            t.IsPinned = pinned;   // グループと同じ (ピン留めしたグループに入れるとピン留め)
        }
        NormalizePins();
        if (_active?.Group == g) g.Collapsed = false;
        ClearTabSelection();
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void OnGroupChipClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepoTab { Group: { } g } }) return;
        e.Handled = true;
        ToggleGroup(g);
    }

    private void OnGroupChipRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepoTab { Group: { } g } } fe) return;
        e.Handled = true;
        EditGroup(g, fe);
    }

    private void ConfirmDeleteGroup(string name, Action delete)
    {
        if (PromptDialog.Confirm(this, L("グループを削除"),
            L($"グループ「{RepoTab.GroupLabel(name)}」を削除しますか？"), L("削除"))) delete();
    }

    private void UpdateClosedGroupsButton() => ClosedGroupsButton.Visibility =
        _settings.ClosedTabGroups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnClosedGroupsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ClosedGroupsButton, Placement = PlacementMode.Bottom };
        var deleteMenu = new MenuItem { Header = L("グループを削除") };
        foreach (var group in _settings.ClosedTabGroups)
        {
            var name = RepoTab.GroupLabel(group.Name);
            var open = new MenuItem
            {
                Header = name, ToolTip = L($"{group.Paths.Count} タブ"),
                Icon = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = TabGroup.BrushOf(group.Color) },
            };
            open.Click += async (_, _) => await ReopenGroupAsync(group);
            var delete = new MenuItem { Header = name };
            delete.Click += (_, _) => ConfirmDeleteGroup(group.Name, () =>
            {
                _settings.ClosedTabGroups.Remove(group);
                UpdateClosedGroupsButton();
                SaveOpenRepos();
            });
            menu.Items.Add(open);
            deleteMenu.Items.Add(delete);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(deleteMenu);
        menu.IsOpen = true;
    }

    private async Task ReopenGroupAsync(TabGroupSetting saved)
    {
        if (_restoringTabs || saved.Paths.Count == 0) return;
        var repos = await Task.WhenAll(saved.Paths.Select(path => path.Length == 0
            ? Task.FromResult<GitRepo?>(null)
            : _tabs.FirstOrDefault(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase))?.View?.Repo is { } open
                ? Task.FromResult<GitRepo?>(open)
                : GitRepo.OpenAsync(path)));
        if (!IsLoaded || !_settings.ClosedTabGroups.Contains(saved)) return;
        var unavailable = saved.Paths.Where((path, i) => path.Length > 0 && repos[i] == null).ToList();
        if (unavailable.Count > 0)
        {
            MessageDialog.Show(this, L("グループを開く"),
                L("以下のリポジトリを開けません。") + "\n" + string.Join("\n", unavailable));
            return;
        }

        var g = new TabGroup { Name = saved.Name, Color = saved.Color };
        var tabs = new List<RepoTab>();
        foreach (var repo in repos)
        {
            if (repo == null)
            {
                var empty = new RepoTab(null);
                _tabs.Add(empty);
                tabs.Add(empty);
            }
            else
            {
                var existing = _tabs.FirstOrDefault(t => string.Equals(t.Path, repo.Root, StringComparison.OrdinalIgnoreCase));
                var tab = existing ?? AddRepoTab(repo, activate: false, save: false);
                if (!tabs.Contains(tab)) tabs.Add(tab);
            }
        }
        MoveTabs(tabs, _tabs.Count);
        foreach (var t in tabs)
        {
            t.Group = g;
            t.IsPinned = saved.Pinned;
        }
        NormalizePins();   // ピン留めしていたグループは、ピン留めしたタブの最後に
        _settings.ClosedTabGroups.Remove(saved);
        UpdateClosedGroupsButton();
        ClearTabSelection();
        Activate(tabs[0]);
    }

    private static TabGroupSetting GroupSetting(TabGroup g, List<RepoTab> tabs) => new()
    {
        Name = g.Name, Color = g.Color, Collapsed = g.Collapsed, Pinned = tabs.Count > 0 && tabs[0].IsPinned, Paths = tabs.Select(t => t.Path).ToList(),
    };

    private List<TabGroupSetting> GroupSettings() =>
        Groups.Select(g =>
        {
            var tabs = _tabs.Where(t => t.Group == g).ToList();
            var saved = GroupSetting(g, tabs);
            saved.StartIndex = _tabs.IndexOf(tabs[0]);
            return saved;
        }).ToList();

    private void RestoreGroups(RepoTab?[] restored, bool restoreSession)
    {
        // ピン留め: 保存したタブの並びの先頭から PinnedTabs 個 (開けなかったリポジトリは飛ばす)
        if (restoreSession)
            foreach (var t in restored.Take(_settings.PinnedTabs).OfType<RepoTab>()) t.IsPinned = true;
        foreach (var t in _tabs.Take(App.TestPinTabs)) t.IsPinned = true;
        foreach (var spec in App.TestTabGroups)
        {
            var parts = spec.Split(':');
            var g = new TabGroup { Name = parts[0], Color = parts.Length > 1 ? parts[1] : "blue", Collapsed = parts.Length > 3 && parts[3] == "collapsed" };
            if (parts.Length > 2)
                foreach (var n in parts[2].Split(',', StringSplitOptions.RemoveEmptyEntries))
                    if (int.TryParse(n, out var k) && k >= 0 && k < _tabs.Count) _tabs[k].Group = g;
        }
        foreach (var s in _settings.TabGroups)
        {
            var g = new TabGroup { Name = s.Name, Color = s.Color, Collapsed = s.Collapsed };
            var members = s.StartIndex is int start && restoreSession
                ? restored.Skip(start).Take(s.Paths.Count).OfType<RepoTab>()
                : _tabs.Where(t => !t.IsEmpty && s.Paths.Contains(t.Path, StringComparer.OrdinalIgnoreCase));
            foreach (var t in members)
                t.Group = g;
        }
        var seen = new HashSet<TabGroup>();
        SetTabOrder(_tabs.SelectMany(t => t.Group == null ? new[] { t }
            : seen.Add(t.Group) ? _tabs.Where(member => member.Group == t.Group) : Enumerable.Empty<RepoTab>()).ToList());
        NormalizePins();
        RefreshTabGroups();
    }
}
