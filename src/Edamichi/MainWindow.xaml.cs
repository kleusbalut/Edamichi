using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Edamichi.Dialogs;
using Edamichi.Git;
using Edamichi.Views;

namespace Edamichi;

/// <summary>タブ1つ分。View が null のときは「新しいタブ」(スタートページ)。</summary>
public sealed partial class RepoTab : INotifyPropertyChanged, ITabEntry
{
    private bool _isActive;
    private bool _dirty;

    public RepoTab(RepoView? view)
    {
        View = view;
    }

    public RepoView? View { get; }
    public bool IsEmpty => View == null;
    private string? _customName;
    private bool _isSelected;

    /// <summary>タブの表示名 (名前を付けていればそれ、なければリポジトリの名前)。</summary>
    public string Name => _customName ?? View?.Repo.Name ?? L("新しいタブ");

    /// <summary>ユーザーが付けた名前 (null = リポジトリの名前)。</summary>
    public string? CustomName
    {
        get => _customName;
        set { _customName = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); OnChanged(nameof(Name)); OnChanged(nameof(TabTip)); }
    }

    /// <summary>Ctrl / Shift + クリックで選んだタブ (まとめてグループに追加・閉じる)。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected == value) return; _isSelected = value; OnChanged(); }
    }

    public string TabTip => _customName != null ? $"{_customName}\n{Path}" : Path;
    public string Path => View?.Repo.Root ?? "";
    public string Glyph => IsEmpty ? "" : "";

    public bool IsActive
    {
        get => _isActive;
        set { _isActive = value; OnChanged(); }
    }

    public bool Dirty
    {
        get => _dirty;
        set { if (_dirty == value) return; _dirty = value; OnChanged(nameof(DirtyVisibility)); }
    }

    public Visibility DirtyVisibility => _dirty ? Visibility.Visible : Visibility.Collapsed;

    private bool _isPinned;

    /// <summary>ピン留めしたタブ (タブバーの左端に並べ、スクロールしない)。グループのタブは、グループのほかのタブと同じ。</summary>
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value) return;
            _isPinned = value;
            OnChanged();
            OnChanged(nameof(PinVisibility));
            OnChanged(nameof(CloseVisibility));
        }
    }

    public Visibility PinVisibility => _isPinned ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>ピン留めしたタブには閉じるボタンを出さない (うっかり閉じないように。右クリック・Ctrl+W では閉じられる)。</summary>
    public Visibility CloseVisibility => _isPinned ? Visibility.Collapsed : Visibility.Visible;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    private void Notify(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public sealed record RecentItem(string Name, string Path);

public partial class MainWindow : Window
{
    private readonly Settings _settings;
    private readonly ObservableCollection<RepoTab> _tabs = new();
    private RepoTab? _active;

    /// <summary>ポップアップを出している間、画面の WebView2 を隠す (閉じたら、隠したタブの画面を戻す)。</summary>
    private readonly PopupWebHider<RepoView> _webHider = new((v, hidden) => v.SetWebHidden(hidden));
    private bool _recreating;
    /// <summary>必要なツールの確認は起動時に 1 回だけ (テーマ切替でウィンドウを作り直したときは出さない)。</summary>
    private static bool s_setupChecked;

    public MainWindow()
    {
        InitializeComponent();
        NativeMethods.UseDarkTitleBar(this);
        _settings = App.TestMode && !App.UiTest ? new Settings() : Settings.Load();
        if (App.LayoutOverride is { } lo) _settings.Layout = lo;
        if (App.PathModeOverride is { } pm) _settings.FilePathMode = pm;
        if (App.DiffEditorOverride is { } de)
        {
            _settings.DiffEditor = de;
            // テストでは実際のエディタがなくても、見つかったことにする
            if (ExternalEditors.Find(de) == null)
                ExternalEditors.Override = new[] { new ExternalEditor(de, "VS Code", "code.exe", ExternalEditors.VsCodeArgs) };
        }
        if (App.TestSideBySide) _settings.DiffSideBySide = true;
        if (App.TestSidebarCollapsed) _settings.SidebarCollapsed = true;
        if (App.TestDefaultAccount is { } da) _settings.SetDefaultAccount("github.com", da);
        _settings.RepoFolders.AddRange(App.TestRepoFolders);
        _settings.RecentRepos.AddRange(App.TestRecent);
        if (App.TestHideQuickBar) _settings.ShowQuickLaunchBar = false;
        ApplyQuickBarVisibility();
        TabStrip.ItemsSource = _tabs;
        Deactivated += (_, _) => EndTabDrag();
        UpdateClosedGroupsButton();
        // コミット欄の「作成者」: ログインしているアカウントと、名前とメールを変えたときの反映
        RepoView.AccountsForHost = host => _ghAccounts.Where(a => a.Ok && string.Equals(a.Host, host, StringComparison.OrdinalIgnoreCase)).Select(a => a.User).ToList();
        RepoView.IdentitiesChanged = RefreshIdentitiesAsync;

        if (App.UiTest)
        {
            // UI テスト: 画面に出して操作できるようにする (大きさは撮影と同じ)
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = 0;
            Top = 0;
            Width = 1400;
            Height = 860;
        }
        else if (App.TestMode)
        {
            // テスト時は前面に出さない (テーマ切替で作り直したウィンドウも同じ)
            ShowActivated = false;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -20000;
            Top = -20000;
            Width = App.ScreenshotWindowWidth ?? 1400;
            Height = 860;
        }
        else
        {
            Width = _settings.WindowWidth;
            Height = _settings.WindowHeight;
            // 画面に収まる位置とサイズにする。
            // (既定のサイズより小さい画面や、別の環境で保存した位置だと、
            //  タイトルバー代わりのタブバーが画面の外に出て操作できなくなるため)
            NativeMethods.FitToWorkArea(this, _settings.WindowLeft, _settings.WindowTop);
            if (_settings.WindowMaximized) WindowState = WindowState.Maximized;
        }

        Loaded += OnLoaded;
        Quick.Closed += () => _webHider.RestoreAll();
        Loaded += (_, _) => OnWindowStateChanged(this, EventArgs.Empty);
        // Edamichi に戻ってきたときの更新は、ウィンドウが元に戻ってから少し待って行う。
        // (最小化から戻る途中で git などを起動すると、タスクバーの 1 回目のクリックで前面にはなるが最小化のまま残り、
        //  2 回目のクリックでようやく開く、という状態になるため)
        Activated += (_, _) => ScheduleActivationRefresh();
        StateChanged += (_, _) => { if (_activationPending && WindowState != WindowState.Minimized) RunActivationRefreshSoon(); };
        ActivationSettled += async () =>
        {
            if (_active?.View != null) await _active.View.OnActivatedAsync();
        };
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // git・GitHub CLI などが見つからなければ、インストールのガイドを出す
        if (!App.TestMode && !s_setupChecked) { s_setupChecked = true; Dialogs.SetupGuide.ShowIfNeeded(this, _settings); }
        bool fromArgs = App.StartupRepos.Count > 0;
        var paths = fromArgs ? App.StartupRepos.ToList() : (_settings.OpenTabs ?? _settings.OpenRepos).ToList();
        // テスト用: 同じリポジトリのタブをたくさん開く (タブが収まらないときの表示)
        if (App.TestRepeatTab > 1 && paths.Count > 0) paths = Enumerable.Repeat(paths[0], App.TestRepeatTab).ToList();
        if (!App.TestMode) App.StartupRepos.Clear(); // テーマ切替でウィンドウを作り直したときは設定から復元する
        var activeIndex = fromArgs ? paths.Count - 1 : _settings.ActiveIndex;

        // 前回のタブを復元: まずタブだけ並べ (git rev-parse のみ)、選択中のタブを先に読み込む
        // (グループを戻すまでは保存しない。途中で保存すると、まだ戻していないグループが空で保存される)
        _restoringTabs = true;
        var repos = await OpenReposAsync(paths);
        // git が動かないだけなら、保存したタブを捨てない (直してからやり直せるようにする)
        while (_tabsPending = await IsGitBrokenAsync(paths, repos))
        {
            if (App.ScreenshotPath != null || !PromptDialog.Confirm(this, L("前回のタブ"),
                    L("git を使えません。git をインストールしてから、もう一度開いてください。") + "\n\n" + L("前回のタブは残してあります。git を使えるようになると、元に戻ります。"), L("もう一度試す"))) break;
            if (!App.TestMode) Dialogs.Dependencies.Check();   // いまインストールした git は、PATH が古くて見つからないことがある
            repos = await OpenReposAsync(paths);
        }
        var restored = new RepoTab?[paths.Count];
        for (int i = 0; i < repos.Length; i++)
        {
            if (repos[i] is { } repo) restored[i] = AddRepoTab(repo, activate: false);
            else if (paths[i].Length == 0)
            {
                restored[i] = new RepoTab(null);
                _tabs.Add(restored[i]!);
            }
            else if (_tabsPending) continue;   // 初期化を勧めない
            else if (fromArgs && Directory.Exists(paths[i]))
            {
                if (await ShowWslErrorAsync(paths[i])) continue;
                if (App.ScreenshotDialog == "init") _dialogHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                await OfferInitAsync(paths[i]);
                if (App.ScreenshotDialog == "init" && !App.TestRunDialog) { Close(); return; }
            }
            else if (fromArgs) MessageDialog.Show(this, L("リポジトリを開く"), L($"フォルダが見つかりません:\n{paths[i]}"));
        }
        if (!fromArgs || App.TestMode) RestoreGroups(restored, restoreSession: !fromArgs);
        _restoringTabs = false;
        if (_tabs.Count > 0)
        {
            var first = restored.ElementAtOrDefault(activeIndex) ?? _tabs.FirstOrDefault(t => t.Group?.Collapsed != true);
            if (first != null) Activate(first);
            else NewTab();
            if (first?.View is { } firstView) await firstView.EnsureInitializedAsync();
            // 残りのタブは順番に裏で読み込む (切り替えたタブはその場で読み込まれる)
            foreach (var t in _tabs.ToList())
                if (t.View != null && t != first) await t.View.EnsureInitializedAsync();
        }
        else { ShowWelcome(); SaveOpenRepos(); }

        // リポジトリのフォルダの中を裏で探しておく (クイック起動の一覧に使う)
        if (!_foldersScanned && _settings.RepoFolders.Count > 0) _folderScan = ScanRepoFoldersAsync();
        await LoadAccountsAsync();   // タイトルバーのアカウントのアイコン
        await StartNotificationsAsync();   // タイトルバーのベル (GitHub の通知)
        StartUpdateChecks();   // 新しい版の確認 (あればタイトルバーに「更新があります」)
        if (App.TestTabDragScroll) await DragToLeftEdgeForTestAsync();
        if (App.ScreenshotPath != null) await TakeScreenshotAndExitAsync();
    }

    // ================================================================== タブ

    public async Task<bool> OpenRepoAsync(string path, bool activate = true, bool showErrors = true)
    {
        var existing = _tabs.FirstOrDefault(t => !t.IsEmpty && string.Equals(t.Path, path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (existing != null) { if (activate) ActivateExisting(existing); return true; }

        var repo = await GitRepo.OpenAsync(path);
        if (repo == null)
        {
            // Git リポジトリではないフォルダ: その場で初期化できるようにする
            if (showErrors && Directory.Exists(path)) return !await ShowWslErrorAsync(path) && await OfferInitAsync(path);
            if (showErrors) MessageDialog.Show(this, L("リポジトリを開く"), L($"フォルダが見つかりません:\n{path}"));
            return false;
        }
        existing = _tabs.FirstOrDefault(t => !t.IsEmpty && string.Equals(t.Path, repo.Root, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { if (activate) ActivateExisting(existing); return true; }

        if (_tabsPending)
        {
            await RestorePendingTabsAsync();
            existing = _tabs.FirstOrDefault(t => !t.IsEmpty && string.Equals(t.Path, repo.Root, StringComparison.OrdinalIgnoreCase));
            if (existing != null) { if (activate) ActivateExisting(existing); return true; }
        }

        var tab = AddRepoTab(repo, activate);
        await tab.View!.EnsureInitializedAsync();
        return true;
    }

    /// <summary>WSL の中のフォルダを、リポジトリではないこと以外の理由で開けなかったら、その理由を表示する (表示したら true)。</summary>
    private async Task<bool> ShowWslErrorAsync(string path)
    {
        if (await GitRepo.WslOpenErrorAsync(path) is not { } error) return false;
        MessageDialog.Show(this, L("リポジトリを開く"), error);
        return true;
    }

    /// <summary>タブを追加する (読み込みはまだしない。表示時か EnsureInitializedAsync で読み込む)。</summary>
    private RepoTab AddRepoTab(GitRepo repo, bool activate, bool save = true)
    {
        var view = new RepoView(repo, _settings) { Visibility = Visibility.Collapsed };
        var tab = new RepoTab(view);
        if (_settings.TabNames.TryGetValue(repo.Root, out var tabName)) tab.CustomName = tabName;
        view.HeaderChanged += () =>
        {
            tab.Dirty = view.ChangeCount > 0;
            if (tab == _active) UpdateTitle();
        };
        view.LayoutChangeRequested += SetLayout;
        view.FilePathModeRequested += SetFilePathMode;
        view.SidebarToggleRequested += collapsed => SetSidebarCollapsed(collapsed);
        view.QuickLaunchRequested += () => OpenQuickLaunch();
        view.OpenRepoRequested += path => _ = OpenRepoAsync(path);
        view.WorktreeRemoved += path =>
        {
            var t = _tabs.FirstOrDefault(x => !x.IsEmpty && string.Equals(x.Path, path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
            if (t != null) CloseTab(t);
        };
        Host.Children.Add(view);

        // 「新しいタブ」から開いたときは、そのタブを置き換える
        if (activate && _active is { IsEmpty: true } empty)
        {
            tab.Group = empty.Group;   // グループの中の「新しいタブ」から開いたら、そのグループに入る
            tab.IsPinned = empty.IsPinned;
            _tabs[_tabs.IndexOf(empty)] = tab;
        }
        else _tabs.Add(tab);

        _settings.AddRecent(repo.Root);
        if (activate) Activate(tab);
        else if (save) SaveOpenRepos();
        return tab;
    }

    /// <summary>既に開いているリポジトリへ移動。「新しいタブ」から来た場合はそのタブを閉じる。</summary>
    private void ActivateExisting(RepoTab existing)
    {
        if (_active is { IsEmpty: true } empty && empty != existing) _tabs.Remove(empty);
        Activate(existing);
    }

    private void NewTab()
    {
        var tab = new RepoTab(null);
        _tabs.Add(tab);   // 新しいタブは常に最後尾
        Activate(tab);
    }

    private void Activate(RepoTab tab)
    {
        if (tab.Group is { Collapsed: true } cg) cg.Collapsed = false;
        RefreshTabGroups();
        foreach (var t in _tabs)
        {
            t.IsActive = t == tab;
            if (t.View != null) t.View.Visibility = t == tab ? Visibility.Visible : Visibility.Collapsed;
        }
        _active = tab;
        UpdateAccountButton();
        if (tab.IsEmpty) ShowWelcomeContent();
        else Welcome.Visibility = Visibility.Collapsed;
        UpdateTitle();
        SaveOpenRepos();
        if (tab.View != null) _ = tab.View.OnActivatedAsync();
        // タブがスクロールしているときは、選んだタブが見えるようにする (並べ終わってから)
        Dispatcher.BeginInvoke(() => TabPart(tab, "tab")?.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnTabScrollLeft(object sender, RoutedEventArgs e) => TabBar.ScrollBy(-240);
    private void OnTabScrollRight(object sender, RoutedEventArgs e) => TabBar.ScrollBy(240);

    private void CloseTab(RepoTab tab) => RemoveTabs(new[] { tab });

    private void RemoveTabs(IReadOnlyCollection<RepoTab> tabs, bool keepNewTab = false)
    {
        var active = _active;
        bool closingActive = active != null && tabs.Contains(active);
        var next = closingActive ? TabLayout.NextActive(_tabs, active!, tabs) : null;
        foreach (var tab in tabs)
        {
            if (!_tabs.Remove(tab)) continue;
            if (tab.View != null)
            {
                tab.View.Dispose();
                Host.Children.Remove(tab.View);
            }
        }
        if (closingActive)
        {
            if (next != null) Activate(next);
            else if (keepNewTab) NewTab();
            else ShowWelcome();
            if (_active != null) return;
        }
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void ShowWelcome()
    {
        _active = null;
        ShowWelcomeContent();
        UpdateTitle();
    }

    private void ShowWelcomeContent()
    {
        Welcome.Visibility = Visibility.Visible;
        RecentList.ItemsSource = _settings.RecentRepos.Where(WslPath.ExistsOrWsl)
            .Select(p => new RecentItem(System.IO.Path.GetFileName(p.TrimEnd('\\')), p)).ToList();
        ShowRepoFolders();
    }

    private void UpdateTitle()
    {
        if (_active?.View == null) { Title = "Edamichi"; return; }
        var b = _active.View.CurrentBranch;
        Title = $"{_active.Name}{(b != null ? " — " + b : "")} - Edamichi";
    }

    /// <summary>起動時に前回のタブを並べている間 (グループを戻す前) は保存しない。保存するとグループの設定が空で上書きされる (#11)。</summary>
    private bool _restoringTabs;

    /// <summary>git を使えず、前回のタブをまだ戻せていない。保存したタブはそのまま残し、git を使えるようになったら戻す。</summary>
    private bool _tabsPending;
    private Task? _retryRestore;

    private static Task<GitRepo?[]> OpenReposAsync(IEnumerable<string> paths) =>
        Task.WhenAll(paths.Select(path => path.Length == 0 ? Task.FromResult<GitRepo?>(null) : GitRepo.OpenAsync(path)));

    /// <summary>開けないリポジトリがあり、その原因が git か (WSL の中のリポジトリは WSL の git で開くので、数えない)。</summary>
    private static async Task<bool> IsGitBrokenAsync(IReadOnlyList<string> paths, GitRepo?[] repos) =>
        paths.Where((p, i) => p.Length > 0 && repos[i] == null && !WslPath.IsWsl(WslPath.ResolveDrive(p))).Any() && !await GitRunner.IsUsableAsync();

    /// <summary>git を使えるようになったとき: 起動のときに戻せなかったタブを戻す (ほかのタブを足す前に呼ぶ)。</summary>
    private Task RestorePendingTabsAsync()
    {
        if (_retryRestore is { IsCompleted: false }) return _retryRestore;
        return _tabsPending ? _retryRestore = Retry() : Task.CompletedTask;

        async Task Retry()
        {
            var paths = (_settings.OpenTabs ?? _settings.OpenRepos).ToList();
            var repos = await OpenReposAsync(paths);
            if (await IsGitBrokenAsync(paths, repos)) return;
            _restoringTabs = true;
            try
            {
                // 起動のときに開けたタブ (WSL の中など) と「新しいタブ」は、そのまま使う
                var unused = _tabs.ToList();
                var restored = new RepoTab?[paths.Count];
                for (int i = 0; i < paths.Count; i++)
                {
                    if (paths[i].Length > 0 && repos[i] == null) continue;
                    var root = repos[i]?.Root ?? "";
                    restored[i] = unused.FirstOrDefault(t => string.Equals(t.Path, root, StringComparison.OrdinalIgnoreCase));
                    if (restored[i] is { } open) unused.Remove(open);
                    else if (repos[i] is { } repo) restored[i] = AddRepoTab(repo, activate: false);
                    else _tabs.Add(restored[i] = new RepoTab(null));
                }
                SetTabOrder(restored.OfType<RepoTab>().Concat(unused).ToList());
                RestoreGroups(restored, restoreSession: true);
                _tabsPending = false;
            }
            finally { _restoringTabs = false; }
            _ = InitializeTabsAsync();
        }

        async Task InitializeTabsAsync()
        {
            foreach (var t in _tabs.ToList())
                if (t.View != null && _tabs.Contains(t)) await t.View.EnsureInitializedAsync();
        }
    }

    private void SaveOpenRepos()
    {
        if (_restoringTabs) return;
        if (_tabsPending) { _settings.Save(); return; }   // 戻せていないタブを、空で上書きしない
        _settings.OpenRepos = _tabs.Where(t => !t.IsEmpty).Select(t => t.Path).ToList();
        _settings.OpenTabs = _tabs.Select(t => t.Path).ToList();
        _settings.ActiveIndex = _active == null ? 0 : Math.Max(0, _tabs.IndexOf(_active));
        _settings.TabGroups = TabLayout.Settings(_tabs);
        _settings.PinnedTabs = PinnedCount;
        _settings.Save();
    }

    private RepoTab? _selectAnchor;

    private void OnTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RepoTab t }) return;
        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Control) != 0)
        {
            // Ctrl + クリック: 選択に加える / 外す (表示中のタブも最初から選択に含める)
            if (!_tabs.Any(x => x.IsSelected) && _active != null) _active.IsSelected = true;
            t.IsSelected = !t.IsSelected;
            _selectAnchor = t;
            e.Handled = true;
            return;
        }
        if ((mods & ModifierKeys.Shift) != 0)
        {
            // Shift + クリック: 起点 (最後にクリックしたタブ、なければ表示中のタブ) からここまでを選ぶ
            var anchor = _selectAnchor ?? _active ?? t;
            int a = _tabs.IndexOf(anchor), b = _tabs.IndexOf(t);
            if (a < 0) a = b;
            foreach (var x in _tabs) x.IsSelected = false;
            for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++)
                if (_tabs[i].TabVisibility == Visibility.Visible) _tabs[i].IsSelected = true;
            e.Handled = true;
            return;
        }
        if (!t.IsSelected) ClearTabSelection();
        _selectAnchor = t;
        Activate(t);
    }

    private void ClearTabSelection()
    {
        foreach (var x in _tabs) x.IsSelected = false;
    }

    /// <summary>操作の対象のタブ: 右クリックしたタブが選択に含まれていれば選択中のすべて、そうでなければそのタブだけ。</summary>
    private List<RepoTab> TargetTabs(RepoTab clicked)
    {
        var selected = _tabs.Where(x => x.IsSelected).ToList();
        if (selected.Contains(clicked) && selected.Count > 1) return selected;
        ClearTabSelection();
        return new List<RepoTab> { clicked };
    }

    /// <summary>複数のタブを閉じる (2 つ以上なら確認する)。</summary>
    private void CloseTabs(List<RepoTab> tabs)
    {
        if (tabs.Count == 0) return;
        if (tabs.Count > 1 && !PromptDialog.Confirm(this, L("タブを閉じる"),
                L($"{tabs.Count} 個のタブを閉じます。") + "\n\n" + string.Join("\n", tabs.Take(8).Select(t => "・" + t.Name)) + (tabs.Count > 8 ? L($"\n… ほか {tabs.Count - 8} 個") : ""),
                L("閉じる")))
            return;
        ClearTabSelection();
        RemoveTabs(tabs);
    }

    /// <summary>タブの名前を変更する (空にするとリポジトリの名前に戻る)。</summary>
    private void RenameTab(RepoTab tab)
    {
        if (tab.IsEmpty) return;
        var d = new PromptDialog(this, L("タブの名前を変更"), L("変更"), width: 420);
        var box = d.AddTextBox(L("名前"), tab.CustomName ?? tab.View!.Repo.Name, L($"空にすると「{tab.View!.Repo.Name}」に戻ります"));
        d.AddText(tab.Path, dim: true, mono: true);
        if (d.ShowDialog() != true) return;
        var name = box.Text.Trim();
        tab.CustomName = name.Length == 0 || name == tab.View.Repo.Name ? null : name;
        if (tab.CustomName == null) _settings.TabNames.Remove(tab.Path);
        else _settings.TabNames[tab.Path] = tab.CustomName;
        UpdateTitle();
        _settings.Save();
    }

    private void OnTabMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { DataContext: RepoTab t }) CloseTab(t);
    }

    private void OnTabClose(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RepoTab t }) CloseTab(t);
        e.Handled = true;
    }

    private void OnNewTabClick(object sender, RoutedEventArgs e) => NewTab();

    // ---- タイトルバー (タブバー) の空き領域: ダブルクリックで最大化 / 元に戻す、ドラッグで移動
    private bool _restoreOnDrag;
    /// <summary>空き領域を最後にクリックした時刻 (この領域で受け取ったクリックだけ)。</summary>
    private DateTime _lastTabBarClick = DateTime.MinValue;

    private void OnTabBarEmptyMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 通知やメニューなどのポップアップを開いているとき、最初のクリックはポップアップを閉じるのに使われてここには届かないが、
        // WPF はそれも数えて次のクリックを ClickCount 2 にする。直前のクリックもここで受け取っていたときだけダブルクリックとみなす
        var now = DateTime.UtcNow;
        bool isDouble = e.ClickCount == 2 && now - _lastTabBarClick <= NativeMethods.DoubleClickTime;
        _lastTabBarClick = isDouble ? DateTime.MinValue : now;
        if (isDouble)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
            return;
        }
        e.Handled = true;
        // 押しただけでは動かさない (すぐ DragMove するとクリックの数え方がリセットされ、ダブルクリックが効かなくなる)。
        // 押したまま少し動かしたら移動を始める (OnTabBarEmptyMouseMove)
        _dragFrom = e.GetPosition(this);
        if (WindowState == WindowState.Maximized) _restoreOnDrag = true;
        else _pendingDrag = true;
        ((UIElement)sender).CaptureMouse();
    }

    private bool _pendingDrag;
    private Point _dragFrom;

    private void OnTabBarEmptyMouseUp(object sender, MouseButtonEventArgs e)
    {
        _pendingDrag = _restoreOnDrag = false;
        ((UIElement)sender).ReleaseMouseCapture();
    }

    /// <summary>
    /// 押したまま動かしたらウィンドウを移動する。最大化中なら元のサイズに戻して、カーソルの位置でつかんだまま移動する。
    /// </summary>
    private void OnTabBarEmptyMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { _pendingDrag = _restoreOnDrag = false; return; }
        if (!_pendingDrag && !_restoreOnDrag) return;
        var moved = e.GetPosition(this) - _dragFrom;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        ((UIElement)sender).ReleaseMouseCapture();
        if (_pendingDrag)
        {
            _pendingDrag = false;
            try { DragMove(); } catch (InvalidOperationException) { }
            return;
        }
        _restoreOnDrag = false;
        var pos = e.GetPosition(this);
        double ratio = ActualWidth > 0 ? pos.X / ActualWidth : 0.5;
        var screen = PointToScreen(pos);
        var dpi = VisualTreeHelper.GetDpi(this);
        WindowState = WindowState.Normal;
        Left = screen.X / dpi.DpiScaleX - RestoreBounds.Width * ratio;
        Top = screen.Y / dpi.DpiScaleY - pos.Y;
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    private void OnTabBarEmptyRightUp(object sender, MouseButtonEventArgs e)
    {
        SystemCommands.ShowSystemMenu(this, PointToScreen(e.GetPosition(this)) is var p
            ? new Point(p.X / VisualTreeHelper.GetDpi(this).DpiScaleX, p.Y / VisualTreeHelper.GetDpi(this).DpiScaleY) : default);
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void OnCloseWindow(object sender, RoutedEventArgs e) => Close();

    private void OnMaximizeRestore(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private bool _activationPending;
    private int _activationReq;

    /// <summary>ウィンドウがアクティブになり、表示が落ち着いたとき (最小化からの復帰が終わってから)。</summary>
    private event Func<Task>? ActivationSettled;

    private void ScheduleActivationRefresh()
    {
        _activationPending = true;
        if (WindowState == WindowState.Minimized) return;   // 復帰 (StateChanged) を待つ
        RunActivationRefreshSoon();
    }

    private async void RunActivationRefreshSoon()
    {
        var req = ++_activationReq;
        await Task.Delay(300);
        if (req != _activationReq || !_activationPending || WindowState == WindowState.Minimized || !IsActive) return;
        _activationPending = false;
        if (ActivationSettled is { } h)
            foreach (var d in h.GetInvocationList().Cast<Func<Task>>())
            {
                try { await d(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
    }

    /// <summary>最大化すると画面の外にはみ出す分 (リサイズ枠) を内側に寄せる。</summary>
    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        MaxGlyph.Text = max ? "" : "";
        MaxButton.ToolTip = max ? L("元に戻す") : L("最大化");
        var o = max ? NativeMethods.MaximizedOverhang(this) : 0;
        RootFrame.Margin = new Thickness(o);
        RootFrame.BorderThickness = new Thickness(max ? 0 : 1);
        // 元のサイズに戻したときに、画面の外 (特に上) にはみ出さないようにする
        if (WindowState == WindowState.Normal && IsLoaded) NativeMethods.FitToWorkArea(this, Left, Top);
    }

    // ================================================================== レイアウト / 設定

    /// <summary>レイアウトはアプリ全体で共通。全タブに反映して保存する。</summary>
    private void SetLayout(HistoryLayout layout)
    {
        _active?.View?.SaveLayoutSizes();
        _settings.Layout = layout;
        foreach (var t in _tabs) t.View?.ApplyLayout(layout);
        _settings.Save();
    }

    /// <summary>GitHub のアカウントの管理 (既定の変更・追加・ログアウト)。変わったら、すべてのタブの GitHub の画面を読み直す。</summary>
    public async Task ManageGitHubAccountsAsync(string? preferHost = null)
    {
        var dir = _active?.View?.Repo.Root ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        await AccountsDialog.ShowAsync(this, dir, preferHost ?? _active?.View?.GitHubHost, async () =>
        {
            await LoadAccountsAsync();   // ログアウトで既定がなくなったら、残ったアカウントを既定にする
            foreach (var t in _tabs.ToList())
                if (t.View != null) await t.View.OnGitHubAccountChangedAsync();
        }, LoginInBrowserAsync, DefaultUser, SetDefaultAccountAsync);
        await LoadAccountsAsync();
    }

    /// <summary>ファイル名の表示方法 (アプリ全体で共通。設定に保存)。</summary>
    private void SetFilePathMode(string mode)
    {
        _settings.FilePathMode = mode is "full" or "tree" ? mode : "name";
        foreach (var t in _tabs) t.View?.ApplyFilePathMode(_settings.FilePathMode);
        _settings.Save();
    }

    /// <summary>Ctrl+L: レイアウトは「すべての Commit」画面だけのものなので、ほかの画面では何もしない。</summary>
    private void ToggleLayout()
    {
        if (_active?.View is { IsHistoryView: false }) return;
        SetLayout(_settings.Layout == HistoryLayout.Stacked ? HistoryLayout.Columns : HistoryLayout.Stacked);
    }

    // ---- サイドバーの折りたたみ (アプリ全体で共通)
    private void ToggleSidebar() => SetSidebarCollapsed(!_settings.SidebarCollapsed);

    private void SetSidebarCollapsed(bool collapsed)
    {
        _active?.View?.SaveSidebarWidth();
        _settings.SidebarCollapsed = collapsed;
        foreach (var t in _tabs) t.View?.SetSidebarCollapsed(collapsed);
        _settings.Save();
    }

    // ---- ショートカット一覧 (F1)
    private void ShowShortcuts()
    {
        var rows = new (string Key, string What)[]
        {
            ("Ctrl+P", L("クイック起動 (ブランチ・コマンド・コミットを検索して実行)")),
            ("Ctrl+O / Ctrl+T / Ctrl+W", L("リポジトリを開く / 新しいタブ / タブを閉じる")),
            ("Ctrl+Tab / Ctrl+Shift+Tab", L("次 / 前のタブ")),
            ("Ctrl+1 / Ctrl+2", L("ローカル変更 / すべてのコミット")),
            ("Ctrl+3 / Ctrl+4 / Ctrl+5", L("プルリクエスト / Issue / ファイル")),
            ("Ctrl+L / Ctrl+B", L("レイアウト切替 / サイドバーの折りたたみ")),
            ("Ctrl+F", L("コミットを検索 (Enter: 次、Shift+Enter: 前)")),
            ("J / K", L("コミット一覧で下 / 上へ")),
            ("Alt+↓ / Alt+↑", L("差分で次 / 前のハンクへ")),
            ("Ctrl+Shift+F / L / P", L("フェッチ / プル / プッシュ")),
            ("Ctrl+Shift+S / B", L("スタッシュ / ブランチ作成")),
            ("Enter / Space", L("ファイル一覧でステージ・ステージ解除")),
            ("Delete", L("未ステージのファイルの変更を破棄")),
            (Views.SubmitKey.Gesture, L("コミット・コメントの送信 (入力中。設定で Ctrl+Enter / Enter を選べます)")),
            ("Ctrl+Enter", L("ダイアログの OK (複数行の入力欄でも)")),
            ("Ctrl+C", L("差分で選択した行をコピー")),
            ("F5 / Ctrl+R", L("更新 (プルリクエスト / Issue の一覧と表示中の内容も)")),
            ("F1", L("この一覧")),
        };
        var d = new PromptDialog(this, L("キーボードショートカット"), L("閉じる"), width: 560);
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = new TextBlock { Text = rows[i].Key, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 12, Margin = new Thickness(0, 3, 8, 3) };
            var w = new TextBlock { Text = Terms.T(rows[i].What), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3), ToolTip = Terms.Tip(rows[i].What) };
            Grid.SetRow(k, i); Grid.SetRow(w, i); Grid.SetColumn(w, 1);
            grid.Children.Add(k); grid.Children.Add(w);
        }
        d.AddElement(grid);
        if (d.OkButton.Parent is StackPanel sp && sp.Children.Count > 1) sp.Children.RemoveAt(1);
        d.ShowDialog();
    }

    // ---- クイック起動 (Ctrl+P)
    private void OnQuickBoxClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenQuickLaunch();
    }

    public void OpenQuickLaunch(string query = "")
    {
        var items = new List<QuickItem>();
        if (_active?.View != null) items.AddRange(_active.View.GetQuickItems());

        QuickItem Cmd(string title, string keywords, string glyph, Func<Task> run, string shortcut = "") => new()
        {
            Group = L("コマンド"), Title = Terms.T(title), Keywords = title + " " + keywords, Glyph = glyph,
            Shortcut = shortcut, IsCommand = true, Run = run,
        };
        items.Add(Cmd(L("レイアウトを切り替え (上下 / 3カラム)"), "layout columns", "", () => { ToggleLayout(); return Task.CompletedTask; }, "Ctrl+L"));
        items.Add(Cmd(L("サイドバーの表示を切り替え"), "sidebar collapse", "", () => { ToggleSidebar(); return Task.CompletedTask; }, "Ctrl+B"));
        if (NotificationsEnabled)
            items.Add(Cmd(L($"通知を開く (GitHub の返信・メンション{(_notif.UnreadCount > 0 ? L($"、未読 {_notif.UnreadCount} 件") : "")})"), "notifications mention reply bell tsuuchi",
                "\uEA8F", async () => { ShowNotifPanel(); await RefreshNotificationsAsync(); await LoadNotifCommentsAsync(); }));
        items.Add(Cmd(L("新しいタブ"), "new tab", "", () => { NewTab(); return Task.CompletedTask; }, "Ctrl+T"));
        items.Add(Cmd(L("キーボードショートカット一覧"), "keyboard shortcuts help keys", "", () => { ShowShortcuts(); return Task.CompletedTask; }, "F1"));
        items.Add(Cmd(L("リポジトリを開く…"), "open repository folder", "", BrowseAndOpenAsync, "Ctrl+O"));
        items.Add(Cmd(L("GitHub のアカウント: 既定の変更・追加・ログアウト…"), "github account gh auth login switch user", "", () => ManageGitHubAccountsAsync()));
        items.Add(Cmd(_settings.FilePathMode == "full" ? L("ファイルの表示: ファイル名の後ろにフォルダ") : L("ファイルの表示: リポジトリのルートからのパス"),
            "file path name folder display", "", () => { SetFilePathMode(_settings.FilePathMode == "full" ? "name" : "full"); return Task.CompletedTask; }));
        if (_active?.View is { } av)
            items.Add(Cmd(L("リモートを設定 (GitHub に作成 / 既存を選ぶ / URL)…"), "remote github gh repo create add origin", "", () => av.SetupRemoteAsync()));
        items.Add(Cmd(L("リポジトリをクローン…"), "clone", "", () => { OnCloneClick(this, new RoutedEventArgs()); return Task.CompletedTask; }));
        items.Add(Cmd(L("設定 (テーマ・Git 用語・自動フェッチ・送信キー)…"), "settings theme dark light terms enter submit", "", () => { OnSettingsClick(this, new RoutedEventArgs()); return Task.CompletedTask; }));
        if (_active != null)
            items.Add(Cmd(L("タブを閉じる"), "close tab", "", () => { if (_active != null) CloseTab(_active); return Task.CompletedTask; }, "Ctrl+W"));

        foreach (var t in _tabs.Where(t => t != _active && !t.IsEmpty))
        {
            var tab = t;
            items.Add(new QuickItem { Group = L("タブ"), Title = tab.Name, Desc = tab.Path, Glyph = "", Run = () => { Activate(tab); return Task.CompletedTask; } });
        }
        foreach (var p in _settings.RecentRepos.Where(p => WslPath.ExistsOrWsl(p) && !_tabs.Any(t => string.Equals(t.Path, p, StringComparison.OrdinalIgnoreCase))))
        {
            var path = p;
            items.Add(new QuickItem { Group = L("最近使ったリポジトリ"), Title = System.IO.Path.GetFileName(path.TrimEnd('\\')), Desc = path, Glyph = "", Run = () => OpenRepoAsync(path) });
        }
        foreach (var p in FolderRepos().Where(p => !_settings.RecentRepos.Contains(p, StringComparer.OrdinalIgnoreCase)
                     && !_tabs.Any(t => string.Equals(t.Path, p, StringComparison.OrdinalIgnoreCase))))
        {
            var path = p;
            items.Add(new QuickItem { Group = L("フォルダのリポジトリ"), Title = System.IO.Path.GetFileName(path.TrimEnd('\\')), Desc = path, Glyph = "", Run = () => OpenRepoAsync(path) });
        }
        _webHider.Hide(_active?.View);
        Quick.Open(items, query);
    }

    private static readonly (int Minutes, string Label)[] AutoFetchOptions =
    {
        (0, L("オフ")), (1, L("1 分ごと")), (5, L("5 分ごと")), (10, L("10 分ごと")), (30, L("30 分ごと")),
    };

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var d = CreateSettingsDialog(out var language, out var theme, out var terms, out var combo, out var submit, out var applyAccounts);
        if (d.ShowDialog() != true) return;

        applyAccounts();
        var newLanguage = language() == 1 ? "en" : "ja";
        bool languageChanged = newLanguage != (Loc.English ? "en" : "ja");
        _settings.Language = newLanguage;

        _settings.AutoFetchMinutes = AutoFetchOptions[Math.Max(0, combo.SelectedIndex)].Minutes;
        foreach (var t in _tabs) t.View?.SetAutoFetch(_settings.AutoFetchMinutes);
        _settings.EnterToSend = submit() == 1;
        Views.SubmitKey.EnterSends = _settings.EnterToSend;
        foreach (var t in _tabs) t.View?.ApplySubmitKey();

        var newTheme = theme() == 1 ? "Light" : "Dark";
        var newEnglish = terms() == 0;
        if (_restartForUpdate)
        {
            // 設定の「更新して再起動」: 設定を保存して閉じる (Velopack が新しい版に入れ替えて起動し直す。言語・テーマも次の起動で反映)
            _settings.Theme = newTheme;
            _settings.GitTermsEnglish = newEnglish;
            _settings.Save();
            Close();
            return;
        }
        if (languageChanged)
        {
            // 文言は起動時に決まるので、言語の変更は再起動して反映する
            _settings.Theme = newTheme;
            _settings.GitTermsEnglish = newEnglish;
            _settings.Save();
            if (PromptDialog.Confirm(this, L("言語を変更"), L("言語の変更は、Edamichi を再起動すると反映されます。今すぐ再起動しますか？"), L("再起動")))
                Restart();
            return;
        }
        if (newTheme != _settings.Theme || newEnglish != _settings.GitTermsEnglish)
        {
            _settings.Theme = newTheme;
            _settings.GitTermsEnglish = newEnglish;
            Terms.English = newEnglish;
            RecreateWindow(newTheme);
        }
        else _settings.Save();
    }

    /// <summary>テスト用: 設定画面で最初に開くページ (0 始まり)。</summary>
    public static int SettingsStartPage { get; set; }

    /// <summary>
    /// 設定画面。左のページ (表示 / フェッチ・プル / 入力 / マージ・リベース / GitHub / ツール) を選んで、右に中身を出す。
    /// applyAccounts は「保存」のときに呼ぶ (テーマ・用語・送信キー・自動フェッチの間隔以外の設定をまとめて反映)。
    /// </summary>
    private PromptDialog CreateSettingsDialog(out Func<int> language, out Func<int> theme, out Func<int> terms, out ComboBox combo, out Func<int> submit, out Action applyAccounts)
    {
        var d = new PromptDialog(this, L("設定"), L("保存"), width: 780);
        d.Body.Margin = new Thickness(0);

        var layout = new Grid { Height = 560 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        var nav = new StackPanel { Margin = new Thickness(8, 12, 8, 8) };
        var navBg = new Border { Background = (Brush)FindResource("Bg2"), Child = nav };
        layout.Children.Add(navBg);
        var sep = new Border { Background = (Brush)FindResource("BorderBrush") };
        Grid.SetColumn(sep, 1);
        layout.Children.Add(sep);
        var pages = new Grid();
        Grid.SetColumn(pages, 2);
        layout.Children.Add(pages);
        d.AddElement(layout);

        var group = "s" + Guid.NewGuid().ToString("N");
        int pageIndex = 0;
        StackPanel Page(string title, string glyph)
        {
            var content = new StackPanel { Margin = new Thickness(22, 16, 22, 12) };
            content.Children.Add(new TextBlock { Text = Terms.T(title), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14) });
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content, Visibility = Visibility.Collapsed };
            pages.Children.Add(scroll);
            var item = new RadioButton
            {
                Style = (Style)FindResource("NavItem"), GroupName = group, Margin = new Thickness(0, 0, 0, 2),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = glyph, Style = (Style)FindResource("Icon"), FontSize = 13, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = Terms.T(title), VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            item.Checked += (_, _) => { foreach (UIElement c in pages.Children) c.Visibility = c == scroll ? Visibility.Visible : Visibility.Collapsed; };
            if (pageIndex++ == SettingsStartPage) item.IsChecked = true;
            nav.Children.Add(item);
            d.SetTarget(content);
            return content;
        }
        void Heading(string text) => d.AddText(text).FontWeight = FontWeights.SemiBold;

        // ---- 表示
        Page(L("表示"), "\uE790");
        // 言語の名前は、どちらの言語の画面でもそのまま見せる (translate: false)
        Heading("言語 / Language");
        language = d.AddRadios(new[]
        {
            ("日本語", "Japanese"),
            ("English", "英語"),
        }, Loc.English ? 1 : 0, translate: false);
        d.AddText(L("変更は再起動すると反映されます。"), dim: true);
        Heading(L("テーマ"));
        var (themeCards, themeSel) = OptionCards.Create(new[]
        {
            new OptionCards.Option("Dark", L("ダーク"), L("既定のテーマ"), OptionCards.ThemePreview("Dark")),
            new OptionCards.Option("Light", L("ライト"), L("明るい背景のテーマ"), OptionCards.ThemePreview("Light")),
        }, _settings.Theme == "Light" ? "Light" : "Dark", this);
        d.AddElement(themeCards);
        theme = () => themeSel() == "Light" ? 1 : 0;
        if (Loc.English)
        {
            // 英語の画面では Git 用語も英語 (カタカナ表記は日本語の画面だけ)
            var keep = _settings.GitTermsEnglish ? 0 : 1;
            terms = () => keep;
        }
        else
        {
            Heading(L("Git 用語の表示"));
            // ツールバーのボタンを、それぞれの表記で並べて見せる
            var (termCards, termSel) = OptionCards.Create(new[]
            {
                new OptionCards.Option("en", L("英語"), L("Commit, Push, Branch, Merge … (それ以外の文言は日本語)"), OptionCards.ToolbarPreview(true, this)),
                new OptionCards.Option("ja", L("日本語"), L("コミット, プッシュ, ブランチ, マージ …"), OptionCards.ToolbarPreview(false, this)),
            }, _settings.GitTermsEnglish ? "en" : "ja", this);
            d.AddElement(termCards);
            terms = () => termSel() == "en" ? 0 : 1;
            d.AddText(L("どちらの表示でも、Git 用語にマウスを合わせると簡単な説明が出ます。"), dim: true);
        }
        Heading(L("変更ファイルの表示"));
        d.AddText(L("ローカル変更とコミットの変更ファイルの一覧で、ファイルをどう並べるか。ファイル一覧の「表示 ▾」からも切り替えられます。"), dim: true);
        var (pathCards, pathMode) = Views.FileModePicker.Cards(_settings.FilePathMode, this);
        d.AddElement(pathCards);
        Heading(L("コミット欄の位置"));
        d.AddText(L("ローカル変更の、コミットメッセージを入力する欄の位置です。"), dim: true);
        var (commitCards, commitPos) = OptionCards.Create(new[]
        {
            new OptionCards.Option("diff", L("差分の下 (既定)"), L("差分を見ながらメッセージを書けます。ファイル一覧を縦に広く使えます"), OptionCards.CommitBoxPreview(true, this)),
            new OptionCards.Option("list", L("ファイル一覧の下"), L("ステージしたファイルのすぐ下で書けます。差分を縦に広く使えます"), OptionCards.CommitBoxPreview(false, this)),
        }, _settings.CommitBoxBelowDiff ? "diff" : "list", this);
        d.AddElement(commitCards);
        Heading(L("タイトルバー"));
        var quickBar = d.AddCheckBox(L("クイック起動の入力欄を表示する"), _settings.ShowQuickLaunchBar,
            L("タイトルバーの「クイック起動」の欄です。表示しないときも Ctrl+P (サイドバーを折りたたんでいるときはアイコン) で開けます。"));

        // ---- リポジトリのフォルダ
        Page(L("リポジトリのフォルダ"), "");
        var folders = AddRepoFolderSettings(d);

        // ---- フェッチ・プル
        Page(L("フェッチ・プル"), "\uE895");
        var current = AutoFetchOptions.FirstOrDefault(o => o.Minutes == _settings.AutoFetchMinutes).Label ?? L("5 分ごと");
        combo = d.AddCombo(L("自動フェッチの間隔"), AutoFetchOptions.Select(o => o.Label), current);
        combo.Margin = new Thickness(0, 0, 0, 6);
        d.AddText(L("チェックアウト中のブランチの追跡先 (例: origin/main) を定期的にフェッチし、")
                  + L("プルできるコミット数 (↓) とグラフを最新に保ちます。資格情報の入力画面は出さず、失敗したときはステータスバーに表示します。"), dim: true);
        Heading(L("自動フェッチの対象"));
        var scope = d.AddRadios(new[]
        {
            (L("開いているすべてのタブ"), L("裏のタブも定期的にフェッチします。タブを切り替えたときには、すでに最新です")),
            (L("表示中のタブだけ (既定)"), L("裏のタブはフェッチしません (通信と負荷を減らす)。タブを表示したとき、間隔を過ぎていればその場でフェッチします")),
        }, _settings.AutoFetchAllTabs ? 0 : 1);
        d.AddText(L("プルリクエスト / Issue を表示中は、その一覧と内容も同じ間隔で更新します (Edamichi に戻ってきたときにも更新)。"), dim: true);

        // ---- 入力
        Page(L("入力"), "\uE765");
        Heading(L("コミット・コメントの送信キー"));
        submit = d.AddRadios(new[]
        {
            (L("Ctrl+Enter で送信 (既定)"), L("Enter は改行。コミットメッセージの概要欄で Enter を押すと説明欄へ移ります")),
            (L("Enter で送信"), L("改行は Shift+Enter。日本語入力の変換確定の Enter では送信しません")),
        }, _settings.EnterToSend ? 1 : 0, translate: false);
        d.AddText(L("コミットメッセージ、プルリクエスト / Issue のコメント欄、レビューのコメントで使います。ダイアログはどの欄でも Ctrl+Enter で OK です。"), dim: true);

        // ---- マージ・リベース
        Page(L("マージ・リベース"), "\uE8AB");
        var anim = d.AddCheckBox(L("結果のプレビューをアニメーションで再生する"), _settings.IntegrateAnimation,
            L("取り込み・プル・リバートのダイアログで、押すと履歴がどう変わるか (どのブランチが動き、どれが変わらないか) を動きで見せます。オフにすると結果の状態だけを表示します。"));

        // ---- GitHub
        Page("GitHub", "\uE77B");
        Heading(L("既定のアカウント"));
        var applyDefaults = AddDefaultAccountCombos(d);
        var notif = d.AddCheckBox(L("GitHub の通知を確認する (タイトルバーのベル)"), _settings.GitHubNotifications,
            L("ログインしているアカウントごとに、自分が作成・コメントした PR / Issue への返信、メンション、レビュー依頼を GitHub の通知から確認し、未読の数をベルに出します。"));
        var accounts = new Button
        {
            Content = L("アカウントの管理… (既定の変更・追加・ログアウト)"),
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 10),
        };
        accounts.Click += async (_, _) => await ManageGitHubAccountsAsync();
        d.AddElement(accounts);

        // ---- ツール
        Page(L("ツール・その他"), "\uE90F");
        Heading(L("必要なツール"));
        d.AddText(L("Git・GitHub CLI (gh)・WebView2 ランタイムがインストールされているかを確認し、足りなければインストールの方法を表示します。"), dim: true);
        var setup = new Button
        {
            Content = L("必要なツールを確認…"),
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 14),
        };
        setup.Click += (_, _) => Dialogs.SetupGuide.Show(d, _settings);
        d.AddElement(setup);
        Heading(L("差分を表示するエディタ"));
        d.AddText(L("選ぶと、差分の「統合 / 左右」の横に「～で Diff を表示」が出て、そのエディタで差分を開けます。ファイルの右クリックメニューには、見つかったエディタで開く項目が出ます。"), dim: true);
        var editors = ExternalEditors.Installed;
        var editorNames = new[] { L("使わない") }.Concat(editors.Select(e => e.Name)).ToList();
        var editorCombo = d.AddCombo(L("エディタ"), editorNames, ExternalEditors.Find(_settings.DiffEditor)?.Name ?? editorNames[0]);
        editorCombo.Margin = new Thickness(0, 0, 0, 6);
        if (editors.Count == 0)
            d.AddText(L("対応しているエディタ (VS Code) が見つかりません。インストールすると選べるようになります。"), dim: true);
        var editorSpacer = d.AddText("");
        editorSpacer.Margin = new Thickness(0, 0, 0, 6);
        Heading(L(".gitignore"));
        var ignoreEditor = d.AddCheckBox(L("ダブルクリックで .gitignore のエディタを開く"), _settings.OpenGitIgnoreInEditor,
            L("ローカル変更・ファイルの一覧で .gitignore をダブルクリックしたとき、Edamichi の .gitignore のエディタ (別のウィンドウ) で開きます。オフにすると、ほかのファイルと同じ動き (ステージの切り替え・既定のアプリ) になります。サイドバーの「.gitignore を編集」からはいつでも開けます。"));
        Heading(L("設定の保存先"));
        var dir = d.AddText(Settings.Dir, dim: true, mono: true);
        Views.CopyMenu.AttachText(dir);
        var open = new Button { Content = L("フォルダを開く"), Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left };
        open.Click += (_, _) => { try { Directory.CreateDirectory(Settings.Dir); System.Diagnostics.Process.Start(ToolPath.Explorer, Settings.Dir); } catch { } };
        d.AddElement(open);

        // ---- 更新 (新しい版の確認・更新)
        var applyUpdates = AddUpdateSettings(d, Page, Heading);

        d.SetTarget(null);
        applyAccounts = () =>
        {
            _settings.ShowQuickLaunchBar = quickBar.IsChecked == true;
            ApplyQuickBarVisibility();
            if (!folders.SequenceEqual(_settings.RepoFolders))
            {
                bool membershipChanged = !folders.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(_settings.RepoFolders);
                _settings.RepoFolders = folders;
                if (membershipChanged)
                {
                    if (Welcome.Visibility == Visibility.Visible) _folderScan = ScanRepoFoldersAsync();
                    else _foldersScanned = false;
                }
                else if (Welcome.Visibility == Visibility.Visible) RebuildFolderTree();
            }
            _settings.IntegrateAnimation = anim.IsChecked == true;
            Views.IntegratePreview.Animate = _settings.IntegrateAnimation;
            _settings.AutoFetchAllTabs = scope() == 0;
            var editorIndex = editorCombo.SelectedIndex;
            _settings.DiffEditor = editorIndex > 0 && editorIndex <= editors.Count ? editors[editorIndex - 1].Id : null;
            _settings.OpenGitIgnoreInEditor = ignoreEditor.IsChecked == true;
            var below = commitPos() == "diff";
            if (below != _settings.CommitBoxBelowDiff)
            {
                _settings.CommitBoxBelowDiff = below;
                foreach (var t in _tabs) t.View?.ApplyCommitBoxPlacement(below);
            }
            var mode = pathMode();
            if (mode != _settings.FilePathMode) SetFilePathMode(mode);
            applyDefaults();
            applyUpdates();
            if ((notif.IsChecked == true) == _settings.GitHubNotifications) return;
            _settings.GitHubNotifications = notif.IsChecked == true;
            _ = ApplyNotificationSettingAsync();
        };
        return d;
    }

    private void ApplyQuickBarVisibility() =>
        QuickBar.Visibility = _settings.ShowQuickLaunchBar ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>テーマ・用語表示の変更: 配色を差し替えてウィンドウを作り直す (開いているタブは設定から復元)。</summary>
    /// <summary>Edamichi を再起動する (開いているタブは保存して、次の起動で開き直す)。</summary>
    private void Restart()
    {
        Close();
        if (Environment.ProcessPath is { } exe)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false });
    }

    private void RecreateWindow(string theme)
    {
        SaveWindowState();
        _recreating = true;
        App.ApplyTheme(theme);
        var w = new MainWindow();
        Application.Current.MainWindow = w;
        w.Show();
        Close();
    }

    // ================================================================== 開く / クローン

    private async void OnOpenClick(object sender, RoutedEventArgs e) => await BrowseAndOpenAsync();

    private async Task BrowseAndOpenAsync()
    {
        var dlg = new OpenFolderDialog { Title = L("Git リポジトリのフォルダを選択 (Git リポジトリでなければ初期化できます)") };
        if (dlg.ShowDialog(this) == true) await OpenRepoAsync(dlg.FolderName);
    }

    private async void OnCloneClick(object sender, RoutedEventArgs e)
    {
        var baseDir = _settings.RepoFolders.FirstOrDefault(WslPath.ExistsOrWsl)
            ?? _settings.CloneDirectory
            ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "source", "repos");
        var d = new PromptDialog(this, L("リポジトリをクローン"), L("クローン"), width: 560);
        var url = d.AddTextBox(L("リポジトリの URL"), "", "https://github.com/user/repo.git",
            s => string.IsNullOrWhiteSpace(s) ? L("URL を入力してください。") : null);
        var browse = new Button
        {
            Content = L("参照…"),
            Style = (Style)FindResource("FlatButton"),
            Margin = new Thickness(6, 0, 0, 0),
        };
        var parent = d.AddTextBox(L("保存先の親フォルダ"), baseDir, null,
            s => string.IsNullOrWhiteSpace(s) ? L("保存先を入力してください。") : null, actionButton: browse);
        browse.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = L("保存先の親フォルダ") };
            var initial = parent.Text.Trim();
            if (!Directory.Exists(initial)) initial = baseDir;
            if (Directory.Exists(initial)) picker.InitialDirectory = initial;
            if (picker.ShowDialog(d) == true) parent.Text = picker.FolderName;
        };
        var name = d.AddTextBox(L("フォルダ名"), "", L("URL から自動で決まります"));
        url.TextChanged += (_, _) =>
        {
            var n = url.Text.Trim().TrimEnd('/');
            n = n[(n.LastIndexOfAny(new[] { '/', ':' }) + 1)..];
            if (n.EndsWith(".git", StringComparison.Ordinal)) n = n[..^4];
            name.Text = n;
        };
        if (!ShowDialogTestable(d)) return;

        var dest = System.IO.Path.Combine(WslPath.ResolveDrive(parent.Text.Trim()), name.Text.Trim());
        if (Directory.Exists(dest) && Directory.EnumerateFileSystemEntries(dest).Any())
        {
            MessageDialog.Show(this, L("クローン"), L($"保存先のフォルダが空ではありません:\n{dest}"));
            return;
        }
        _settings.CloneDirectory = parent.Text.Trim();
        _settings.Save();

        Cursor = Cursors.Wait;
        var old = Title;
        Title = L($"クローン中… {url.Text.Trim()}");
        // Edamichi の既定のアカウントがあれば、その資格情報でクローンする
        var r = await GitRepo.CloneAsync(url.Text.Trim(), dest, GitRunner.CredentialArgs(_settings.DefaultAccounts));
        Cursor = null;
        Title = old;
        if (!r.Ok)
        {
            MessageDialog.Show(this, L("クローンに失敗しました"), L("git clone が失敗しました。"), r.Stderr);
            return;
        }
        await OpenRepoAsync(dest);
    }

    private async void OnRecentOpen(object sender, MouseButtonEventArgs e)
    {
        if (RecentList.SelectedItem is RecentItem r) await OpenRepoAsync(r.Path);
    }

    private async void OnRecentKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RecentList.SelectedItem is RecentItem r) await OpenRepoAsync(r.Path);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        foreach (var p in paths)
        {
            var dir = Directory.Exists(p) ? p : System.IO.Path.GetDirectoryName(p);
            if (dir != null) await OpenRepoAsync(dir);
        }
    }

    // ================================================================== ショートカット

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift);

        if (Quick.IsOpen)
        {
            // クイック起動中は入力欄にキーを渡す (Ctrl+P でもう一度押すと閉じる)
            if (ctrl && key == Key.P && !shift) { e.Handled = true; Quick.Close(); }
            return;
        }
        if (ctrl && !shift && key == Key.P) { e.Handled = true; OpenQuickLaunch(); return; }
        if (key == Key.F1) { e.Handled = true; ShowShortcuts(); return; }
        if (mods == ModifierKeys.Alt && key is Key.Up or Key.Down && _active?.View != null)
        {
            e.Handled = true;
            _active.View.JumpHunk(key == Key.Down ? +1 : -1);
            return;
        }
        if (ctrl && !shift && key == Key.B) { e.Handled = true; ToggleSidebar(); return; }
        if (key == Key.Escape && _dragTabs != null) { e.Handled = true; EndTabDrag(); return; }
        if (ctrl && !shift && key == Key.O) { e.Handled = true; await BrowseAndOpenAsync(); return; }
        if (ctrl && !shift && key == Key.T) { e.Handled = true; NewTab(); return; }
        if (ctrl && !shift && key == Key.W && _active != null) { e.Handled = true; CloseTab(_active); return; }
        if (ctrl && key == Key.Tab && _active != null)
        {
            e.Handled = true;
            var visible = _tabs.Where(t => t.Group?.Collapsed != true).ToList();
            int i = visible.IndexOf(_active);
            if (visible.Count > 1 && i >= 0)
            {
                ClearTabSelection();
                Activate(visible[(i + (shift ? visible.Count - 1 : 1)) % visible.Count]);
            }
            return;
        }
        var v = _active?.View;
        if (v == null) return;

        if (key == Key.F5 || (ctrl && !shift && key == Key.R)) { e.Handled = true; await v.RefreshEverythingAsync(); }
        else if (ctrl && !shift && key == Key.D1) { e.Handled = true; v.ShowChanges(); }
        else if (ctrl && !shift && key == Key.D2) { e.Handled = true; v.ShowHistory(); }
        else if (ctrl && !shift && key == Key.D3) { e.Handled = true; v.ShowPullRequests(); }
        else if (ctrl && !shift && key == Key.D4) { e.Handled = true; v.ShowIssues(); }
        else if (ctrl && !shift && key == Key.D5) { e.Handled = true; v.ShowFiles(); }
        else if (ctrl && !shift && key == Key.F) { e.Handled = true; v.FocusSearch(); }
        else if (ctrl && !shift && key == Key.L) { e.Handled = true; ToggleLayout(); v.ShowHistory(); }
        else if (ctrl && shift && key == Key.F) { e.Handled = true; await v.FetchAsync(); }
        else if (ctrl && shift && key == Key.L) { e.Handled = true; await v.PullAsync(); }
        else if (ctrl && shift && key == Key.P) { e.Handled = true; await v.PushAsync(null); }
        else if (ctrl && shift && key == Key.S) { e.Handled = true; await v.StashAsync(); }
        else if (ctrl && shift && key == Key.B) { e.Handled = true; await v.NewBranchFromSelectionAsync(); }
    }

    private void SaveWindowState()
    {
        if (App.TestMode) return;
        _active?.View?.SaveLayoutSizes();
        _active?.View?.SaveSidebarWidth();
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        _settings.WindowLeft = b.Left;
        _settings.WindowTop = b.Top;
        _settings.WindowWidth = b.Width;
        _settings.WindowHeight = b.Height;
        SaveOpenRepos();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!_recreating) SaveWindowState();
        foreach (var t in _tabs) t.View?.Dispose();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        // 作り直し以外でメインウィンドウを閉じたら、表示されていない補助ウィンドウが残っていても必ず終了する
        if (!_recreating && Application.Current.MainWindow is var m && (m == null || m == this || !m.IsVisible))
            Application.Current.Shutdown();
    }

    // ================================================================== テスト用スクリーンショット

    /// <summary>
    /// WebView2 は WPF の描画 (RenderTargetBitmap) に写らないため、各 WebView2 の画面を取得して同じ位置に重ねる (テスト用)。
    /// </summary>
    private static async Task DrawWebViewsAsync(FrameworkElement root, RenderTargetBitmap bmp)
    {
        var webs = new List<Microsoft.Web.WebView2.Wpf.WebView2>();
        void Walk(DependencyObject d)
        {
            if (d is Microsoft.Web.WebView2.Wpf.WebView2 w && w.IsVisible && w.ActualWidth > 0 && w.CoreWebView2 != null) webs.Add(w);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        if (webs.Count == 0) return;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            foreach (var w in webs)
            {
                // 画面の取得が終わらないことがある (表示の途中など) ので、待つのは 5 秒まで。だめならもう一度だけ試す
                MemoryStream? ms = null;
                for (int attempt = 1; attempt <= 2 && ms == null; attempt++)
                {
                    var buf = new MemoryStream();
                    try
                    {
                        var cap = w.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, buf);
                        if (await Task.WhenAny(cap, Task.Delay(5000)) == cap) { await cap; ms = buf; }
                        else App.Trace($"screenshot: web view capture timed out (attempt {attempt})");
                    }
                    catch (Exception ex) { App.Trace("screenshot: web view capture failed: " + ex.Message); }
                }
                if (ms == null) continue;
                ms.Position = 0;
                var img = new BitmapImage();
                img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.StreamSource = ms; img.EndInit();
                var pos = w.TransformToAncestor(root).Transform(new Point(0, 0));
                dc.DrawImage(img, new Rect(pos.X, pos.Y, w.ActualWidth, w.ActualHeight));
            }
        }
        bmp.Render(dv);
    }

    /// <summary>ポップアップ (メニュー) を画面に出さずに描画して保存する (テスト用)。</summary>
    private void SaveElementImage(Control c, string path)
    {
        // メニュー (ContextMenu) はほかの要素の子にできないので、そのまま描画する
        var host = c;
        c.ApplyTemplate();
        host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth * 1.5), (int)Math.Ceiling(host.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        bmp.Render(host);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>ダイアログを表示せずに中身だけ描画して保存する (テスト用。前面に出さない)。</summary>
    private static void SaveDialogImage(Window dlg, string path)
    {
        var content = (FrameworkElement)dlg.Content;
        dlg.Content = null;
        var host = new Border { Background = dlg.Background, Child = content, Width = dlg.Width };
        // 大きさが決まっているウィンドウ (.gitignore のエディタなど) は、その高さで撮る
        if (dlg.SizeToContent == SizeToContent.Manual && !double.IsNaN(dlg.Height)) host.Height = dlg.Height;
        TextElement.SetForeground(host, dlg.Foreground);
        TextElement.SetFontFamily(host, dlg.FontFamily);
        TextElement.SetFontSize(host, dlg.FontSize);
        host.Measure(new Size(dlg.Width, double.PositiveInfinity));
        host.Arrange(new Rect(host.DesiredSize));
        host.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth * 1.5), (int)Math.Ceiling(host.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        bmp.Render(host);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>テスト用: ダイアログの中身を一定間隔で連番の画像にする (アニメーションの撮影。pattern は string.Format の書式)。</summary>
    private static void SaveDialogFrames(Window dlg, string pattern, int count, int intervalMs)
    {
        var content = (FrameworkElement)dlg.Content;
        dlg.Content = null;
        var host = new Border { Background = dlg.Background, Child = content, Width = dlg.Width };
        TextElement.SetForeground(host, dlg.Foreground);
        TextElement.SetFontFamily(host, dlg.FontFamily);
        TextElement.SetFontSize(host, dlg.FontSize);
        // 取り込みのプレビューがあれば、時刻を指定して描く (撮影が遅くても動きが飛ばないように)
        Views.IntegratePreview? preview = null;
        void Find(DependencyObject o)
        {
            if (o is Views.IntegratePreview p) { preview = p; return; }
            foreach (var c in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>()) { Find(c); if (preview != null) return; }
        }
        Find(content);
        double total = preview?.SeekForTest(0) ?? 0;
        if (preview != null) count = (int)Math.Ceiling(total / intervalMs) + 1;
        for (int i = 0; i < count; i++)
        {
            preview?.SeekForTest(i * intervalMs);
            host.Measure(new Size(dlg.Width, double.PositiveInfinity));
            host.Arrange(new Rect(host.DesiredSize));
            host.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth), (int)Math.Ceiling(host.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(host);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(string.Format(CultureInfo.InvariantCulture, pattern, i))) enc.Save(fs);
            if (preview != null) continue;
            // 描画 (CompositionTarget.Rendering) を進めながら待つ
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(intervalMs) };
            t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private async Task TakeScreenshotAndExitAsync()
    {
        if (App.ScreenshotSwitchTheme)
        {
            // テーマ切替 (ウィンドウ作り直し) を実行し、新しいウィンドウ側で撮影する
            App.ScreenshotSwitchTheme = false;
            await Task.Delay(800);
            RecreateWindow(App.IsDark ? "Light" : "Dark");
            return;
        }
        try
        {
            var v = _active?.View;
            if (v != null)
            {
                if (App.ScreenshotToggleLayout)
                {
                    await Task.Delay(500);
                    ToggleLayout();
                }
                if (App.TestCommitFile is { } cf) { v.SelectCommitFileForTest(cf); await Task.Delay(1500); }
                if (App.ScreenshotView == "changes")
                {
                    v.ShowChanges();
                    v.SelectFirstChangeForTest();
                    if (App.ScreenshotSelectChange is { } sc) { v.SelectChangeForTest(sc); await Task.Delay(700); }
                    if (App.ScreenshotSelectLines > 0)
                    {
                        await Task.Delay(700);
                        v.SelectChangeLinesForTest(App.ScreenshotSelectLines);
                    }
                    if (App.ScreenshotSelectText is { } st)
                    {
                        await Task.Delay(700);
                        var n = st.Split(':').Select(int.Parse).ToArray();
                        v.SelectChangeTextForTest(n[0], n[1], n[2], n[3], n.Length > 4 ? n[4] : 0);
                    }
                }
            }
            if (App.ScreenshotNewTab) NewTab();
            if (_folderScan != null) { await _folderScan; await Task.Delay(300); }
            if (App.ScreenshotView == "files" && v != null)
            {
                await v.ShowFilesForTestAsync(App.TestBrowseFile);
                await Task.Delay(600);
                if (App.ScreenshotSelectText is { } fst)
                {
                    var n = fst.Split(':').Select(int.Parse).ToArray();
                    v.SelectFileTextForTest(n[0], n[1], n[2], n[3]);
                    await Task.Delay(300);
                }
            }
            if (App.ScreenshotGitHubView is { } ghv && v != null)
            {
                // pulls / pulls:12 / pulls:12:files / pulls:12:checks / pulls:12:comment / issues:7 / history  (+ --github-mine review|author|assignee)
                var parts = ghv.Split(':');
                await v.OpenGitHubForTestAsync(parts[0], parts.Length > 1 && parts[1].Length > 0 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : null,
                    parts.Length > 2 ? parts[2] : null, App.ScreenshotGitHubMine);
                await Task.Delay(1500);
            }
            if (App.ScreenshotTryPush && v != null) await v.TryPushForTestAsync();
            if (App.ScreenshotTryMerge != null && v != null) await v.TryMergeForTestAsync(App.ScreenshotTryMerge);
            if (App.ScreenshotConflictIndex > 0 && v != null) v.SelectConflictForTest(App.ScreenshotConflictIndex);
            if (App.ScreenshotQuick != null)
            {
                if (_folderScan != null) await _folderScan;
                OpenQuickLaunch(App.ScreenshotQuick);
            }
            if (App.ScreenshotSearch != null && v != null) { v.SetSearchForTest(App.ScreenshotSearch); await Task.Delay(400); }
            if (App.ScreenshotDialog != null)
            {
                await Task.Delay(800);
                var spec = App.ScreenshotDialog;
                if ((spec.StartsWith("merge:", StringComparison.Ordinal) || spec.StartsWith("rebase:", StringComparison.Ordinal) || spec.StartsWith("deliver:", StringComparison.Ordinal)) && v != null)
                {
                    v.DialogTestHook = d =>
                    {
                        if (App.GifFrames > 0) SaveDialogFrames(d, App.ScreenshotPath!, App.GifFrames, 40);
                        else SaveDialogImage(d, App.ScreenshotPath!);
                    };
                    await v.OpenMergeDialogForTestAsync(spec[(spec.IndexOf(':') + 1)..], spec.StartsWith("rebase:", StringComparison.Ordinal), spec.StartsWith("deliver:", StringComparison.Ordinal));
                    return;
                }
                if (spec == "diverge" && v != null)
                {
                    if (App.TestRunDialog)
                    {
                        // おすすめのまま実行し、結果の画面を撮る
                        v.DialogTestHook = _ => { };
                        await v.OpenDivergenceForTestAsync();
                        await Task.Delay(1000);
                    }
                    else
                    {
                        v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                        await v.OpenDivergenceForTestAsync();
                        return;
                    }
                }
                if (spec == "syncfork" && v != null)
                {
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.SyncForkAsync("main");
                    return;
                }
                if ((spec == "newpr" || spec == "newissue") && v != null)
                {
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    if (spec == "newpr") await v.CreatePullRequestAsync(null);
                    else await v.CreateIssueAsync();
                    return;
                }
                if (spec.StartsWith("checkout:", StringComparison.Ordinal) && v != null)
                {
                    // ローカルの変更があって切り替えられないときの確認 (--run-dialog: スタッシュして切り替える)
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.CheckoutWithConfirmAsync(spec[9..], spec[9..]);
                    if (!App.TestRunDialog) return;
                    await Task.Delay(1200);
                }
                if (spec.StartsWith("undo:", StringComparison.Ordinal) && v != null)
                {
                    // undo:<コミットの番号 (0 = 一番上)>[:revert]  このコミットを取り消す
                    var parts = spec.Split(':');
                    v.DialogTestHook = d =>
                    {
                        if (App.GifFrames > 0) SaveDialogFrames(d, App.ScreenshotPath!, App.GifFrames, 40);
                        else SaveDialogImage(d, App.ScreenshotPath!);
                    };
                    await v.OpenUndoForTestAsync(int.Parse(parts[1], CultureInfo.InvariantCulture), parts.Length > 2 && parts[2] == "revert");
                    return;
                }
                if (spec == "pull" && v != null)
                {
                    v.DialogTestHook = d =>
                    {
                        if (App.GifFrames > 0) SaveDialogFrames(d, App.ScreenshotPath!, App.GifFrames, 40);
                        else SaveDialogImage(d, App.ScreenshotPath!);
                    };
                    await v.PullAsync();
                    return;
                }
                if (spec == "remotes" && v != null)
                {
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.ManageRemotesForTestAsync();
                    return;
                }
                if (spec == "setup")
                {
                    // 必要なツールのガイド (テスト用に gh と WebView2 が見つからないことにする)
                    Dialogs.SetupGuide.TestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    Dialogs.SetupGuide.ShowForTest(this, missing: new[] { "gh", "webview2" });
                    return;
                }
                if (spec == "defaultmenu")
                {
                    // Edamichi の既定のアカウントのメニュー (スタートページで出るもの / リポジトリのメニューの下の階層)
                    await LoadAccountsAsync();
                    SaveElementImage(BuildDefaultMenu(), App.ScreenshotPath!);
                    return;
                }
                if (spec == "tabgroup" && BuildGroupEditorForTest() is { } editor)
                {
                    // タブのグループの編集 (右クリックのポップアップの中身。角の外は透明)
                    var host = new ContentControl { Content = editor, Foreground = (Brush)FindResource("Text"), FontFamily = FontFamily, FontSize = FontSize };
                    SaveElementImage(host, App.ScreenshotPath!);
                    return;
                }
                if (spec == "notifications" || spec.StartsWith("notifications:", StringComparison.Ordinal))
                {
                    // 通知センター (ポップアップの中身だけを描画)。notifications:mention などで絞り込み
                    var panel = await BuildNotifPanelForTestAsync(spec.Contains(':') ? spec[(spec.IndexOf(':') + 1)..] : null);
                    var host = new ContentControl { Content = panel, Foreground = (Brush)FindResource("Text"), FontFamily = FontFamily, FontSize = FontSize };
                    SaveElementImage(host, App.ScreenshotPath!);
                    return;
                }
                if (spec == "commitauthor" && v != null)
                {
                    // コミット欄の作成者のメニュー
                    await RefreshIdentitiesAsync();
                    SaveElementImage(v.BuildCommitAuthorMenu(), App.ScreenshotPath!);
                    return;
                }
                if (spec.StartsWith("commitas:", StringComparison.Ordinal) && v != null)
                {
                    // このコミットだけ別のアカウント (コミット欄の作成者の表示を撮る)
                    await RefreshIdentitiesAsync();
                    await v.SetCommitAccountForTestAsync(spec[9..]);
                    await Task.Delay(300);
                }
                if (spec.StartsWith("identity:", StringComparison.Ordinal) && v != null)
                {
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.EditIdentityAsync(spec[9..]);
                    return;
                }
                if (spec.StartsWith("branchmenu:", StringComparison.Ordinal) && v?.BuildBranchMenuForTest(spec[11..]) is { } bm)
                {
                    Views.MenuIcons.Apply(bm);
                    SaveElementImage(bm, App.ScreenshotPath!);
                    return;
                }
                if (spec == "pathmenu" && v != null)
                {
                    var pm = v.BuildPathModeMenu();
                    if (App.TestHighlightItem is { } hi && pm.Items[hi] is MenuItem hmi)
                    {
                        // 選択中 (マウスが乗った状態) の見た目を確かめる
                        var key = typeof(MenuItem).GetField("IsHighlightedPropertyKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null) as DependencyPropertyKey;
                        if (key != null) hmi.SetValue(key, true);
                    }
                    SaveElementImage(pm, App.ScreenshotPath!);
                    return;
                }
                if (spec.StartsWith("ignoremenu:", StringComparison.Ordinal) && v?.BuildIgnoreMenuForTest(spec[11..].Split('|')) is { } im)
                {
                    // 変更ファイルの右クリックの「.gitignore に追加 ▸」の中身 (末尾が / ならフォルダの行)
                    SaveElementImage(im, App.ScreenshotPath!);
                    return;
                }
                if (spec is "gitignore-heading" or "gitignore-heading-edit" && v != null)
                {
                    // .gitignore のエディタ: 複数行の見出し (一覧では 1 つにまとめる) と、その編集ダイアログ
                    var ed = await v.OpenGitIgnoreEditorAsync(null, null);
                    await Task.Delay(1500);
                    var heading = Loc.English
                        ? new[] { "Build output", "Generated by the build script. Do not commit." }
                        : new[] { "ビルドの出力", "ビルドのスクリプトが作るファイル。コミットしない。" };
                    if (spec == "gitignore-heading-edit")
                    {
                        ed.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                        ed.AddHeadingForTest(true, heading);
                        return;
                    }
                    ed.AddHeadingForTest(false, heading);
                    await Task.Delay(500);
                    SaveDialogImage(ed, App.ScreenshotPath!);
                    return;
                }
                if ((spec == "gitignore" || spec == "gitignore-unsaved") && v != null)
                {
                    // .gitignore のエディタ: build/out フォルダをドロップしたところ (適用前)。-unsaved は閉じるときの確認
                    var ed = await v.OpenGitIgnoreEditorAsync(null, null);
                    ed.AddPaths(Array.Empty<string>(), new[] { System.IO.Path.Combine(v.Repo.Root, "build", "out") });
                    await Task.Delay(2500);   // 一致の数
                    if (spec == "gitignore-unsaved")
                    {
                        ed.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                        ed.Close();
                        return;
                    }
                    SaveDialogImage(ed, App.ScreenshotPath!);
                    return;
                }
                if (spec.StartsWith("largefiles:", StringComparison.Ordinal) && v != null)
                {
                    // ステージする前の大きなファイルの確認 (この大きさ以上を大きなファイルとみなす)
                    Views.RepoView.LargeFileThreshold = long.Parse(spec[11..], CultureInfo.InvariantCulture);
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.StageAllForTestAsync();
                    return;
                }
                if (spec == "webmenu" && v != null)
                {
                    SaveElementImage(v.BuildRemoteWebMenu(await v.RemoteWebUrlsAsync()), App.ScreenshotPath!);
                    return;
                }
                if (spec == "update")
                {
                    // 「更新があります」のポップアップ (中身だけを描画)。--update-available <版> と一緒に使う
                    if (await BuildUpdatePanelForTestAsync() is { } panel)
                        SaveElementImage(new ContentControl { Content = panel, Foreground = (Brush)FindResource("Text"), FontFamily = FontFamily, FontSize = FontSize }, App.ScreenshotPath!);
                    return;
                }
                if (spec == "updatebanner")
                {
                    // 新しい版が見つかったとき: タイトルバーの「更新があります」と、リポジトリの画面の下のお知らせ (画面全体を撮る)
                    await CheckForUpdatesAsync(manual: false);
                    await Task.Delay(500);
                }
                if (spec == "notifbanner")
                {
                    // 新しい通知が届いたときのリポジトリの画面上部のお知らせ (未読の先頭 2 件が届いたことにする)
                    await StartNotificationsAsync();
                    await _notif.LoadLatestCommentsAsync();
                    AnnounceNotifications(_notif.Items.Where(n => n.Unread).Take(2).ToList());
                    await Task.Delay(500);
                }
                if (spec == "opennotif")
                {
                    // 通知を開く: そのリポジトリのタブで PR / Issue を開き、既読になったベルを含めて画面全体を撮る
                    await OpenFirstNotificationForTestAsync();
                    await Task.Delay(1500);
                }
                if (spec == "accountmenu")
                {
                    // タイトルバーのアカウントのメニュー (ポップアップは画面の画像に入らないので、メニューだけを描画する)
                    await LoadAccountsAsync();
                    SaveElementImage(BuildAccountMenu(), App.ScreenshotPath!);
                    return;
                }
                if (spec == "login")
                {
                    BrowserLoginDialog.TestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await LoginInBrowserAsync("github.com");
                    if (!App.TestRunDialog) return;
                    await Task.Delay(800);
                }
                if (spec == "accounts")
                {
                    AccountsDialog.TestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await ManageGitHubAccountsAsync();
                    return;
                }
                if (spec == "remote" && v != null)
                {
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.SetupRemoteForTestAsync();
                    if (!App.TestRunDialog) return;
                    await Task.Delay(1500);   // --run-dialog: 設定後の画面を撮る
                }
                if (spec == "largepush" && v != null)
                {
                    // プッシュが容量の上限 (100 MB) で拒否されたとき
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.ShowLargePushForTestAsync();
                    return;
                }
                if (spec == "multiupstream" && v != null)
                {
                    // プルの取り込み元 (上流) が複数設定されているとき (Cannot fast-forward to multiple branches)
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.ShowMultipleUpstreamForTestAsync("refs/heads/develop");
                    return;
                }
                if (spec == "tagclobber" && v != null)
                {
                    // フェッチでタグが拒否されたとき (v1.1.0 が GitHub 側では v1.0.0 のコミットを指していることにする)
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.ShowTagClobberForTestAsync("v1.1.0", "v1.0.0");
                    return;
                }
                if (spec.StartsWith("prconflict:", StringComparison.Ordinal) && int.TryParse(spec[11..], out var conflictNo) && v != null)
                {
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.OpenResolveConflictForTestAsync(conflictNo);
                    return;
                }
                if (spec.StartsWith("prmerge:", StringComparison.Ordinal) && int.TryParse(spec[8..], out var mergeNo) && v != null)
                {
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.OpenMergeForTestAsync(mergeNo);
                    if (!App.TestRunDialog) return;
                    await Task.Delay(1500);   // --run-dialog: マージ後の画面を撮る
                }
                if (spec.StartsWith("review:", StringComparison.Ordinal) && v != null)
                {
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.OpenReviewForTestAsync(int.Parse(spec[7..], CultureInfo.InvariantCulture));
                    if (!App.TestRunDialog) return;
                    await Task.Delay(1500);   // --run-dialog: 送信後の画面を撮る
                }
                if (spec == "push" && v != null)
                {
                    v.DialogTestHook = d => SaveDialogImage(d, App.ScreenshotPath!);
                    await v.PushAsync(null);
                    return;
                }
                PromptDialog? dlg = spec switch
                {
                    "settings" => CreateSettingsDialog(out _, out _, out _, out _, out _, out _),
                    _ => null, // diverge --run-dialog などは、そのままメイン画面を撮る
                };
                if (dlg != null) { SaveDialogImage(dlg, App.ScreenshotPath!); return; }
            }
            await Task.Delay(App.TestAutoFetch ? 4000 : 1500);
            App.Trace("screenshot: waiting for idle");
            if (Environment.GetEnvironmentVariable("EDAMICHI_TRACE") is { Length: > 0 })
            {
                // 画面の配置 (レイアウト) が止まらずに、いつまでも暇にならないときに気づけるよう、1 秒ごとの回数を書く
                int layouts = 0;
                LayoutUpdated += (_, _) => layouts++;
                var t = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(1) };
                t.Tick += (_, _) => { App.Trace($"layouts/s={layouts} left={Left} top={Top} state={WindowState} active={IsActive}"); layouts = 0; };
                t.Start();
            }
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            App.Trace("screenshot: idle");

            var root = (FrameworkElement)Content;
            var dpi = VisualTreeHelper.GetDpi(this);
            var bmp = new RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            // 背景を塗ってから画面を重ねる (VisualBrush は描画範囲に合わせて伸縮するので使わない)
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen())
                dc.DrawRectangle(Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            bmp.Render(bg);
            bmp.Render(root);
            await DrawWebViewsAsync(root, bmp);
            App.Trace("screenshot: web views drawn");
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(App.ScreenshotPath!);
            enc.Save(fs);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            try { File.AppendAllText(System.IO.Path.Combine(Settings.Dir, "error.log"), DateTime.Now + " " + ex + "\n"); } catch { }
        }
        finally
        {
            Application.Current.Shutdown();
        }
    }
}
