using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.Git;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>タブ 1 つ (リポジトリ、または「新しいタブ」)。</summary>
public sealed class RepoTab : ITabEntry
{
    public RepoTab(RepoView? view) { View = view; }
    public RepoView? View { get; set; }
    public TabGroup? Group { get; set; }
    public bool IsPinned { get; set; }
    /// <summary>Ctrl (⌘) / Shift + クリックで選んだタブ (まとめて操作する)。</summary>
    public bool IsSelected { get; set; }
    /// <summary>ユーザーが付けた名前 (null = リポジトリの名前)。</summary>
    public string? CustomName { get; set; }
    public string Path => View?.Repo.Root ?? "";
    public string Name => CustomName ?? View?.Repo.Name ?? L("新しいタブ");
    public bool Dirty => View?.HasChanges == true;
    public string? ToolTip => View == null ? null : CustomName != null ? $"{CustomName}\n{Path}" : Path;
}

/// <summary>タブ: 開く・閉じる・切り替え・並べ替え・ピン留め・グループ・保存と復元。並びの計算は Core の TabLayout。</summary>
public sealed partial class MainWindow
{
    private List<RepoTab> _tabs = new();
    private RepoTab? _active, _selectAnchor;
    /// <summary>復元の途中は保存しない (まだ戻していないタブやグループが消えてしまう)。</summary>
    private bool _restoring;
    /// <summary>git を使えず、前回のタブをまだ戻せていない。保存したタブはそのまま残し、git を使えるようになったら戻す。</summary>
    private bool _tabsPending;
    /// <summary>前回のタブを戻す途中でエラーになった。もう一度試しても同じなので、起動し直すまで戻さない (リポジトリを開くたびにエラーになってしまう)。</summary>
    private bool _restoreFailed;

    // Linux のパスは大文字と小文字を区別する
    private static readonly StringComparison PathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>テスト用: 操作も読み直しもしていない。</summary>
    internal bool IsIdle => _started.Task.IsCompleted && !_restoring && _tabs.All(t => t.View?.IsIdle != false);
    internal IReadOnlyList<RepoTab> Tabs => _tabs;
    internal RepoTab? Active => _active;
    internal RepoTab? ActiveTab => _active;
    internal TabBar TabBarForTest => _tabBar;

    private void WireTabBar()
    {
        var bar = _tabBar;
        bar.TabPressed += OnTabPressed;
        bar.CloseRequested += CloseTab;
        bar.NewTabRequested += NewTab;
        bar.GroupClicked += ToggleGroup;
        bar.GroupEditRequested += (g, chip) => EditGroup(g, chip);
        bar.MenuFor = TabMenu;
        bar.DragTargets = TargetTabs;
        bar.Dropped += (dragged, group, index, target, pinned) =>
        {
            var order = TabLayout.Move(_tabs, dragged, index);
            foreach (var t in dragged) t.IsPinned = pinned;
            if (group == null)
            {
                foreach (var t in dragged) t.Group = target;
                if (target != null && _active?.Group == target) target.Collapsed = false;
            }
            SetOrder(TabLayout.NormalizePins(order));
        };
        bar.QuickButton.IsVisible = Settings.ShowQuickLaunchBar;
        bar.QuickButton.Click += (_, _) => ToggleQuickLaunch();
        bar.SettingsButton.Click += async (_, _) => await OpenSettingsAsync();
        bar.BellButton.Click += async (_, _) => await ShowNotificationsAsync();
        bar.AccountButton.Click += async (_, _) => await ShowAccountMenuAsync();
        bar.UpdateButton.Click += (_, _) => ShowUpdatePanel();
        UpdateUpdateButton();
        UpdateBell();
        UpdateAccountButton();
        bar.ClosedGroupsButton.Click += (_, _) => ShowClosedGroups();
    }

    /// <summary>並びを変えて、描き直して保存する。</summary>
    private void SetOrder(List<RepoTab> order)
    {
        _tabs = order;
        ClearSelection();
        RenderTabs();
        SaveTabs();
    }

    private void RenderTabs()
    {
        _tabBar.Render(_tabs, _active);
        UpdateAccountButton();
        _tabBar.ClosedGroupsButton.IsVisible = Settings.ClosedTabGroups.Count > 0;
        var branch = _active?.View?.CurrentBranch;
        Title = _active?.View == null ? "Edamichi" : $"{_active.Name}{(branch != null ? " — " + branch : "")} - Edamichi";
    }

    // ---- 開く・切り替え・閉じる

    private RepoTab? FindTab(string root) => _tabs.FirstOrDefault(t => t.View != null && string.Equals(t.Path, root, PathComparison));

    private RepoTab CreateTab(GitRepo repo)
    {
        var tab = new RepoTab(null) { CustomName = Settings.TabNames.GetValueOrDefault(repo.Root) };
        AttachView(tab, repo);
        return tab;
    }

    private void AttachView(RepoTab tab, GitRepo repo)
    {
        var view = new RepoView(this, repo) { IsVisible = tab == _active };
        bool dirty = false;
        string? branch = null;
        view.HeaderChanged += () =>
        {
            if (tab.View != view || dirty == view.HasChanges && branch == view.CurrentBranch) return;
            (dirty, branch) = (view.HasChanges, view.CurrentBranch);
            if (!_tabBar.IsDragging) RenderTabs();
        };
        tab.View = view;
        _host.Children.Add(view);
    }

    private void DetachView(RepoTab tab)
    {
        if (tab.View is not { } view) return;
        view.Dispose();
        _host.Children.Remove(view);
    }

    /// <summary>同じリポジトリの画面を新しく作り直す (テーマや言語を変えたとき)。</summary>
    private void ReplaceView(RepoTab tab)
    {
        var repo = tab.View!.Repo;
        DetachView(tab);
        AttachView(tab, repo);
    }

    private RepoTab OpenTab(GitRepo repo)
    {
        var empty = _active is { View: null } ? _active : null;
        var tab = FindTab(repo.Root);
        if (tab != null)
        {
            if (empty != null) _tabs.Remove(empty);   // 「新しいタブ」から来たら、そのタブは閉じる
        }
        else
        {
            tab = CreateTab(repo);
            if (empty != null)
            {
                // 「新しいタブ」を置き換える (グループの中なら、そのグループに入る)
                (tab.Group, tab.IsPinned) = (empty.Group, empty.IsPinned);
                _tabs[_tabs.IndexOf(empty)] = tab;
            }
            else _tabs.Add(tab);
            Settings.AddRecent(repo.Root);
        }
        Activate(tab);
        return tab;
    }

    private void NewTab()
    {
        var tab = new RepoTab(null);
        _tabs.Add(tab);
        Activate(tab);
    }

    private void Activate(RepoTab? tab)
    {
        if (tab?.Group is { Collapsed: true } g) g.Collapsed = false;
        _active = tab;
        ShowActive();
        SaveTabs();
        if (tab?.View is { } v) _ = v.OnActivatedAsync();
    }

    private void ShowActive()
    {
        foreach (var t in _tabs) if (t.View != null) t.View.IsVisible = t == _active;
        _startPage.IsVisible = _active?.View == null;
        if (_startPage.IsVisible) RefreshStartPage();
        RenderTabs();
    }

    private void CycleTab(int step)
    {
        var visible = _tabs.Where(t => t.Group?.Collapsed != true).ToList();
        int i = _active == null ? -1 : visible.IndexOf(_active);
        if (visible.Count < 2 || i < 0) return;
        ClearSelection();
        Activate(visible[(i + step + visible.Count) % visible.Count]);
    }

    private void CloseTab(RepoTab tab) => RemoveTabs(new[] { tab });

    private void RemoveTabs(IReadOnlyCollection<RepoTab> tabs)
    {
        bool closingActive = _active != null && tabs.Contains(_active);
        var next = closingActive ? TabLayout.NextActive(_tabs, _active!, tabs) : _active;
        foreach (var t in tabs) DetachView(t);
        _tabs = _tabs.Where(t => !tabs.Contains(t)).ToList();
        ClearSelection();
        if (closingActive) Activate(next);
        else { RenderTabs(); SaveTabs(); }
    }

    /// <summary>複数のタブを閉じる (2 つ以上なら確認する)。</summary>
    private async Task CloseTabsAsync(List<RepoTab> tabs)
    {
        if (tabs.Count == 0) return;
        if (tabs.Count > 1 && !await Dialog.ConfirmAsync(this, L("タブを閉じる"),
                L($"{tabs.Count} 個のタブを閉じます。") + "\n\n" + string.Join("\n", tabs.Take(8).Select(t => "・" + t.Name)) + (tabs.Count > 8 ? L($"\n… ほか {tabs.Count - 8} 個") : ""),
                L("閉じる"))) return;
        RemoveTabs(tabs);
    }

    // ---- 選択 (Ctrl / Shift + クリック)

    private void OnTabPressed(RepoTab t, KeyModifiers mods)
    {
        if (mods.HasFlag(MacIntegration.IsMac ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            // 選択に加える / 外す (表示中のタブも最初から選択に含める)
            if (!_tabs.Any(x => x.IsSelected) && _active != null) _active.IsSelected = true;
            t.IsSelected = !t.IsSelected;
            _selectAnchor = t;
            RenderTabs();
            return;
        }
        if (mods.HasFlag(KeyModifiers.Shift))
        {
            int a = _tabs.IndexOf(_selectAnchor ?? _active ?? t), b = _tabs.IndexOf(t);
            if (a < 0) a = b;
            for (int i = 0; i < _tabs.Count; i++) _tabs[i].IsSelected = i >= Math.Min(a, b) && i <= Math.Max(a, b) && _tabs[i].Group?.Collapsed != true;
            RenderTabs();
            return;
        }
        if (!t.IsSelected) ClearSelection();
        _selectAnchor = t;
        if (t != _active) Activate(t);
        else RenderTabs();
    }

    private void ClearSelection() { foreach (var t in _tabs) t.IsSelected = false; }

    /// <summary>操作の対象: 選んだタブに含まれていれば選んだタブすべて、そうでなければそのタブだけ。</summary>
    private List<RepoTab> TargetTabs(RepoTab clicked)
    {
        var selected = _tabs.Where(x => x.IsSelected).ToList();
        if (selected.Count > 1 && selected.Contains(clicked)) return selected;
        ClearSelection();
        return new List<RepoTab> { clicked };
    }

    // ---- 右クリックのメニュー

    private ContextMenu TabMenu(RepoTab tab)
    {
        var targets = TargetTabs(tab);
        bool many = targets.Count > 1;
        string Count(string text) => many ? text + L($" ({targets.Count} タブ)") : text;
        MenuItem Item(string header, Action run, bool enabled = true) => RepoView.Item(header, () => { run(); return Task.CompletedTask; }, enabled);
        var items = new List<Control>();
        var others = TabLayout.Groups(_tabs).Where(g => targets.Any(t => t.Group != g)).ToList();
        if (others.Count == 0) items.Add(Item(Count(L("新しいグループに追加")), () => AddToNewGroup(targets)));
        else
        {
            var sub = new List<Control> { Item(L("新しいグループ"), () => AddToNewGroup(targets)), new Separator() };
            foreach (var g in others)
            {
                var mi = Item(g.Name.Length > 0 ? g.Name : L($"名前のないグループ ({_tabs.Count(t => t.Group == g)} タブ)"), () => AddToGroup(targets, g));
                mi.Icon = Dot(g.Color);
                sub.Add(mi);
            }
            items.Add(new MenuItem { Header = new TextBlock { Text = Count(L("グループに追加")) }, ItemsSource = sub });
        }
        if (targets.Any(t => t.Group != null)) items.Add(Item(Count(L("グループから外す")), () => SetOrder(TabLayout.RemoveFromGroups(_tabs, targets))));
        items.Add(new Separator());
        // グループのタブは、グループごとピン留めする
        bool unpin = targets.All(t => t.IsPinned), grouped = targets.Any(t => t.Group != null);
        items.Add(Item(Count(unpin
            ? grouped ? L("ピン留めを外す (グループごと)") : L("ピン留めを外す")
            : grouped ? L("ピン留め (グループごと)") : L("ピン留め")), () => SetOrder(TabLayout.SetPinned(_tabs, targets, !unpin))));
        if (!many && tab.View != null)
        {
            items.Add(new Separator());
            items.Add(RepoView.Item(L("タブの名前を変更…"), () => RenameTabAsync(tab)));
        }
        items.Add(new Separator());
        items.Add(RepoView.Item(Count(L("タブを閉じる")), () => CloseTabsAsync(targets)));
        var rest = _tabs.Where(t => !targets.Contains(t) && !t.IsPinned).ToList();   // ピン留めしたタブは残す
        items.Add(RepoView.Item(L("ほかのタブを閉じる"), () => CloseTabsAsync(rest), rest.Count > 0));
        return RepoView.Menu(items.ToArray());
    }

    private static Border Dot(string color) => new() { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Palette.Of(TabGroup.HexOf(color)) };

    /// <summary>タブの名前を変更する (空にするとリポジトリの名前に戻る)。</summary>
    private async Task RenameTabAsync(RepoTab tab)
    {
        var original = tab.View!.Repo.Name;
        var d = new Dialog(L("タブの名前を変更"), L("変更"), 420);
        var box = d.AddTextBox(L("名前"), tab.CustomName ?? original, L($"空にすると「{original}」に戻ります"));
        d.AddText(tab.Path, dim: true);
        if (!await d.ShowAsync(this)) return;
        var name = box.Text?.Trim() ?? "";
        tab.CustomName = name.Length == 0 || name == original ? null : name;
        if (tab.CustomName == null) Settings.TabNames.Remove(tab.Path);
        else Settings.TabNames[tab.Path] = tab.CustomName;
        RenderTabs();
        SaveTabs();
    }

    // ---- グループ

    private void AddToNewGroup(List<RepoTab> targets)
    {
        var g = new TabGroup { Color = TabLayout.NextColor(_tabs) };
        SetOrder(TabLayout.AddToNewGroup(_tabs, targets, g));
        // 名前をすぐ付けられるように
        Dispatcher.UIThread.Post(() => { if (_tabBar.ChipOf(g) is { } chip) EditGroup(g, chip); }, DispatcherPriority.Loaded);
    }

    private void AddToGroup(List<RepoTab> targets, TabGroup g)
    {
        var order = TabLayout.AddToGroup(_tabs, targets, g);
        if (_active?.Group == g) g.Collapsed = false;
        SetOrder(order);
    }

    private void ToggleGroup(TabGroup g)
    {
        g.Collapsed = !g.Collapsed;
        ClearSelection();
        if (g.Collapsed && _active?.Group == g)
        {
            // 表示中のタブがかくれるので、ほかのタブに移る (なければ新しいタブ)
            if (TabLayout.AfterCollapse(_tabs, _active) is { } next) Activate(next);
            else NewTab();
            return;
        }
        RenderTabs();
        SaveTabs();
    }

    private void NewTabInGroup(TabGroup g)
    {
        var tab = new RepoTab(null) { Group = g, IsPinned = TabLayout.IsPinned(_tabs, g) };
        _tabs.Insert(_tabs.FindLastIndex(t => t.Group == g) + 1, tab);
        ClearSelection();
        Activate(tab);
    }

    private void CloseGroup(TabGroup g, bool delete)
    {
        var tabs = _tabs.Where(t => t.Group == g).ToList();
        if (tabs.Count == 0) return;
        if (!delete) Settings.ClosedTabGroups.Insert(0, TabLayout.Setting(g, tabs));
        RemoveTabs(tabs);
    }

    private Task<bool> ConfirmDeleteGroupAsync(string name) =>
        Dialog.ConfirmAsync(this, L("グループを削除"), L($"グループ「{TabGroup.LabelOf(name)}」を削除しますか？"), L("削除"), danger: true);

    /// <summary>グループの名前・色の変更と、グループへの操作 (ラベルの右クリック)。</summary>
    private void EditGroup(TabGroup g, Control chip)
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var panel = new StackPanel { Width = 280, Spacing = 2 };
        panel.Children.Add(new TextBlock { Text = L("グループ名"), Foreground = Palette.TextDim, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 3) });
        var name = new TextBox { Text = g.Name, Margin = new Thickness(0, 0, 0, 6) };
        panel.Children.Add(name);
        name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; flyout.Hide(); } };
        var color = g.Color;
        var swatches = new List<(Border Ring, string Key)>();
        var colors = new WrapPanel { Margin = new Thickness(-3, 0, 0, 6) };
        void Mark() { foreach (var (ring, key) in swatches) ring.BorderBrush = key == color ? Palette.Text : Brushes.Transparent; }
        foreach (var (key, label, hex) in TabGroup.Palette)
        {
            // 選んでいる色は、外側の輪で示す
            var ring = new Border
            {
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(12), Padding = new Thickness(2), Margin = new Thickness(1),
                Child = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Palette.Of(hex) },
            };
            var b = new Button { Content = ring, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Tag = key };
            ToolTip.SetTip(b, label);
            b.Click += (_, _) => { color = key; Mark(); };
            colors.Children.Add(b);
            swatches.Add((ring, key));
        }
        Mark();
        panel.Children.Add(colors);
        panel.Children.Add(new Border { Height = 1, Background = Palette.BorderBrush, Margin = new Thickness(0, 0, 0, 4) });
        void Command(string label, Func<Task> run, bool danger = false)
        {
            var b = new Button
            {
                Content = new TextBlock { Text = label, Foreground = danger ? Palette.DiffDelFg : Palette.Text }, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(6, 5),
            };
            b.Click += async (_, _) => { flyout.Hide(); await run(); };
            panel.Children.Add(b);
        }
        Func<Task> Do(Action action) => () => { action(); return Task.CompletedTask; };
        bool pinned = TabLayout.IsPinned(_tabs, g);
        Command(L("新しいタブをグループに追加"), Do(() => NewTabInGroup(g)));
        Command(pinned ? L("グループのピン留めを外す") : L("グループをピン留め"), Do(() => SetOrder(TabLayout.SetPinned(_tabs, _tabs.Where(t => t.Group == g).ToList(), !pinned))));
        Command(L("グループを解除 (タブは残す)"), async () =>
        {
            if (!await Dialog.ConfirmAsync(this, L("グループを解除 (タブは残す)"), L($"グループ「{TabGroup.LabelOf(g.Name)}」を解除しますか？"), L("グループを解除"))) return;
            foreach (var t in _tabs.Where(t => t.Group == g)) t.Group = null;
            SetOrder(_tabs);
        });
        Command(L("グループを閉じる"), Do(() => CloseGroup(g, delete: false)));
        Command(L("グループを削除"), async () => { if (await ConfirmDeleteGroupAsync(g.Name)) CloseGroup(g, delete: true); }, danger: true);
        flyout.Content = panel;
        flyout.Opened += (_, _) => { name.Focus(); name.SelectAll(); };
        // 閉じたときに反映する (打つたびに描き直すと、位置を合わせているラベルがなくなって閉じてしまう)
        flyout.Closing += (_, _) =>
        {
            var text = name.Text?.Trim() ?? "";
            if (text == g.Name && color == g.Color) return;
            (g.Name, g.Color) = (text, color);
            RenderTabs();
            SaveTabs();
        };
        LastGroupEditor = panel;
        flyout.ShowAt(chip);
    }

    internal static StackPanel? LastGroupEditor { get; private set; }   // テスト用: 最後に出したグループの編集

    private void ShowClosedGroups()
    {
        var items = new List<Control>();
        var delete = new List<Control>();
        foreach (var saved in Settings.ClosedTabGroups)
        {
            var open = RepoView.Item(TabGroup.LabelOf(saved.Name), () => ReopenGroupAsync(saved));
            open.Icon = Dot(saved.Color);
            ToolTip.SetTip(open, string.Join("\n", saved.Paths));
            items.Add(open);
            delete.Add(RepoView.Item(TabGroup.LabelOf(saved.Name), async () =>
            {
                if (!await ConfirmDeleteGroupAsync(saved.Name)) return;
                Settings.ClosedTabGroups.Remove(saved);
                RenderTabs();
                SaveTabs();
            }));
        }
        items.Add(new Separator());
        items.Add(new MenuItem { Header = new TextBlock { Text = L("グループを削除") }, ItemsSource = delete });
        var menu = RepoView.Menu(items.ToArray());
        RepoView.LastMenu = menu;
        menu.Open(_tabBar.ClosedGroupsButton);
    }

    private async Task ReopenGroupAsync(TabGroupSetting saved)
    {
        if (_restoring) return;
        var repos = await Task.WhenAll(saved.Paths.Select(p => p.Length == 0 ? Task.FromResult<GitRepo?>(null) : GitRepo.OpenAsync(p)));
        if (repos.Any(r => r != null)) await RestorePendingTabsAsync();
        if (!Settings.ClosedTabGroups.Contains(saved)) return;   // 待っている間に、もう一度押された
        var missing = saved.Paths.Where((p, i) => p.Length > 0 && repos[i] == null).ToList();
        if (missing.Count > 0)
        {
            await Dialog.ShowMessageAsync(this, L("グループを開く"), Terms.T(L("以下のリポジトリを開けません。")) + "\n" + string.Join("\n", missing));
            return;
        }
        var g = new TabGroup { Name = saved.Name, Color = saved.Color };
        var tabs = new List<RepoTab>();
        foreach (var repo in repos)
        {
            var tab = repo == null ? new RepoTab(null) : FindTab(repo.Root) ?? CreateTab(repo);
            if (tabs.Contains(tab)) continue;
            if (!_tabs.Contains(tab)) _tabs.Add(tab);
            tabs.Add(tab);
        }
        if (tabs.Count == 0) return;
        var order = TabLayout.Move(_tabs, tabs, _tabs.Count);
        foreach (var t in tabs) (t.Group, t.IsPinned) = (g, saved.Pinned);
        _tabs = TabLayout.NormalizePins(order);
        Settings.ClosedTabGroups.Remove(saved);
        ClearSelection();
        Activate(tabs[0]);
    }

    // ---- 保存と復元

    private void SaveTabs()
    {
        if (_restoring) return;
        var s = Settings;
        if (_tabsPending) { s.Save(); return; }   // 空のタブで上書きしない
        s.OpenRepos = _tabs.Where(t => t.View != null).Select(t => t.Path).ToList();
        s.OpenTabs = _tabs.Select(t => t.Path).ToList();
        s.ActiveIndex = _active == null ? 0 : Math.Max(0, _tabs.IndexOf(_active));
        s.TabGroups = TabLayout.Settings(_tabs);
        s.PinnedTabs = _tabs.Count(t => t.IsPinned);
        s.Save();
    }

    /// <summary>前回のタブを戻す。並べるだけで、中身は表示するタブから順に読み込む。</summary>
    private async Task RestoreTabsAsync(bool startup = true)
    {
        var s = Settings;
        // タブのなかった版から更新したときは、最後に開いていたリポジトリ
        var paths = s.OpenTabs ?? (s.OpenRepos.Count > 0 ? s.OpenRepos : s.RecentRepos.Where(Directory.Exists).Take(1).ToList());
        _restoring = true;
        try
        {
            GitRepo?[] repos;
            while (true)
            {
                repos = await Task.WhenAll(paths.Select(p => p.Length == 0 ? Task.FromResult<GitRepo?>(null) : GitRepo.OpenAsync(p)));
                // フォルダがなくなったタブは戻さない。git が動かないだけなら、どのタブも捨てない
                _tabsPending = paths.Where((p, i) => p.Length > 0 && repos[i] == null).Any() && !await GitRunner.IsUsableAsync();
                if (!_tabsPending) break;
                if (!startup || Program.ScreenshotPath != null
                    || !await Dialog.ConfirmAsync(this, L("前回のタブ"), GitMissingMessage + "\n\n" + L("前回のタブは残してあります。git を使えるようになると、元に戻ります。"), L("もう一度試す"))) break;
            }
            if (_tabsPending && !startup) return;
            if (_tabsPending) repos = Array.Empty<GitRepo?>();
            var restored = repos.Select((repo, i) => repo != null ? CreateTab(repo) : paths[i].Length == 0 ? new RepoTab(null) : null).ToList();
            foreach (var t in restored.Take(s.PinnedTabs)) if (t != null) t.IsPinned = true;
            _tabs = TabLayout.RestoreGroups(restored.OfType<RepoTab>().ToList(), restored, s.TabGroups, bySavedOrder: true);
            _active = restored.ElementAtOrDefault(s.ActiveIndex) ?? _tabs.FirstOrDefault(t => t.Group?.Collapsed != true) ?? _tabs.FirstOrDefault();
            if (_active?.Group is { } g) g.Collapsed = false;
        }
        catch
        {
            _tabsPending = _restoreFailed = true;   // 保存したタブを、空のタブで上書きしない
            throw;
        }
        finally { _restoring = false; }
        ShowActive();
        if ((!startup || Program.StartupRepos.Count == 0) && _active?.View is { } v) await v.EnsureInitializedAsync();
    }

    private Task? _retryRestore;

    /// <summary>git を使えるようになったとき: 起動のときに戻せなかったタブを戻す (ほかのタブを足す前に呼ぶ)。</summary>
    private Task RestorePendingTabsAsync()
    {
        if (_retryRestore is { IsCompleted: false }) return _retryRestore;
        return _tabsPending && !_restoreFailed ? _retryRestore = Retry() : Task.CompletedTask;

        async Task Retry()
        {
            await RestoreTabsAsync(startup: false);
            if (!_tabsPending) _ = InitializeBackgroundTabsAsync();
        }
    }

    /// <summary>残りのタブを、裏で 1 つずつ読み込む。</summary>
    private async Task InitializeBackgroundTabsAsync()
    {
        foreach (var t in _tabs.ToList())
            if (t.View is { } v && _tabs.Contains(t)) await v.EnsureInitializedAsync();
    }
}
