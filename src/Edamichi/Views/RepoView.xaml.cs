using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Edamichi.Dialogs;
using Edamichi.Git;
using Edamichi.GitHub;
using Edamichi.Graph;

namespace Edamichi.Views;

public partial class RepoView : UserControl
{
    private const int MaxCommits = 5000;

    private RefsSnapshot _refs = new();
    private List<CommitInfo> _commits = new();
    private Dictionary<string, int> _shaIndex = new();
    private RepoState _state = RepoState.Normal;
    private string _refsSignature = "";
    private List<FileItem> _unstaged = new();
    private HashSet<string> _lfsPaths = new();
    private List<FileItem> _staged = new();
    private CommitDetail? _detail;
    private readonly HashSet<string> _collapsed = new() { "tags" };

    private int _detailReq, _diffReq, _changeDiffReq;
    private bool _refreshing, _pendingFull, _pendingStatus;
    private bool _busy;
    private bool _suppressSelection;

    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _fsTimer;
    private bool _fsFull, _fsStatus;
    private readonly Storyboard _spin;

    public RepoView(GitRepo repo, Settings settings)
    {
        Repo = repo;
        AppSettings = settings;
        InitializeComponent();
        ApplyCommitBoxPlacement(settings.CommitBoxBelowDiff);

        RepoNameText.Text = repo.Name;
        RepoNameText.ToolTip = repo.Root;

        WireRepoEvents(repo);
        StatusBar.ContextMenu = new ContextMenu();
        StatusBar.ContextMenuOpening += OnStatusBarMenu;
        FilesPanel.GitIgnoreDoubleClick = TryOpenGitIgnoreOnDoubleClick;
        FilesPanel.GitIgnoreOpen = p => _ = OpenGitIgnoreEditorAsync(p, null);
        FilesPanel.FileShown += p => NavVisit("files", p, replace: true);

        // 戻る / 進む (マウスの戻る・進むボタン、Alt+← / Alt+→、キーボードの戻る・進むキー)。ダイアログは別ウィンドウなので対象外
        AddHandler(PreviewMouseUpEvent, new MouseButtonEventHandler(OnNavMouseUp));
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnNavKeyDown));
        _nav.Visit("history", null);   // 最初は「すべてのコミット」
        // 狭いウィンドウでは、右側の外部ツールのボタンを文字なし (アイコンとツールチップだけ) にして、左の操作のボタンを押し出さない
        SizeChanged += (_, e) => SetExternalToolsCompact(e.NewSize.Width < 1020);

        ChangesDiff.HunkRequested += OnHunkRequested;
        ChangesDiff.LinesRequested += OnLinesRequested;
        WireConflictPanel();
        CommitDiff.ViewModeChanged += OnDiffViewModeChanged;
        ChangesDiff.ViewModeChanged += OnDiffViewModeChanged;
        CommitDiff.SetSideBySide(settings.DiffSideBySide);
        ChangesDiff.SetSideBySide(settings.DiffSideBySide);

        _fsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _fsTimer.Tick += async (_, _) =>
        {
            _fsTimer.Stop();
            bool full = _fsFull, status = _fsStatus;
            _fsFull = _fsStatus = false;
            if (full)
            {
                // 参照が変わっていなければ全体は読み直さない
                // (フェッチのあとは AutoFetchAsync がすでに読み直しているので、監視で 2 回目の全体の読み直しをしない)
                var refs = await Repo.GetRefsAsync();
                if (Signature(refs) != _refsSignature || Repo.GetState() != _state) await RefreshAllAsync();
                else await RefreshStatusAsync();
            }
            else if (status) await RefreshStatusAsync();
        };

        var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(anim, Spinner);
        Storyboard.SetTargetProperty(anim, new PropertyPath("RenderTransform.Angle"));
        _spin = new Storyboard();
        _spin.Children.Add(anim);

        _autoFetchTimer = new DispatcherTimer();
        _autoFetchTimer.Tick += async (_, _) => await AutoFetchAsync();

        ApplyLayout(settings.Layout);
        SetSidebarCollapsed(settings.SidebarCollapsed);
        InitToolIndicators();
        ApplySubmitKey();
        ApplyFilePathMode(settings.FilePathMode);
    }

    // ================================================================== サイドバーの折りたたみ (Ctrl+B)

    private bool _sidebarCollapsed;

    /// <summary>折りたたみの切替が押された (全タブに反映するのは MainWindow)。</summary>
    public event Action<bool>? SidebarToggleRequested;
    /// <summary>アイコン列のクイック起動が押された。</summary>
    public event Action? QuickLaunchRequested;

    public void SetSidebarCollapsed(bool collapsed)
    {
        if (collapsed)
        {
            SaveSidebarWidth();
            SideCol.MinWidth = 44;
            SideCol.Width = new GridLength(44);
            SideSplitCol.Width = new GridLength(0);
            SideSplitter.Visibility = Visibility.Collapsed;
            SidebarPanel.Visibility = Visibility.Collapsed;
            SideRail.Visibility = Visibility.Visible;
        }
        else
        {
            SideCol.MinWidth = 160;
            SideCol.Width = new GridLength(Clamp(AppSettings.SidebarWidth, 160, 600));
            SideSplitCol.Width = new GridLength(5);
            SideSplitter.Visibility = Visibility.Visible;
            SidebarPanel.Visibility = Visibility.Visible;
            SideRail.Visibility = Visibility.Collapsed;
        }
        _sidebarCollapsed = collapsed;
    }

    /// <summary>開いているサイドバーの幅を設定に書き戻す。</summary>
    public void SaveSidebarWidth()
    {
        if (!_sidebarCollapsed && IsVisible && SideCol.ActualWidth >= 160) AppSettings.SidebarWidth = SideCol.ActualWidth;
    }

    private void OnCollapseSidebar(object sender, RoutedEventArgs e) => SidebarToggleRequested?.Invoke(true);
    private void OnExpandSidebar(object sender, RoutedEventArgs e) => SidebarToggleRequested?.Invoke(false);
    private void OnRailQuickLaunch(object sender, RoutedEventArgs e) => QuickLaunchRequested?.Invoke();

    /// <summary>アイコン列のブランチ・リモート等: サイドバーを開いてその項目を展開する。</summary>
    private void OnRailSection(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key }) return;
        _collapsed.Remove(key);
        BuildSidebar();
        SidebarToggleRequested?.Invoke(false);
    }

    /// <summary>タブを閉じたとき: 監視とタイマーを止める。</summary>
    public void Dispose()
    {
        _autoFetchTimer.Stop();
        _fsTimer.Stop();
        _watcher?.Dispose();
        _watcher = null;
        _gitDirWatcher?.Dispose();
        _gitDirWatcher = null;
    }

    // ================================================================== 自動フェッチ

    private readonly DispatcherTimer _autoFetchTimer;
    private bool _autoFetching;

    /// <summary>自動フェッチの間隔を設定 (0 = オフ)。</summary>
    public void SetAutoFetch(int minutes)
    {
        _autoFetchTimer.Stop();
        GitHubPanel.SetAutoRefresh(minutes);   // プルリクエスト / Issue も同じ間隔で自動更新
        if (minutes <= 0 || (App.TestMode && !App.TestAutoFetch)) return;
        _autoFetchTimer.Interval = TimeSpan.FromMinutes(minutes);
        _autoFetchTimer.Start();
    }

    /// <summary>チェックアウト中のブランチの追跡先だけを、資格情報の入力なしでフェッチする。</summary>
    /// <summary>最後にフェッチした時刻 (自動・手動。タブを切り替えたとき、これが自動フェッチの間隔より古ければすぐにフェッチする)。</summary>
    private DateTime _lastAutoFetch = DateTime.MinValue;

    /// <summary>表示中のタブだけを自動フェッチする設定で、このタブが裏にあるか。</summary>
    private bool AutoFetchSuspended => !AppSettings.AutoFetchAllTabs && !IsVisible;

    /// <summary>waitForRefresh = 手元の読み直しの途中なら、終わるまで待ってからフェッチする (タブを切り替えたとき)。</summary>
    private async Task AutoFetchAsync(bool waitForRefresh = false)
    {
        if (waitForRefresh)
            for (int i = 0; i < 100 && (_refreshing || _busy) && !_autoFetching; i++) await Task.Delay(100);
        if (_busy || _refreshing || _autoFetching) return;
        if (AutoFetchSuspended) return;   // 表示されたとき (OnActivatedAsync) に、間隔を過ぎていればフェッチする
        _lastAutoFetch = DateTime.Now;
        var cur = _refs.Current;
        if (cur?.Upstream == null) return;
        var remote = _refs.RemoteNames.Where(rn => cur.Upstream.StartsWith(rn + "/", StringComparison.Ordinal)).OrderByDescending(rn => rn.Length).FirstOrDefault();
        if (remote == null) return;
        var remoteBranch = cur.Upstream[(remote.Length + 1)..];

        _autoFetching = true;
        try
        {
            // ユーザーが見ていないエラー表示は、裏の自動フェッチで消さない
            bool keepStatus = StatusActions.Children.Count > 0;
            if (!keepStatus) SetStatus(L($"自動フェッチ: {cur.Upstream} …"), busy: true);
            SetTool("fetch", ToolPhase.Busy, L($"自動フェッチ: {cur.Upstream} を取得しています…"));
            var r = await Repo.FetchBranchQuietAsync(remote, remoteBranch);
            SetTool("fetch", r.Ok ? ToolPhase.Idle : ToolPhase.Fail, r.Ok ? null : L("自動フェッチに失敗しました — ") + FirstLine(r.Message), autoReset: true);
            var time = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (!keepStatus)
                SetStatus(r.Ok ? L($"✓ 自動フェッチ {cur.Upstream} ({time})")
                               : L($"✗ 自動フェッチに失敗しました ({time}) — {FirstLine(r.Message)}"), busy: false, error: !r.Ok);
            if (!r.Ok) return;
            var refs = await Repo.GetRefsAsync();
            if (Signature(refs) != _refsSignature) await RefreshAllAsync();
            _ = LoadPullBadgesAsync();
        }
        finally
        {
            _autoFetching = false;
        }
    }

    private async Task StartAutoFetchAsync()
    {
        SetAutoFetch(AppSettings.AutoFetchMinutes);
        if (AppSettings.AutoFetchMinutes <= 0 || (App.TestMode && !App.TestAutoFetch)) return;
        await Task.Delay(App.TestMode ? 300 : 3000); // 開いた直後に 1 回
        await AutoFetchAsync();
    }

    public GitRepo Repo { get; }
    public Settings AppSettings { get; }
    private Window? Owner => Window.GetWindow(this);

    public static readonly DependencyProperty GraphWidthProperty =
        DependencyProperty.Register(nameof(GraphWidth), typeof(double), typeof(RepoView), new PropertyMetadata(30.0));

    public double GraphWidth
    {
        get => (double)GetValue(GraphWidthProperty);
        set => SetValue(GraphWidthProperty, value);
    }

    public bool IsChangesView => NavChanges.IsChecked == true;
    public int ChangeCount => _unstaged.Count + _staged.Count;
    public string? CurrentBranch => _refs.CurrentBranch;

    /// <summary>タブ見出しなどの更新通知。</summary>
    public event Action? HeaderChanged;

    // ================================================================== 読み込み

    private Task? _initTask;

    /// <summary>初回だけ読み込む (2 回目以降は同じ Task を返す)。</summary>
    public Task EnsureInitializedAsync() => _initTask ??= InitializeAsync();

    private async Task InitializeAsync()
    {
        await RefreshAllAsync();
        StartWatcher();
        _ = StartAutoFetchAsync();
        await DetectGitHubAsync();
        if (_commits.Count > 0 && CommitList.SelectedIndex < 0)
        {
            var head = _commits.FindIndex(c => c.IsHead);
            SelectCommitIndex(head >= 0 ? head : 0);
        }
    }

    public async Task RefreshAllAsync()
    {
        if (_refreshing) { _pendingFull = true; return; }
        _refreshing = true;
        try
        {
            var refs = await Repo.GetRefsAsync();
            var commits = await Repo.GetLogAsync(MaxCommits, refs);
            int lanes = await Task.Run(() => GraphBuilder.Build(commits));

            _refs = refs;
            _refsSignature = Signature(refs);
            _state = Repo.GetState();

            var selectedSha = (CommitList.SelectedItem as CommitInfo)?.Sha;
            _commits = commits;
            _shaIndex = new Dictionary<string, int>(commits.Count);
            for (int i = 0; i < commits.Count; i++) _shaIndex[commits[i].Sha] = i;
            GraphWidth = GraphCell.LeftPad * 2 + (Math.Min(lanes, 30) - 1) * GraphCell.LaneWidth + 4;

            _suppressSelection = true;
            CommitList.ItemsSource = commits;
            if (selectedSha != null && _shaIndex.TryGetValue(selectedSha, out var idx)) CommitList.SelectedIndex = idx;
            _suppressSelection = false;
            if (CommitList.SelectedIndex < 0 && selectedSha != null) ClearDetail();

            BranchText.Text = (refs.CurrentBranch ?? (refs.HeadSha != null ? L("HEAD (切り離し) ") + refs.HeadSha[..8] : Terms.T(L("(コミットなし)"))))
                + (Repo.IsLinkedWorktree ? L("  ・ ") + Terms.T(L("ワークツリー")) : "");
            BranchText.ToolTip = Repo.IsLinkedWorktree
                ? L($"このフォルダはワークツリーです (メイン: {refs.Worktrees.FirstOrDefault(w => w.IsMain)?.Path})") : null;
            var cur = refs.Current;
            _ = UpdateForkBarAsync();   // いまのブランチが変わったら、同期ボタンの数を比べ直す
            SetBadge(PullBadge, PullCount, cur?.Behind ?? 0);
            SetBadge(PushBadge, PushCount, cur?.Ahead ?? 0);
            CountText.Text = Terms.T(commits.Count >= MaxCommits ? L($"{commits.Count:N0}+ コミット") : L($"{commits.Count:N0} コミット"));

            BuildSidebar();
            ApplyPrBadges();
            UpdateBanner();
            RefreshSearchHits();
            await RefreshStatusCoreAsync();
            HeaderChanged?.Invoke();
        }
        finally
        {
            _refreshing = false;
        }
        if (_pendingFull) { _pendingFull = false; _pendingStatus = false; await RefreshAllAsync(); }
        else if (_pendingStatus) { _pendingStatus = false; await RefreshStatusAsync(); }
    }

    public async Task RefreshStatusAsync()
    {
        if (_refreshing) { _pendingStatus = true; return; }
        _refreshing = true;
        try
        {
            _state = Repo.GetState();
            UpdateBanner();
            await RefreshStatusCoreAsync();
        }
        finally { _refreshing = false; }
        if (_pendingFull) { _pendingFull = false; await RefreshAllAsync(); }
    }

    /// <summary>ウィンドウがアクティブになったとき。外部で参照が変わっていれば全体を再読込。</summary>
    public async Task OnActivatedAsync()
    {
        // 他のタブで切り替えた差分の表示方式に合わせる
        CommitDiff.SetSideBySide(AppSettings.DiffSideBySide);
        ChangesDiff.SetSideBySide(AppSettings.DiffSideBySide);
        // まだ読み込んでいないタブは、ここで初回の読み込み
        if (_initTask == null) { await EnsureInitializedAsync(); return; }
        if (!_initTask.IsCompleted || _refreshing || _busy) return;
        // しばらく見ていなかったタブ (前回のフェッチから自動フェッチの間隔を過ぎた): 手元の読み直しのあとにフェッチする
        // (以前は読み直しと同時に予約していたため、読み直しの途中に順番が来ると何もせずに終わっていた)
        bool fetch = AppSettings.AutoFetchMinutes > 0 && (!App.TestMode || App.TestAutoFetch)
            && DateTime.Now - _lastAutoFetch > TimeSpan.FromMinutes(AppSettings.AutoFetchMinutes);
        if (GitHubPanel.Visibility == Visibility.Visible) _ = GitHubPanel.OnActivatedAsync();
        var refs = await Repo.GetRefsAsync();
        if (Signature(refs) != _refsSignature || Repo.GetState() != _state) await RefreshAllAsync();
        else await RefreshStatusAsync();
        if (fetch) _ = FetchAfterSwitchAsync();
    }

    private int _switchFetchReq;

    /// <summary>
    /// タブを切り替えたときのフェッチ: 少し待って、まだこのタブを見ていればフェッチする
    /// (切り替えた直後の表示を邪魔しない・タブを次々に切り替えている途中のタブではフェッチしない)。
    /// </summary>
    private async Task FetchAfterSwitchAsync()
    {
        var req = ++_switchFetchReq;
        await Task.Delay(App.TestMode ? 300 : 2000);
        if (req != _switchFetchReq || !IsVisible) return;
        await AutoFetchAsync(waitForRefresh: true);
    }

    private static void SetBadge(Border badge, TextBlock text, int count)
    {
        badge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        text.Text = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);
    }

    private static string Signature(RefsSnapshot r) =>
        string.Join("|", r.Locals.Select(b => b.Name + b.Sha + b.Upstream + b.Ahead + b.Behind))
        + "#" + string.Join("|", r.Remotes.Select(b => b.Name + b.Sha))
        + "#" + string.Join("|", r.Tags.Select(b => b.Name + b.Sha))
        + "#" + string.Join("|", r.Stashes.Select(s => s.Sha))
        + "#" + string.Join("|", r.Worktrees.Select(w => w.Path + w.Branch + w.Head + w.IsPrunable))
        + "#" + r.HeadSha + r.CurrentBranch;

    private async Task RefreshStatusCoreAsync()
    {
        var status = await Repo.GetStatusAsync();
        var unstaged = status.Where(e => e.HasUnstaged).Select(e => FileItem.FromStatus(e, staged: false)).ToList();
        var staged = status.Where(e => e.HasStaged).Select(e => FileItem.FromStatus(e, staged: true)).ToList();
        // サブモジュールの中の変更と、親の記録との違い・入れ子のリポジトリの行
        (unstaged, staged) = await ApplySubmodulesAsync(status, unstaged, staged);
        unstaged = FileTree.Sort(unstaged);
        staged = FileTree.Sort(staged);

        bool changed = !SameFiles(unstaged, _unstaged) || !SameFiles(staged, _staged);
        // Git LFS で管理しているファイル (.gitattributes の変更でも変わるので毎回確かめる)
        var lfs = await Repo.GetLfsPathsAsync(unstaged.Concat(staged).Where(f => f.Module == null && f.Special == null).Select(f => f.Path).Distinct());
        if (!lfs.SetEquals(_lfsPaths)) changed = true;
        _lfsPaths = lfs;
        foreach (var f in unstaged.Concat(staged)) f.IsLfs = lfs.Contains(f.Path);
        _unstaged = unstaged;
        _staged = staged;

        UnstagedHeader.Text = Terms.T(L($"未ステージ ({unstaged.Count})"));
        StagedHeader.Text = Terms.T(L($"ステージ済み ({staged.Count})"));
        CommitButton.Content = Terms.T(staged.Count > 0 ? L($"コミット ({staged.Count})") : L("コミット"));
        var total = ChangeCount;
        ChangesCount.Text = total.ToString(CultureInfo.InvariantCulture);
        ChangesCountBadge.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        RailChangesCount.Text = total > 99 ? "99+" : total.ToString(CultureInfo.InvariantCulture);
        RailChangesBadge.Visibility = ChangesCountBadge.Visibility;
        UpdateBanner();
        // 解決中のファイルがもうコンフリクトでない (中止・ほかのツールで解決など): 解決の画面を閉じる
        if (_conflictFile is { } cf && !unstaged.Concat(staged).Any(x => x.IsConflict && x.Path == cf.Path))
        {
            HideConflict();
            _ = ShowSelectedChangeDiffAsync();
        }

        if (changed || UnstagedList.ItemsSource == null) SetChangeLists();
        await ShowSelectedChangeDiffAsync();
        HeaderChanged?.Invoke();
    }

    /// <summary>git のコマンドの開始・終了をステータスバーに出す (サブモジュールのリポジトリも同じ欄に出す)。</summary>
    private void WireRepoEvents(GitRepo repo)
    {
        // UI スレッドならその場で反映 (後から出すエラー表示を上書きしないよう、順序を保つ)
        void OnUi(Action a) { if (Dispatcher.CheckAccess()) a(); else Dispatcher.BeginInvoke(a); }
        repo.CommandStarted += cmd => OnUi(() => { SetStatus(cmd + " …", busy: true); _statusCmd = cmd; _statusDetail = null; });
        repo.CommandFinished += (cmd, r) => OnUi(() =>
        {
            SetStatus(r.Ok ? "✓ " + cmd : "✗ " + cmd + " — " + FirstLine(r.Message), busy: false, error: !r.Ok);
            if (StatusActions.Children.Count > 0) return;   // エラー表示中は上書きしない
            _statusCmd = cmd;
            _statusDetail = r.Message.Trim().Length > 0 ? r.Message.Trim() : null;
        });
    }

    private static bool SameFiles(List<FileItem> a, List<FileItem> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Path != b[i].Path || a[i].Status != b[i].Status || a[i].Note != b[i].Note) return false;
        return true;
    }

    // ================================================================== 監視

    private void StartWatcher()
    {
        try
        {
            _watcher = new FileSystemWatcher(Repo.Root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            _watcher.Changed += OnFsEvent;
            _watcher.Created += OnFsEvent;
            _watcher.Deleted += OnFsEvent;
            _watcher.Renamed += (s, e) => OnFsEvent(s, e);
            _watcher.Error += (_, _) => Dispatcher.BeginInvoke(() => Schedule(full: true));
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            _watcher = null;
        }
        StartGitDirWatcher();
    }

    private FileSystemWatcher? _gitDirWatcher;

    /// <summary>
    /// ワークツリー (git worktree add で作ったフォルダ) では、HEAD・index は .git/worktrees/名前/ に、
    /// ブランチ (refs) はメインのリポジトリの .git にあってフォルダの外なので、そちらも監視する。
    /// </summary>
    private void StartGitDirWatcher()
    {
        if (!Repo.IsLinkedWorktree) return;
        var common = Path.GetDirectoryName(Path.GetDirectoryName(Repo.GitDir.TrimEnd('\\', '/')));   // .git/worktrees/名前 → .git
        if (common == null || !Directory.Exists(common)) return;
        try
        {
            _gitDirWatcher = new FileSystemWatcher(common)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 32 * 1024,
            };
            var mine = Repo.GitDir.TrimEnd('\\', '/');
            void On(FileSystemEventArgs e)
            {
                string sub;
                if (e.FullPath.StartsWith(mine + "\\", StringComparison.OrdinalIgnoreCase)) sub = e.FullPath[(mine.Length + 1)..];
                else if (e.FullPath.Length > common.Length) sub = e.FullPath[(common.Length + 1)..];
                else return;
                var r = ClassifyGitDirChange(sub);
                if (r != null) Dispatcher.BeginInvoke(() => Schedule(r.Value, true));
            }
            _gitDirWatcher.Changed += (_, e) => On(e);
            _gitDirWatcher.Created += (_, e) => On(e);
            _gitDirWatcher.Deleted += (_, e) => On(e);
            _gitDirWatcher.Renamed += (_, e) => On(e);
            _gitDirWatcher.Error += (_, _) => Dispatcher.BeginInvoke(() => Schedule(full: true));
            _gitDirWatcher.EnableRaisingEvents = true;
        }
        catch { _gitDirWatcher = null; }
    }

    /// <summary>.git の中の変更: true = 参照が変わった (全体を更新) / false = index (状態だけ) / null = 関係ない。</summary>
    private static bool? ClassifyGitDirChange(string sub)
    {
        if (sub.StartsWith("refs", StringComparison.OrdinalIgnoreCase) || sub.Equals("HEAD", StringComparison.OrdinalIgnoreCase)
            || sub.Equals("packed-refs", StringComparison.OrdinalIgnoreCase) || sub.StartsWith("MERGE_HEAD", StringComparison.OrdinalIgnoreCase)
            || sub.StartsWith("rebase-", StringComparison.OrdinalIgnoreCase) || sub.StartsWith("CHERRY_PICK_HEAD", StringComparison.OrdinalIgnoreCase)
            // ほかのワークツリーの HEAD (切り替え・追加・削除) → サイドバーの「ワークツリー」を更新
            // (worktrees\名前\HEAD、または worktrees\名前 のフォルダ自体の追加・削除)
            || sub.StartsWith("worktrees", StringComparison.OrdinalIgnoreCase)
               && (sub.EndsWith("\\HEAD", StringComparison.OrdinalIgnoreCase) || sub.Count(c => c == '\\') <= 1))
            return true;
        if (sub.Equals("index", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        var rel = e.FullPath.Length > Repo.Root.Length ? e.FullPath[(Repo.Root.Length + 1)..] : "";
        bool full = false, status = false;
        if (rel.StartsWith(".git\\", StringComparison.OrdinalIgnoreCase) || rel.Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            var sub = rel.Length > 5 ? rel[5..] : "";
            switch (ClassifyGitDirChange(sub))
            {
                case true: full = true; break;
                case false: status = true; break;
                default: return;
            }
        }
        else
        {
            status = true;
        }
        Dispatcher.BeginInvoke(() => Schedule(full, status));
    }

    private void Schedule(bool full, bool status = true)
    {
        if (_busy) return; // 操作完了時にまとめて更新する
        _fsFull |= full;
        _fsStatus |= status;
        _fsTimer.Stop();
        _fsTimer.Start();
    }

    // ================================================================== サイドバー

    private void BuildSidebar()
    {
        var filter = FilterBox.Text.Trim();
        bool filtering = filter.Length > 0;
        bool Match(string s) => !filtering || s.Contains(filter, StringComparison.OrdinalIgnoreCase);

        var roots = new List<SidebarNode>();

        // ブランチ
        var branches = Section(Pick("ブランチ", "Branches"), "branches");
        // ピン留めしたブランチは一番上に (フォルダにはまとめず、名前全体で)
        var pinnedLocals = PinnedLocals();
        int pinAt = 0;
        foreach (var b in pinnedLocals.Where(b => Match(b.Name)))
            branches.Children.Insert(pinAt++, new SidebarNode(b.Name, NodeKind.LocalBranch, 1, "branches/📌/" + b.Name)
                { Branch = b, IsPinned = true, PrNumber = PrForBranch(b)?.Number, PrTitle = PrForBranch(b)?.Title, CheckedOutIn = WorktreeOf(b.Name) });
        var unpinned = new SidebarNode("", NodeKind.Section, 0, "branches");
        foreach (var b in _refs.Locals.Where(b => Match(b.Name) && !pinnedLocals.Contains(b)))
            AddPath(unpinned, b.Name, b.Name, (leaf, depth, key) => new SidebarNode(leaf, NodeKind.LocalBranch, depth, key)
                { Branch = b, PrNumber = PrForBranch(b)?.Number, PrTitle = PrForBranch(b)?.Title, CheckedOutIn = WorktreeOf(b.Name) }, "branches");
        foreach (var c in unpinned.Children) branches.Children.Add(c);
        branches.Count = _refs.Locals.Count;
        roots.Add(branches);

        // リモート
        var remotes = Section(L("リモート"), "remotes");
        foreach (var rn in _refs.RemoteNames)
        {
            var remoteNode = Node(rn, NodeKind.Remote, 1, "remotes/" + rn);
            var pinnedRemotes = PinnedRemotes(rn);
            foreach (var b in _refs.Remotes.Where(b => b.Remote == rn && Match(b.Name) && !pinnedRemotes.Contains(b)))
                AddPath(remoteNode, b.ShortName, b.ShortName,
                    (leaf, depth, key) => new SidebarNode(leaf, NodeKind.RemoteBranch, depth, key)
                        { Branch = b, PrNumber = PrForBranch(b)?.Number, PrTitle = PrForBranch(b)?.Title }, "remotes/" + rn);
            int rPinAt = 0;
            foreach (var b in pinnedRemotes.Where(b => Match(b.Name)))
                remoteNode.Children.Insert(rPinAt++, new SidebarNode(b.ShortName, NodeKind.RemoteBranch, 2, "remotes/" + rn + "/📌/" + b.ShortName)
                    { Branch = b, IsPinned = true, PrNumber = PrForBranch(b)?.Number, PrTitle = PrForBranch(b)?.Title });
            if (!filtering || remoteNode.Children.Count > 0) remotes.Children.Add(remoteNode);
        }
        remotes.Count = _refs.Remotes.Count;
        roots.Add(remotes);

        // タグ
        var tags = Section(Pick("タグ", "Tags"), "tags");
        foreach (var t in _refs.Tags.Where(t => Match(t.Name)))
            tags.Children.Add(Node(t.Name, NodeKind.Tag, 1, "tags/" + t.Name, branch: t));
        tags.Count = _refs.Tags.Count;
        roots.Add(tags);

        // スタッシュ
        var stashes = Section(Pick("スタッシュ", "Stashes"), "stashes");
        foreach (var s in _refs.Stashes.Where(s => Match(s.Message)))
        {
            var n = new SidebarNode(s.Message, NodeKind.Stash, 1, "stashes/" + s.Name) { Stash = s };
            stashes.Children.Add(n);
        }
        stashes.Count = _refs.Stashes.Count;
        roots.Add(stashes);

        // サブモジュール (と入れ子のリポジトリ。あるときだけ)
        if (BuildSubmoduleSection(Match) is { } submodules) roots.Add(submodules);

        // ワークツリー (ほかのワークツリーがあるときだけ)
        if (BuildWorktreeSection(Match) is { } worktrees) roots.Add(worktrees);
        RailWorktrees.Visibility = _refs.Worktrees.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var r in roots) ApplyExpansion(r, filtering);
        SideTree.ItemsSource = roots;
    }

    private SidebarNode Section(string name, string key) => new(Terms.T(name), NodeKind.Section, 0, key) { TipText = Terms.Tip(name) };

    private SidebarNode Node(string name, NodeKind kind, int depth, string key, BranchInfo? branch = null) =>
        new(name, kind, depth, key) { Branch = branch };

    /// <summary>feature/login のような名前をフォルダ階層にして追加する。</summary>
    private void AddPath(SidebarNode parent, string path, string fullName, Func<string, int, string, SidebarNode> leafFactory, string keyPrefix)
    {
        var parts = path.Split('/');
        var cur = parent;
        var key = keyPrefix;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            key += "/" + parts[i];
            var folder = cur.Children.FirstOrDefault(c => c.Kind == NodeKind.Folder && c.Name == parts[i]);
            if (folder == null)
            {
                folder = new SidebarNode(parts[i], NodeKind.Folder, cur.Depth + 1, key);
                // フォルダはリーフより前に
                int insertAt = cur.Children.TakeWhile(c => c.Kind == NodeKind.Folder).Count();
                cur.Children.Insert(insertAt, folder);
            }
            cur = folder;
        }
        cur.Children.Add(leafFactory(parts[^1], cur.Depth + 1, keyPrefix + "/" + fullName));
    }

    private void ApplyExpansion(SidebarNode n, bool filtering)
    {
        n.IsExpanded = filtering || !_collapsed.Contains(n.Key);
        n.ExpansionCallback = node =>
        {
            if (FilterBox.Text.Length > 0) return;
            if (node.IsExpanded) _collapsed.Remove(node.Key);
            else _collapsed.Add(node.Key);
        };
        foreach (var c in n.Children) ApplyExpansion(c, filtering);
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        FilterClear.Visibility = FilterBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        BuildSidebar();
    }

    private void OnFilterClear(object sender, RoutedEventArgs e)
    {
        FilterBox.Text = "";
        FilterBox.Focus();
    }

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && FilterBox.Text.Length > 0) { e.Handled = true; FilterBox.Text = ""; }
    }

    private void OnTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is not SidebarNode n) return;
        if (n.Stash is { IsBackup: true, BaseSha: { } baseSha })
        {
            // 「Edamichi 退避」は変更ではなくブランチの状態の記録なので、記録したコミットを表示する
            JumpTo(baseSha);
            return;
        }
        if (n.Stash != null)
        {
            NavHistory.IsChecked = true;
            _suppressSelection = true;
            CommitList.SelectedIndex = -1;
            _suppressSelection = false;
            _ = LoadDetailAsync(n.Stash.Sha);
            return;
        }
        if (n.Sha != null) JumpTo(n.Sha);
    }

    private void OnTreeRightDown(object sender, MouseButtonEventArgs e)
    {
        // 右クリックでも選択する
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item != null) { item.IsSelected = true; item.Focus(); }
    }

    private async void OnTreeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SideTree.SelectedItem is not SidebarNode n) return;
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext != n) return;
        e.Handled = true;
        switch (n.Kind)
        {
            case NodeKind.LocalBranch when !n.IsCurrent:
                await CheckoutWithConfirmAsync(n.Branch!.Name, n.Branch!.Name);
                break;
            case NodeKind.Worktree when !n.Worktree!.IsCurrent:
                OpenWorktree(n.Worktree!);
                break;
            case NodeKind.Submodule when n.Submodule!.HasRepo:
                OpenSubmoduleTab(n.Submodule!.Path);
                break;
            case NodeKind.RemoteBranch:
                await CheckoutRemoteAsync(n.Branch!);
                break;
            case NodeKind.Stash when !n.Stash!.IsBackup:
                await ApplyStashAsync(n.Stash!, pop: false);
                break;
        }
    }

    // ---- ツリーの展開 / 折りたたみ (右クリック)

    private static void SetExpandedRecursive(SidebarNode n, bool expanded)
    {
        if (n.Children.Count > 0) n.IsExpanded = expanded;
        foreach (var c in n.Children) SetExpandedRecursive(c, expanded);
    }

    private void AddTreeExpandItems(ContextMenu menu, SidebarNode? n)
    {
        if (n != null && n.Children.Count > 0)
        {
            Add(menu, n.IsExpanded ? L("折りたたむ") : L("展開する"), () => n.IsExpanded = !n.IsExpanded);
            Add(menu, L("この下をすべて展開"), () => SetExpandedRecursive(n, true));
            Add(menu, L("この下をすべて折りたたむ"), () => SetExpandedRecursive(n, false));
            menu.Items.Add(new Separator());
        }
        var roots = SideTree.ItemsSource as IEnumerable<SidebarNode> ?? Array.Empty<SidebarNode>();
        Add(menu, L("ツリーをすべて展開"), () => { foreach (var r in roots) SetExpandedRecursive(r, true); });
        Add(menu, L("ツリーをすべて折りたたむ"), () => { foreach (var r in roots) SetExpandedRecursive(r, false); });
    }

    private void OnTreeContextMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = SideTree.ContextMenu!;
        menu.Items.Clear();
        if (SideTree.SelectedItem is not SidebarNode n) { e.Handled = true; return; }
        FillTreeMenu(menu, n);
    }

    /// <summary>テスト用: サイドバーのブランチ (ローカル、なければリモート) の右クリックメニュー。</summary>
    public ContextMenu? BuildBranchMenuForTest(string name)
    {
        SidebarNode? found = null;
        void Walk(IEnumerable<SidebarNode> ns)
        {
            foreach (var x in ns)
            {
                if (found == null && x.Kind is NodeKind.LocalBranch or NodeKind.RemoteBranch && x.Branch?.Name == name) found = x;
                Walk(x.Children);
            }
        }
        Walk(SideTree.ItemsSource as IEnumerable<SidebarNode> ?? Array.Empty<SidebarNode>());
        if (found == null) return null;
        var menu = new ContextMenu();
        FillTreeMenu(menu, found);
        return menu;
    }

    private void FillTreeMenu(ContextMenu menu, SidebarNode n)
    {
        var cur = _refs.CurrentBranch;
        switch (n.Kind)
        {
            case NodeKind.LocalBranch:
            {
                var b = n.Branch!;
                // ピン留めはよく使うので一番上に
                Add(menu, IsPinned(b) ? L("ピン留めを外す") : L("上部にピン留め"), () => TogglePin(b));
                menu.Items.Add(new Separator());
                if (WorktreeOf(b.Name) is { } wt)
                    Add(menu, L($"ワークツリー {wt.Name} を開く (ここでチェックアウト中)"), () => OpenWorktree(wt));
                else
                {
                    Add(menu, L("チェックアウト"), () => CheckoutWithConfirmAsync(b.Name, b.Name), !b.IsCurrent);
                    Add(menu, L("新しいワークツリーでチェックアウト…"), () => AddWorktreeAsync(b.Name, null), !b.IsCurrent);
                }
                menu.Items.Add(new Separator());
                Add(menu, L($"'{b.Name}' を '{cur}' にマージ…"), () => MergeAsync(b.Name), !b.IsCurrent && cur != null);
                Add(menu, L($"'{cur}' を '{b.Name}' にリベース…"), () => RebaseAsync(b.Name), !b.IsCurrent && cur != null);
                menu.Items.Add(new Separator());
                if (b.IsCurrent && b.Upstream != null)
                    Add(menu, L($"分岐を解決… (↑{b.Ahead} ↓{b.Behind})"), ResolveDivergenceAsync, b.Ahead > 0 && b.Behind > 0);
                Add(menu, L("プッシュ…"), () => PushAsync(b.Name));
                if (_github != null && PrForBranch(b) is { } ownPr)
                    Add(menu, L($"プルリクエスト {ownPr.NumberText} を開く"), () => OpenPullRequestAsync(ownPr.Number));
                else if (_github != null) Add(menu, L("このブランチでプルリクエストを作成…"), () => CreatePullRequestAsync(b.Name));
                AddSyncForkItem(menu, ForkBranchOf(b.Upstream));
                Add(menu, L("ここから新しいブランチ…"), () => NewBranchAsync(b.Sha, b.Name));
                Add(menu, L("名前を変更…"), () => RenameBranchAsync(b));
                Add(menu, L("削除…"), () => DeleteBranchAsync(b), !b.IsCurrent);
                menu.Items.Add(new Separator());
                Add(menu, L("ブランチ名をコピー"), () => Copy(b.Name));
                break;
            }
            case NodeKind.RemoteBranch:
            {
                var b = n.Branch!;
                // ピン留めはよく使うので一番上に
                Add(menu, IsPinned(b) ? L("ピン留めを外す") : L("上部にピン留め"), () => TogglePin(b));
                menu.Items.Add(new Separator());
                Add(menu, L("チェックアウト (ローカルブランチを作成)"), () => CheckoutRemoteAsync(b));
                menu.Items.Add(new Separator());
                Add(menu, L($"'{b.Name}' を '{cur}' にマージ…"), () => MergeAsync(b.Name), cur != null);
                Add(menu, L($"'{cur}' を '{b.Name}' にリベース…"), () => RebaseAsync(b.Name), cur != null);
                menu.Items.Add(new Separator());
                Add(menu, L("ここから新しいブランチ…"), () => NewBranchAsync(b.Sha, b.ShortName));
                AddSyncForkItem(menu, ForkBranchOf(b.Name));
                Add(menu, L("リモートから削除…"), () => DeleteRemoteBranchAsync(b));
                menu.Items.Add(new Separator());
                Add(menu, L("ブランチ名をコピー"), () => Copy(b.Name));
                break;
            }
            case NodeKind.Tag:
            {
                var t = n.Branch!;
                Add(menu, L("このタグをチェックアウト…"), () => CheckoutDetachedAsync(t.Name));
                Add(menu, L("リモートへプッシュ"), () => RunOp(L("タグをプッシュ"), () => Repo.PushTagAsync(DefaultRemote(), t.Name)), _refs.RemoteNames.Count > 0);
                Add(menu, L("削除…"), () => DeleteTagAsync(t.Name));
                menu.Items.Add(new Separator());
                Add(menu, L("タグ名をコピー"), () => Copy(t.Name));
                break;
            }
            case NodeKind.Stash when n.Stash!.IsBackup:
            {
                var s = n.Stash!;
                Add(menu, L($"この状態にブランチを戻す… ({_refs.CurrentBranch ?? "HEAD"})"), () => UndoToBackupAsync(s.Sha), s.BaseSha != null);
                Add(menu, L("記録したコミットを表示"), () => { if (s.BaseSha != null) JumpTo(s.BaseSha); }, s.BaseSha != null);
                menu.Items.Add(new Separator());
                Add(menu, L("削除…"), () => DropStashAsync(s));
                break;
            }
            case NodeKind.Stash:
            {
                var s = n.Stash!;
                Add(menu, L("適用"), () => ApplyStashAsync(s, pop: false));
                Add(menu, L("適用して削除 (ポップ)"), () => ApplyStashAsync(s, pop: true));
                Add(menu, L("削除…"), () => DropStashAsync(s));
                break;
            }
            case NodeKind.Worktree:
                AddWorktreeMenu(menu, n);
                break;
            case NodeKind.Submodule:
                AddSubmoduleNodeMenu(menu, n.Submodule!);
                break;
            case NodeKind.Remote:
                Add(menu, L("フェッチ"), () => RunOp(L("フェッチ"), () => Repo.ExecAsync("fetch", "--prune", n.Name)));
                if (n.Name == _github?.RemoteName) AddSyncForkItem(menu, _ghRepoInfo?.DefaultBranch);
                Add(menu, L("編集 (URL・名前)…"), async () =>
                {
                    var r = (await Repo.RemoteUrlsAsync()).FirstOrDefault(x => x.Name == n.Name);
                    if (r.Name != null) await EditRemoteAsync(Owner!, r.Name, r.FetchUrl, r.PushUrl);
                });
                Add(menu, L("GitHub から選び直す…"), () => SetupRemoteAsync(n.Name));
                Add(menu, L("削除…"), () => RemoveRemoteAsync(Owner!, n.Name));
                Add(menu, L("リモートの管理…"), ManageRemotesAsync);
                menu.Items.Add(new Separator());
                AddTreeExpandItems(menu, n);
                break;
            default:
                // セクション (ブランチ / リモート / タグ / スタッシュ) やフォルダ: 展開 / 折りたたみ
                if (n.Kind == NodeKind.Section && n.Key == "worktrees")
                {
                    AddWorktreeMenu(menu, n);
                    break;
                }
                if (n.Kind == NodeKind.Section && n.Key == "branches" && n.Name.Length > 0)
                {
                    // ワークツリーがメインだけのときは「ワークツリー」の見出しを出さないので、追加はここから
                    Add(menu, L("ワークツリーを追加…"), () => AddWorktreeAsync(null, null));
                    menu.Items.Add(new Separator());
                }
                if (n.Kind == NodeKind.Section && n.Key == "remotes")
                {
                    Add(menu, L("リモートを追加 (GitHub に作成 / 既存を選ぶ / URL)…"), () => SetupRemoteAsync());
                    Add(menu, L("リモートの管理 (URL の変更・名前の変更・削除)…"), ManageRemotesAsync);
                    menu.Items.Add(new Separator());
                }
                AddTreeExpandItems(menu, n);
                break;
        }
    }

    // ================================================================== レイアウト (A: 上下分割 / B: 3カラム)

    private HistoryLayout? _layout;
    private bool _applyingLayout;

    /// <summary>ツールバーの切替が押された (全タブに反映するのは MainWindow)。</summary>
    public event Action<HistoryLayout>? LayoutChangeRequested;

    /// <summary>ファイル名の表示方法を変えたい (全タブに反映するのは MainWindow)。</summary>
    public event Action<string>? FilePathModeRequested;


    public HistoryLayout Layout => _layout ?? HistoryLayout.Stacked;

    public void ApplyLayout(HistoryLayout layout)
    {
        if (_layout == layout) return;
        SaveLayoutSizes();
        _layout = layout;
        _applyingLayout = true;
        try
        {
            var s = AppSettings;
            var outer = HistoryPanel;
            var inner = DetailGrid;
            outer.RowDefinitions.Clear();
            outer.ColumnDefinitions.Clear();
            inner.RowDefinitions.Clear();
            inner.ColumnDefinitions.Clear();
            foreach (var e in new UIElement[] { ListArea, OuterSplit, DetailGrid, DetailInfo, InnerSplit, CommitDiff })
            {
                Grid.SetRow(e, 0);
                Grid.SetColumn(e, 0);
            }

            if (layout == HistoryLayout.Stacked)
            {
                // 一覧 / ─ / [情報+ファイル | 差分]
                outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
                outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
                outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Clamp(s.StackedDetailHeight, 120, 2000)), MinHeight = 120 });
                Grid.SetRow(OuterSplit, 1);
                Grid.SetRow(DetailGrid, 2);
                OuterSplit.Style = (Style)FindResource("HSplit");

                inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Clamp(s.StackedInfoWidth, 220, 2000)), MinWidth = 220 });
                inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
                inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });
                Grid.SetColumn(InnerSplit, 1);
                Grid.SetColumn(CommitDiff, 2);
                InnerSplit.Style = (Style)FindResource("VSplit");
            }
            else
            {
                // 一覧 | [情報+ファイル / ─ / 差分]
                outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 320 });
                outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
                outer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Clamp(s.ColumnsDetailWidth, 320, 3000)), MinWidth = 320 });
                Grid.SetColumn(OuterSplit, 1);
                Grid.SetColumn(DetailGrid, 2);
                OuterSplit.Style = (Style)FindResource("VSplit");

                inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Clamp(s.ColumnsInfoHeight, 140, 2000)), MinHeight = 140 });
                inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
                inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
                Grid.SetRow(InnerSplit, 1);
                Grid.SetRow(CommitDiff, 2);
                InnerSplit.Style = (Style)FindResource("HSplit");
            }

            // 3カラムでは一覧が狭くなるので SHA 列を外し、作者・日時を詰める
            var gv = (GridView)CommitList.View;
            bool columns = layout == HistoryLayout.Columns;
            if (columns) gv.Columns.Remove(ShaColumn);
            else if (!gv.Columns.Contains(ShaColumn)) gv.Columns.Add(ShaColumn);
            AuthorColumn.Width = columns ? 112 : 140;
            DateColumn.Width = columns ? 112 : 122;
            FitMessageColumn();

            LayoutStackedBtn.IsChecked = !columns;
            LayoutColumnsBtn.IsChecked = columns;
        }
        finally
        {
            _applyingLayout = false;
        }
    }

    /// <summary>現在のスプリッター位置を設定に書き戻す (表示中のタブのみ実寸が取れる)。</summary>
    public void SaveLayoutSizes()
    {
        if (_layout == null || !IsVisible) return;
        var s = AppSettings;
        if (_layout == HistoryLayout.Stacked)
        {
            if (HistoryPanel.RowDefinitions.Count == 3 && HistoryPanel.RowDefinitions[2].ActualHeight > 0)
                s.StackedDetailHeight = HistoryPanel.RowDefinitions[2].ActualHeight;
            if (DetailGrid.ColumnDefinitions.Count == 3 && DetailGrid.ColumnDefinitions[0].ActualWidth > 0)
                s.StackedInfoWidth = DetailGrid.ColumnDefinitions[0].ActualWidth;
        }
        else
        {
            if (HistoryPanel.ColumnDefinitions.Count == 3 && HistoryPanel.ColumnDefinitions[2].ActualWidth > 0)
                s.ColumnsDetailWidth = HistoryPanel.ColumnDefinitions[2].ActualWidth;
            if (DetailGrid.RowDefinitions.Count == 3 && DetailGrid.RowDefinitions[0].ActualHeight > 0)
                s.ColumnsInfoHeight = DetailGrid.RowDefinitions[0].ActualHeight;
        }
    }

    private static double Clamp(double v, double min, double max) => double.IsNaN(v) ? min : Math.Clamp(v, min, max);

    private void OnLayoutToggle(object sender, RoutedEventArgs e)
    {
        if (_applyingLayout) return;
        LayoutChangeRequested?.Invoke(sender == LayoutColumnsBtn ? HistoryLayout.Columns : HistoryLayout.Stacked);
    }

    private void OnCommitListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitMessageColumn();
    }

    /// <summary>メッセージ列を一覧の残り幅いっぱいに広げる。</summary>
    private void FitMessageColumn()
    {
        if (CommitList.ActualWidth <= 0 || CommitList.View is not GridView gv) return;
        double others = gv.Columns.Where(c => c != MessageColumn).Sum(c => double.IsNaN(c.Width) ? c.ActualWidth : c.Width);
        MessageColumn.Width = Math.Max(240, CommitList.ActualWidth - others - 16);
    }

    // ================================================================== クイック起動 (Ctrl+P) の項目

    /// <summary>このリポジトリで実行できるコマンド・ブランチ・コミットなど。</summary>
    public IEnumerable<QuickItem> GetQuickItems()
    {
        QuickItem Cmd(string title, string keywords, string glyph, Func<Task> run, string shortcut = "") => new()
        {
            Group = L("コマンド"), Title = Terms.T(title), Keywords = title + " " + keywords, Glyph = glyph,
            Shortcut = shortcut, IsCommand = true, Run = run,
        };

        yield return Cmd(L("フェッチ"), "fetch", "", FetchAsync, "Ctrl+Shift+F");
        yield return Cmd(L("プル…"), "pull", "", PullAsync, "Ctrl+Shift+L");
        yield return Cmd(L("プッシュ…"), "push", "", () => PushAsync(null), "Ctrl+Shift+P");
        yield return Cmd(L("コミット (メッセージを入力)"), "commit", "", () => { FocusCommitMessage(); return Task.CompletedTask; });
        yield return Cmd(L("スタッシュ…"), "stash save", "", StashAsync, "Ctrl+Shift+S");
        yield return Cmd(L("最新のスタッシュを適用…"), "stash pop apply", "", PopLatestStashAsync);
        yield return Cmd(L("ブランチを作成…"), "branch create new", "", NewBranchFromSelectionAsync, "Ctrl+Shift+B");
        yield return Cmd(L("マージ…"), "merge", "", MergeWithDialogAsync);
        yield return Cmd(L("ワークツリーを追加…"), "worktree add new folder", "\uE8C8", () => AddWorktreeAsync(null, null));
        yield return Cmd(L("リモートの管理… (URL の変更・名前の変更・削除)"), "remote url origin settings change rename remove", "", ManageRemotesAsync);
        if (_github != null)
        {
            yield return Cmd(L("プルリクエストを作成…"), "pull request pr create github", "\uE8AB", () => CreatePullRequestAsync(null));
            yield return Cmd(L("Issue を作成…"), "issue create github", "\uE946", CreateIssueAsync);
            yield return Cmd(L("プルリクエスト一覧"), "pull requests pr list github", "\uE8AB", () => { ShowPullRequests(); return Task.CompletedTask; }, "Ctrl+3");
            yield return Cmd(L("Issue 一覧"), "issues list github", "\uE946", () => { ShowIssues(); return Task.CompletedTask; }, "Ctrl+4");
            if (IsGitHubFork)
                yield return Cmd(L("フォークを同期… (フォーク元の更新を取り込む)"), "sync fork upstream parent github update", "\uE895", () => SyncForkAsync(null));
        }
        yield return Cmd(L("分岐を解決… (fast-forward できないとき)"), "diverge diverged rewrite force fast-forward reset", "\uE8AB", ResolveDivergenceAsync);
        yield return Cmd(L("ローカル変更を表示"), "changes local status", "", () => { ShowChanges(); return Task.CompletedTask; }, "Ctrl+1");
        yield return Cmd(L("すべてのコミットを表示"), "history log commits", "", () => { ShowHistory(); return Task.CompletedTask; }, "Ctrl+2");
        yield return Cmd(L("ファイルを表示 (フォルダのツリー)"), "files browse tree explorer file browser", "", () => { ShowFiles(); return Task.CompletedTask; }, "Ctrl+5");
        yield return Cmd(L("コミットを検索"), "search find", "", () => { FocusSearch(); return Task.CompletedTask; }, "Ctrl+F");
        yield return Cmd(L("更新"), "refresh reload", "", RefreshEverythingAsync, "F5");
        yield return Cmd(AppSettings.DiffSideBySide ? L("差分を統合表示にする") : L("差分を左右表示にする"), "diff side by side unified", "",
            () => { OnDiffViewModeChanged(!AppSettings.DiffSideBySide); return Task.CompletedTask; });
        yield return Cmd(L("エクスプローラーで開く"), "explorer folder", "", () => { OnExplorer(this, new RoutedEventArgs()); return Task.CompletedTask; });
        yield return Cmd(L("ターミナルを開く"), "terminal console shell", "", () => { OnTerminal(this, new RoutedEventArgs()); return Task.CompletedTask; });
        yield return Cmd(L("リポジトリのページをブラウザで開く"), "browser web github remote url page", "\uE774", OpenRemoteWebAsync);
        if (CommitAccountUser is { } cu)
            yield return Cmd(L($"コミットの名前とメールを変更 ({cu})"), "commit author name email identity", "\uE77B", () => EditIdentityAsync(cu));

        foreach (var w in _refs.Worktrees.Where(w => !w.IsCurrent && !w.IsPrunable))
            yield return new QuickItem
            {
                Group = L("ワークツリー"), Title = w.Name, Glyph = "\uE8C8",
                Desc = (w.Branch ?? L("切り離し")) + L(" ・ タブで開く"), Keywords = w.Path + " worktree",
                Run = () => { OpenWorktree(w); return Task.CompletedTask; },
            };

        var cur = _refs.CurrentBranch;
        var pinFirst = PinnedLocals();
        foreach (var b in pinFirst.Concat(_refs.Locals.Where(x => !pinFirst.Contains(x))))
        {
            yield return new QuickItem
            {
                Group = L("ブランチ"), Title = b.Name, BranchIcon = true,
                Desc = (pinFirst.Contains(b) ? "📌 " : "") + Terms.T(b.IsCurrent ? L("現在のブランチ") : L("チェックアウト")),
                Run = b.IsCurrent ? () => { JumpTo(b.Sha); return Task.CompletedTask; }
                                  : WorktreeOf(b.Name) is { } bw ? () => { OpenWorktree(bw); return Task.CompletedTask; }
                                  : () => CheckoutWithConfirmAsync(b.Name, b.Name),
            };
        }
        foreach (var b in _refs.Remotes)
        {
            var local = _refs.Locals.FirstOrDefault(l => l.Upstream == b.Name);
            yield return new QuickItem
            {
                Group = L("リモートブランチ"), Title = b.Name, Glyph = "",
                Desc = Terms.T(local != null ? L($"'{local.Name}' をチェックアウト") : L("追跡ブランチを作ってチェックアウト")),
                Run = () => CheckoutRemoteAsync(b),
            };
        }
        if (cur != null)
        {
            foreach (var name in _refs.Locals.Where(b => !b.IsCurrent).Select(b => b.Name).Concat(_refs.Remotes.Select(b => b.Name)))
            {
                yield return new QuickItem { Group = L("操作"), Title = Terms.T(L($"{name} を {cur} にマージ…")), Glyph = "", Run = () => MergeAsync(name) };
                yield return new QuickItem { Group = L("操作"), Title = Terms.T(L($"{cur} を {name} にリベース…")), Glyph = "", Run = () => RebaseAsync(name) };
            }
        }
        foreach (var s in _refs.Stashes)
            yield return new QuickItem { Group = L("操作"), Title = Terms.T(L($"スタッシュを適用: {s.Message}")), Glyph = "", Keywords = "stash", Run = () => ApplyStashAsync(s, pop: false) };
        foreach (var t in _refs.Tags)
            yield return new QuickItem { Group = L("タグ"), Title = t.Name, Glyph = "", Desc = Terms.T(L("このタグのコミットへ移動")), Run = () => { JumpTo(t.Sha); return Task.CompletedTask; } };
        foreach (var c in _commits)
            yield return new QuickItem
            {
                Group = L("コミット"), Title = c.Subject, Glyph = "", Desc = L($"{c.ShortSha} ・ {c.Author}"), Keywords = c.Sha,
                Run = () => { JumpTo(c.Sha); return Task.CompletedTask; },
            };
    }

    private void FocusCommitMessage()
    {
        ShowChanges();
        Dispatcher.BeginInvoke(() => CommitSummary.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    // ================================================================== 履歴

    /// <summary>全コミットの中の index のコミットを選ぶ。絞り込みの結果に入っていなければ、絞り込みを解除する。</summary>
    private void SelectCommitIndex(int index)
    {
        if (index < 0 || index >= _commits.Count) return;
        var c = _commits[index];
        if (!ReferenceEquals(CommitList.ItemsSource, _commits) && !VisibleCommits.Contains(c)) SearchBox.Text = "";
        CommitList.SelectedItem = c;
        CommitList.ScrollIntoView(c);
    }

    /// <summary>ブランチの先頭のコミットへ (手元 → リモートの順に探す。どちらにもなければ fallbackSha)。</summary>
    public void JumpToBranch(string name, string? fallbackSha = null)
    {
        var remote = DefaultRemote();
        var sha = _refs.Locals.FirstOrDefault(l => l.Name == name)?.Sha
                  ?? _refs.Remotes.FirstOrDefault(r => r.Name == $"{remote}/{name}")?.Sha
                  ?? _refs.Remotes.FirstOrDefault(r => r.ShortName == name)?.Sha
                  ?? fallbackSha;
        if (sha == null) { ShowNotice(L($"ブランチ {name} は手元にもリモートにも見つかりません (削除されたか、まだフェッチしていません)"), new()); return; }
        JumpTo(sha);
    }

    public void JumpTo(string sha)
    {
        _navJump = true;
        NavHistory.IsChecked = true;
        if (_shaIndex.TryGetValue(sha, out var idx)) SelectCommitIndex(idx);
        else _ = LoadDetailAsync(sha);
    }

    private void OnCommitSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (CommitList.SelectedItem is CommitInfo c) _ = LoadDetailAsync(c.Sha);
    }

    private void ClearDetail()
    {
        _detail = null;
        DetailPanel.Visibility = Visibility.Collapsed;
        CommitFiles.ItemsSource = null;
        DetailFilesHeader.Text = L("変更されたファイル");
        CommitDiff.Clear(L("コミットを選択してください"));
    }

    private async Task LoadDetailAsync(string sha)
    {
        var req = ++_detailReq;
        var d = await Repo.GetCommitDetailAsync(sha);
        if (req != _detailReq) return;
        if (d == null) { ClearDetail(); return; }
        _detail = d;
        if (IsHistoryView) NavVisit("history", d.Sha, replace: !_navJump);
        _navJump = false;

        var lines = d.Message.Split('\n');
        DetailSubject.Text = lines[0].Trim();
        var body = string.Join("\n", lines.Skip(1)).Trim();
        DetailBody.Text = body;
        DetailBody.Visibility = body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DetailSha.Text = d.Sha;
        DetailAuthorName.Content = d.Author;
        DetailAuthorName.Tag = d.Author;
        DetailAuthorEmail.Text = $"<{d.AuthorEmail}>";
        DetailEmailToggle.Visibility = d.AuthorEmail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowDetailEmail(false);   // メールアドレスは既定で隠す
        DetailCommitter.Text = d.Committer != d.Author ? L($"(コミッター: {d.Committer})") : "";
        DetailCommitter.Visibility = d.Committer != d.Author ? Visibility.Visible : Visibility.Collapsed;
        UpdateDetailDate();
        DetailParents.ItemsSource = d.Parents;
        DetailPanel.Visibility = Visibility.Visible;
        DetailScroll.ScrollToTop();

        DetailFilesHeader.Text = d.Parents.Length > 1
            ? L($"変更されたファイル ({d.Files.Count}) — 第1親との差分")
            : L($"変更されたファイル ({d.Files.Count})");
        SetCommitFiles(d.Files, keepSelection: false);
        if (d.Files.Count == 0) CommitDiff.Clear(L("変更されたファイルはありません"));
    }

    private async void OnCommitFileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCommitFileSelection) return;
        if (_detail == null || CommitFiles.SelectedItem is not FileItem f)
        {
            if (CommitFiles.SelectedItem is FolderRow r) CommitDiff.Clear(L($"{r.Path}/ ({r.Files.Count} ファイル)"));
            return;
        }
        var req = ++_diffReq;
        var detail = _detail;
        var bytes = await Repo.GetCommitFileDiffAsync(detail.Sha, detail.Parents.FirstOrDefault(), f);
        if (req != _diffReq) return;
        // プレビューはそのコミットの時点のファイル (削除されたファイルは削除前)
        var rev = f.Status == 'D' ? detail.Parents.FirstOrDefault() : detail.Sha;
        CommitDiff.SetPreviewSource(rev != null ? f.Path : null, async p => (await Repo.ReadFileAsync(rev, p, 32 * 1024 * 1024))?.Bytes);
        var parent = detail.Parents.FirstOrDefault();
        CommitDiff.SetExternalDiff(ExternalEditors.Find(AppSettings.DiffEditor)?.Name,
            ExternalDiffFor(f.OrigPath ?? f.Path, parent, f.Path, detail.Sha, parent != null && f.Status != 'A', f.Status != 'D'));
        CommitDiff.Show(f, bytes, DiffMode.ReadOnly);
    }

    /// <summary>詳細の日時: クリックで相対 (3 日前) / 絶対 (2026/11/22 10:00:00) を切替。選択は保存する。</summary>
    private void OnDetailDateClick(object sender, MouseButtonEventArgs e)
    {
        AppSettings.DetailRelativeDate = !AppSettings.DetailRelativeDate;
        AppSettings.Save();
        UpdateDetailDate();
    }

    private void UpdateDetailDate()
    {
        if (_detail == null) return;
        var abs = _detail.AuthorDate.LocalDateTime.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        var rel = RelativeTime.Format(_detail.AuthorDate);
        bool relative = AppSettings.DetailRelativeDate;
        DetailDate.Text = relative ? rel : abs;
        DetailDate.ToolTip = (relative ? abs : rel) + L("\nクリックで相対表示 / 絶対表示を切り替え");
    }

    private void OnParentClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sha }) JumpTo(sha);
    }

    private async void OnCommitDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject) == null) return;
        if (CommitList.SelectedItem is not CommitInfo c) return;
        // そのコミットのブランチに切り替える (ローカルの変更で切り替えられなければ確認する)
        await CheckoutCommitBranchAsync(c);
    }

    private void OnCommitContextMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = CommitList.ContextMenu!;
        menu.Items.Clear();
        if (CommitList.SelectedItem is not CommitInfo c ||
            FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject) == null)
        {
            e.Handled = true;
            return;
        }
        var cur = _refs.CurrentBranch;
        var locals = c.Refs.Where(r => r.Kind == RefKind.LocalBranch).ToList();
        var remotes = c.Refs.Where(r => r.Kind == RefKind.RemoteBranch).ToList();

        foreach (var l in locals.Where(l => !l.IsCurrent))
            Add(menu, L($"'{l.Name}' をチェックアウト"), () => CheckoutWithConfirmAsync(l.Name, l.Name));
        foreach (var r in remotes)
        {
            var b = _refs.Remotes.FirstOrDefault(x => x.Name == r.Name);
            if (b != null) Add(menu, L($"'{r.Name}' をチェックアウト"), () => CheckoutRemoteAsync(b));
        }
        Add(menu, L("このコミットをチェックアウト (切り離し)…"), () => CheckoutDetachedAsync(c.Sha));
        menu.Items.Add(new Separator());
        Add(menu, L("ここから新しいブランチ…"), () => NewBranchAsync(c.Sha, null), null, "Ctrl+Shift+B");
        Add(menu, L("ここから新しいワークツリー (新しいブランチ)…"), () => AddWorktreeAsync(null, c.Sha));
        Add(menu, L("タグを作成…"), () => NewTagAsync(c.Sha));
        Add(menu, L("この時点のファイルを表示"), () => ShowFilesAtAsync(c));
        menu.Items.Add(new Separator());

        var target = locals.FirstOrDefault(l => !l.IsCurrent)?.Name ?? remotes.FirstOrDefault()?.Name ?? c.Sha;
        var targetLabel = target == c.Sha ? c.ShortSha : target;
        bool notHead = !c.IsHead;
        Add(menu, L($"'{targetLabel}' を '{cur}' にマージ…"), () => MergeAsync(target), notHead && cur != null);
        Add(menu, L($"'{cur}' を '{targetLabel}' にリベース…"), () => RebaseAsync(target), notHead && cur != null);
        Add(menu, L("チェリーピック"), () => CherryPickAsync(c), notHead);
        Add(menu, L("このコミットを取り消す… (リバート / リセットを比べて選ぶ)"), () => UndoCommitAsync(c, preferRevert: false));
        Add(menu, L("リバート (打ち消しコミットを作成)…"), () => UndoCommitAsync(c, preferRevert: true));
        var reset = new MenuItem { Header = Terms.T(L($"'{cur ?? "HEAD"}' をここまでリセット")), ToolTip = Terms.Tip(L("リセット")) };
        Add(reset, L("soft — 変更をステージに残す"), () => ResetAsync(c, "soft"));
        Add(reset, L("mixed — 変更を作業ツリーに残す"), () => ResetAsync(c, "mixed"));
        Add(reset, L("hard — 変更をすべて破棄"), () => ResetAsync(c, "hard"));
        menu.Items.Add(reset);
        menu.Items.Add(new Separator());
        Add(menu, L("SHA をコピー"), () => Copy(c.Sha));
        Add(menu, L("メッセージをコピー"), () => Copy(c.Subject));
    }

    private void OnCommitFileContextMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = CommitFiles.ContextMenu!;
        menu.Items.Clear();
        if (CommitFiles.SelectedItem is not FileItem f) { e.Handled = true; return; }
        Add(menu, L("パスをコピー"), () => Copy(f.Path));
        var detail = _detail;
        if (detail != null)
        {
            var gh = new MenuItem
            {
                Header = L("GitHub の URL をコピー"),
                IsEnabled = _github != null,
                ToolTip = _github != null
                    ? L("このコミット時点のファイルを GitHub で開く URL (例: …/blob/<SHA>/<パス>) をコピーします") + (f.Status == 'D' ? L("\n(削除されたファイルなので、1 つ前のコミットの内容を指します)") : "")
                    : L("origin が GitHub のリポジトリのときに使えます"),
            };
            ToolTipService.SetShowOnDisabled(gh, true);
            gh.Click += async (_, _) => await CopyGitHubFileUrlAsync(detail, f, open: false);
            menu.Items.Add(gh);
            if (_github != null) Add(menu, L("GitHub で開く"), () => CopyGitHubFileUrlAsync(detail, f, open: true));
        }
        Add(menu, L("エクスプローラーで表示"), () => RevealInExplorer(f.Path), File.Exists(FullPath(f.Path)));
        if (File.Exists(FullPath(f.Path))) EditorMenu.Add(menu, Repo.Root, FullPath(f.Path), ShowEditorError);
    }

    private void ShowEditorError(Exception ex) => MessageDialog.Show(Owner, L("エディタを起動できませんでした"), ex.Message);

    /// <summary>
    /// 設定した外部のエディタ (VS Code など) で差分を表示する処理。設定していなければ null。
    /// leftRev / rightRev: "" = インデックス、null = 作業フォルダのファイル (右側だけ。エディタでそのまま編集できる)、それ以外はコミット。
    /// ない側 (追加・削除されたファイル) は空のファイルと比べる。
    /// </summary>
    private Func<Task>? ExternalDiffFor(string leftPath, string? leftRev, string rightPath, string? rightRev, bool leftExists, bool rightExists)
    {
        if (ExternalEditors.Find(AppSettings.DiffEditor) is not { } ed) return null;
        return async () =>
        {
            async Task<string> Side(string path, string? rev, bool exists, string label)
            {
                if (exists && rev == null) return FullPath(path);
                var bytes = exists ? (await Repo.ReadFileAsync(rev, path, 64 * 1024 * 1024))?.Bytes ?? Array.Empty<byte>() : Array.Empty<byte>();
                return ExternalEditors.WriteTemp(label, path, bytes);
            }
            string Label(string? rev) => rev == null ? "working" : rev == "" ? "index" : rev.Length > 8 ? rev[..8] : rev;
            try
            {
                var left = await Side(leftPath, leftRev, leftExists, "a_" + Label(leftRev));
                var right = await Side(rightPath, rightRev, rightExists, "b_" + Label(rightRev));
                ed.Diff(left, right);
            }
            catch (Exception ex) { ShowEditorError(ex); }
        };
    }

    /// <summary>コミット時点のファイルの GitHub URL (削除されたファイルは親コミットの内容)。</summary>
    public static string GitHubFileUrl(GitHubRepoRef repo, string sha, string path) =>
        $"{repo.WebUrl}/blob/{sha}/{string.Join("/", path.Split('/').Select(Uri.EscapeDataString))}";

    private async Task CopyGitHubFileUrlAsync(CommitDetail detail, FileItem f, bool open)
    {
        if (_github == null) return;
        var sha = f.Status == 'D' && detail.Parents.Length > 0 ? detail.Parents[0] : detail.Sha;
        var url = GitHubFileUrl(_github.Repo, sha, f.Status == 'D' ? f.OrigPath ?? f.Path : f.Path);
        if (open) GitHubView.OpenUrl(url);
        else Copy(url);
        // まだプッシュしていないコミットは GitHub に存在しない
        bool pushed = await Repo.IsOnRemoteAsync(sha);
        if (!pushed)
            ShowNotice(L("このコミットはまだプッシュされていないため、GitHub では表示できません (プッシュ後に開けます)") + (open ? "" : L("。URL はコピーしました")), new());
        else if (!open)
            ShowNotice(L("✓ GitHub の URL をコピーしました: ") + url, new());
    }

    // ---- 検索 (プルリクエスト / Issue の検索欄と同じ: 入力すると一覧を絞り込み、空にすると元の一覧に戻る)
    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchClear.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshSearchHits();
    }

    private void OnSearchClear(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    /// <summary>グラフの表示 (絞り込み中はコミットが飛び飛びになるので隠す)。</summary>
    public static readonly DependencyProperty GraphVisibilityProperty =
        DependencyProperty.Register(nameof(GraphVisibility), typeof(Visibility), typeof(RepoView), new PropertyMetadata(Visibility.Visible));

    public Visibility GraphVisibility
    {
        get => (Visibility)GetValue(GraphVisibilityProperty);
        set => SetValue(GraphVisibilityProperty, value);
    }

    private static bool MatchesSearch(CommitInfo c, string q) =>
        c.Subject.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        c.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        c.Sha.StartsWith(q, StringComparison.OrdinalIgnoreCase) ||
        c.Refs.Any(r => r.Name.Contains(q, StringComparison.OrdinalIgnoreCase));

    /// <summary>表示中のコミット (絞り込み中はその結果)。</summary>
    private IList<CommitInfo> VisibleCommits => CommitList.ItemsSource as IList<CommitInfo> ?? _commits;

    private void RefreshSearchHits()
    {
        var q = SearchBox.Text.Trim();
        var selected = CommitList.SelectedItem as CommitInfo;
        _suppressSelection = true;
        try
        {
            if (q.Length == 0)
            {
                SearchInfo.Text = "";
                GraphVisibility = Visibility.Visible;
                if (!ReferenceEquals(CommitList.ItemsSource, _commits)) CommitList.ItemsSource = _commits;
            }
            else
            {
                var hits = _commits.Where(c => MatchesSearch(c, q)).ToList();
                GraphVisibility = Visibility.Collapsed;
                CommitList.ItemsSource = hits;
                SearchInfo.Text = hits.Count == 0 ? L("見つかりません") : L($"{hits.Count:N0} 件");
            }
            if (selected != null && VisibleCommits.Contains(selected)) CommitList.SelectedItem = selected;
        }
        finally { _suppressSelection = false; }
        if (selected != null && CommitList.SelectedItem is CommitInfo s && s == selected) CommitList.ScrollIntoView(s);
        else if (q.Length > 0 && VisibleCommits.Count > 0) SelectVisibleIndex(0);   // 選択が絞り込みから外れたら先頭の結果を表示
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (SearchBox.Text.Length > 0) SearchBox.Text = "";
            else CommitList.Focus();
            return;
        }
        if (e.Key is Key.Enter or Key.Down)
        {
            // 絞り込んだ一覧の次 / 前のコミットへ (Shift+Enter で前へ)
            e.Handled = true;
            var list = VisibleCommits;
            if (list.Count == 0) return;
            bool back = e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            int cur = CommitList.SelectedIndex;
            int next = cur < 0 ? 0 : back ? (cur - 1 + list.Count) % list.Count : (cur + 1) % list.Count;
            SelectVisibleIndex(next);
            if (SearchBox.Text.Trim().Length > 0) SearchInfo.Text = L($"{next + 1} / {list.Count:N0} 件");
        }
    }

    private void SelectVisibleIndex(int index)
    {
        var list = VisibleCommits;
        if (index < 0 || index >= list.Count) return;
        CommitList.SelectedIndex = index;
        CommitList.ScrollIntoView(list[index]);
    }

    // ---- コミット詳細の作者 (名前で絞り込み / メールアドレスの表示)
    private void OnDetailAuthorClick(object sender, RoutedEventArgs e)
    {
        if (DetailAuthorName.Tag is not string author || author.Length == 0) return;
        SearchBox.Text = author;
        SearchBox.CaretIndex = author.Length;
    }

    private void OnDetailEmailToggle(object sender, RoutedEventArgs e) =>
        ShowDetailEmail(DetailAuthorEmail.Visibility != Visibility.Visible);

    private void ShowDetailEmail(bool show)
    {
        DetailAuthorEmail.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailEmailToggleText.Text = show ? L("隠す") : "<…>";
        DetailEmailToggle.ToolTip = show ? L("メールアドレスを隠す") : L("メールアドレスを表示");
    }

    public void SetSearchForTest(string q) { ShowHistory(); SearchBox.Text = q; }

    public void FocusSearch()
    {
        NavHistory.IsChecked = true;
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    // ================================================================== ローカル変更

    private void OnNavChanged(object sender, RoutedEventArgs e)
    {
        if (HistoryPanel == null || ChangesPanel == null || GitHubPanel == null || NavPulls == null) return;
        bool changes = NavChanges.IsChecked == true;
        bool pulls = NavPulls.IsChecked == true, issues = NavIssues.IsChecked == true;
        bool files = NavFiles?.IsChecked == true;
        HistoryPanel.Visibility = !changes && !pulls && !issues && !files ? Visibility.Visible : Visibility.Collapsed;
        ChangesPanel.Visibility = changes ? Visibility.Visible : Visibility.Collapsed;
        GitHubPanel.Visibility = pulls || issues ? Visibility.Visible : Visibility.Collapsed;
        if (FilesPanel != null) FilesPanel.Visibility = files ? Visibility.Visible : Visibility.Collapsed;
        var view = CurrentNavView();
        NavVisit(view, view switch
        {
            "history" => _detail?.Sha,
            "files" => FilesPanel?.SelectedPath,
            "pulls" or "issues" => GitHubPanel.CurrentItem is { } gi && gi.IsPull == pulls ? gi.Number.ToString(CultureInfo.InvariantCulture) : null,
            _ => null,
        });
        if (pulls || issues)
        {
            _ = GitHubPanel.ShowKindAsync(pulls);
            return;
        }
        if (files)
        {
            _ = RefreshFilesAsync();
            return;
        }
        if (changes)
        {
            if (UnstagedList.SelectedItems.Count == 0 && StagedList.SelectedItems.Count == 0)
            {
                if (_unstaged.Count > 0) SelectFirstFile(UnstagedList);
                else if (_staged.Count > 0) SelectFirstFile(StagedList);
            }
            if (MergeMessageFile() is { } msg && CommitSummary.Text.Length == 0) FillMessage(msg, stripComments: true);
        }
    }

    public bool IsHistoryView => HistoryPanel.Visibility == Visibility.Visible;

    // ================================================================== 戻る / 進む

    /// <summary>この画面 (リポジトリのタブ) で見た場所の履歴。画面の切り替え・コミット・ファイル・プルリクエスト / Issue を記録する。</summary>
    private readonly ViewNavHistory _nav = new();
    private bool _navApplying, _navJump;

    private string CurrentNavView() =>
        NavChanges.IsChecked == true ? "changes" : NavPulls.IsChecked == true ? "pulls" : NavIssues.IsChecked == true ? "issues"
        : NavFiles.IsChecked == true ? "files" : "history";

    private void NavVisit(string view, string? key, bool replace = false)
    {
        if (!_navApplying) _nav.Visit(view, key, replace);
    }

    /// <summary>プルリクエスト / Issue を開いた (GitHubView から)。別の項目なら履歴に足す。</summary>
    public void NavVisitGitHub(int number, bool isPull) => NavVisit(isPull ? "pulls" : "issues", number.ToString(CultureInfo.InvariantCulture));

    /// <summary>履歴で戻る (delta = -1) / 進む (+1)。</summary>
    public async Task GoNavAsync(int delta)
    {
        if (_navApplying || _nav.Move(delta) is not { } e) return;
        _navApplying = true;
        try
        {
            switch (e.View)
            {
                case "changes": NavChanges.IsChecked = true; break;
                case "files":
                    NavFiles.IsChecked = true;
                    if (e.Key != null) { await RefreshFilesAsync(); FilesPanel.Select(e.Key); }
                    break;
                case "pulls" or "issues" when _github != null:
                    bool pull = e.View == "pulls";
                    if (int.TryParse(e.Key, out var n)) await OpenGitHubItemAsync(n, pull);
                    else if (pull) NavPulls.IsChecked = true;
                    else NavIssues.IsChecked = true;
                    break;
                default:
                    NavHistory.IsChecked = true;
                    if (e.Key != null)
                    {
                        if (_shaIndex.TryGetValue(e.Key, out var idx)) SelectCommitIndex(idx);
                        else await LoadDetailAsync(e.Key);
                    }
                    break;
            }
        }
        finally { _navApplying = false; }
    }

    private void OnNavMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
        e.Handled = true;
        _ = GoNavAsync(e.ChangedButton == MouseButton.XButton1 ? -1 : 1);
    }

    private void OnNavKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        int delta = key switch
        {
            Key.BrowserBack => -1,
            Key.BrowserForward => 1,
            Key.Left when Keyboard.Modifiers == ModifierKeys.Alt => -1,
            Key.Right when Keyboard.Modifiers == ModifierKeys.Alt => 1,
            _ => 0,
        };
        if (delta == 0) return;
        e.Handled = true;
        _ = GoNavAsync(delta);
    }

    private bool? _toolsCompact;

    private void SetExternalToolsCompact(bool compact)
    {
        if (_toolsCompact == compact) return;
        _toolsCompact = compact;
        foreach (var b in ExternalTools.Children.OfType<Button>())
            if (b.Content is StackPanel { Children.Count: > 1 } sp && sp.Children[^1] is TextBlock label)
            {
                label.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                if (compact) b.MinWidth = 30; else b.ClearValue(MinWidthProperty);
            }
    }

    /// <summary>テスト用: 履歴の今の位置 ("view:key")。</summary>
    public string NavStateForTest => _nav.Current is { } c ? $"{c.View}:{c.Key}" : "";
    public void ShowChanges() => NavChanges.IsChecked = true;
    public void ShowHistory() => NavHistory.IsChecked = true;
    public void ShowFiles() => NavFiles.IsChecked = true;
    public bool IsFilesView => FilesPanel.Visibility == Visibility.Visible;

    /// <summary>ファイルブラウザを読み込み直す (作業フォルダを表示中なら、いまの変更の印も付け直す)。</summary>
    public Task RefreshFilesAsync()
    {
        if (FilesPanel.HasRepo && FilesPanel.Rev != null) return FilesPanel.ShowAsync(Repo, FilesPanel.Rev, _filesRevLabel);
        var status = new Dictionary<string, string>();
        foreach (var f in _unstaged.Concat(_staged))
            status[f.Path] = f.Untracked ? "?" : f.Status == 'A' ? "A" : "M";
        return FilesPanel.ShowAsync(Repo, null, null, status);
    }

    private string _filesRevLabel = "";

    /// <summary>コミットの時点のファイルをファイルブラウザで見る。</summary>
    private async Task ShowFilesAtAsync(CommitInfo c)
    {
        _filesRevLabel = c.ShortSha;
        await FilesPanel.ShowAsync(Repo, c.Sha, c.ShortSha);
        NavFiles.IsChecked = true;
    }

    /// <summary>テスト用: ファイルブラウザを開いてファイルを選ぶ。</summary>
    public async Task ShowFilesForTestAsync(string? path)
    {
        ShowFiles();
        await RefreshFilesAsync();
        if (path != null) FilesPanel.Select(path);
    }

    public string? SelectFileTextForTest(int fromRow, int fromOffset, int toRow, int toOffset) =>
        FilesPanel.SelectTextForTest(fromRow, fromOffset, toRow, toOffset);

    private async void OnChangeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        // 片方を選んだらもう片方の選択を外す
        _suppressSelection = true;
        if (sender == UnstagedList && UnstagedList.SelectedItems.Count > 0) StagedList.UnselectAll();
        if (sender == StagedList && StagedList.SelectedItems.Count > 0) UnstagedList.UnselectAll();
        _suppressSelection = false;
        await ShowSelectedChangeDiffAsync();
    }

    private async Task ShowSelectedChangeDiffAsync()
    {
        var list = UnstagedList.SelectedItems.Count > 0 ? UnstagedList : StagedList;
        var req = ++_changeDiffReq;
        if (list.SelectedItems.Count != 1 || list.SelectedItem is not FileItem f)
        {
            // コンフリクトのファイルが選ばれていない (中止して変更がなくなったときなど): 解決の画面を閉じる
            HideConflict();
            var n = FileTree.Expand(list.SelectedItems).Count;
            ChangesDiff.Clear(n > 1 || list.SelectedItem is FolderRow ? L($"{n} 個のファイルを選択中")
                : ChangeCount == 0 ? L("変更はありません") : null);
            return;
        }
        if (f.IsConflict)
        {
            ShowConflict(f);
            return;
        }
        HideConflict();
        if (f.IsPointer || f.IsNested)
        {
            // サブモジュールの記録・入れ子のリポジトリ: 差分の代わりに説明 (コミットの違い・選べる操作)
            var text = await SubmoduleRowTextAsync(f);
            if (req == _changeDiffReq) ChangesDiff.Clear(text);
            return;
        }
        // サブモジュールの中のファイルは、サブモジュールのリポジトリで差分を取る (ハンク・行の操作もそちらへ)
        var (repo, df) = await RepoForAsync(f);
        var bytes = await repo.GetWorkingDiffAsync(df);
        if (req != _changeDiffReq) return;
        _diffRepo = repo;
        // プレビューは作業フォルダのファイル (削除したファイルはなし)
        ChangesDiff.SetPreviewSource(f.Status == 'D' ? null : df.Path, async p => (await repo.ReadFileAsync(null, p, 32 * 1024 * 1024))?.Bytes);
        // 外部のエディタでの差分: ステージ済みは HEAD ↔ インデックス、未ステージはインデックス ↔ 作業フォルダ
        bool isNew = f.Untracked || f.Status == 'A';
        if (f.Module != null) ChangesDiff.SetExternalDiff(null, null);
        else ChangesDiff.SetExternalDiff(ExternalEditors.Find(AppSettings.DiffEditor)?.Name, f.Staged
            ? ExternalDiffFor(f.OrigPath ?? f.Path, "HEAD", f.Path, "", !isNew, f.Status != 'D')
            : ExternalDiffFor(f.Path, f.Untracked ? null : "", f.Path, null, !f.Untracked, f.Status != 'D'));
        ChangesDiff.Show(f, bytes, f.Staged ? DiffMode.Staged : DiffMode.Unstaged);
    }

    // ================================================================== コンフリクトの解決

    private FileItem? _conflictFile;

    /// <summary>コンフリクトの解決の画面を閉じて、差分の表示に戻す。</summary>
    private void HideConflict()
    {
        _conflictFile = null;
        ConflictPanel.Visibility = Visibility.Collapsed;
        ChangesDiff.Visibility = Visibility.Visible;
    }

    private void ShowConflict(FileItem f)
    {
        _conflictFile = f;
        ChangesDiff.Visibility = Visibility.Collapsed;
        ConflictPanel.Visibility = Visibility.Visible;
        ConflictPanel.Show(f, ConflictFile.Load(FullPath(f.Path)), ConflictSidesForState());
    }

    /// <summary>いまの操作 (マージ / リベース等) で「自分」「相手」が何を指すか。</summary>
    private ConflictSides ConflictSidesForState()
    {
        var cur = _refs.CurrentBranch ?? "HEAD";
        var incoming = Repo.GetIncomingName();
        return _state switch
        {
            RepoState.Merging => new(L($"現在のブランチ ({cur})"), L($"マージするブランチ ({incoming ?? "MERGE_HEAD"})"), null),
            RepoState.Rebasing => new(L("リベース先 (付け替え先の最新の内容)"), L($"あなたのコミット ({incoming ?? L("リベース中のブランチ")})"),
                L("※ リベース中は git の ours / theirs が入れ替わります。ここでは「自分」= 付け替え先、「相手」= いま付け替えている自分のコミットです。")),
            RepoState.CherryPicking => new(L($"現在のブランチ ({cur})"), L("取り込むコミット (チェリーピック)"), null),
            RepoState.Reverting => new(L($"現在のブランチ ({cur})"), L("打ち消すための変更 (リバート)"), null),
            _ => new(L("作業ツリーの内容"), L("取り込んだ変更 (スタッシュなど)"), null),
        };
    }

    private void WireConflictPanel()
    {
        ConflictPanel.BlockResolved += async (index, choice) =>
        {
            if (_conflictFile == null) return;
            var path = FullPath(_conflictFile.Path);
            try
            {
                var cf = ConflictFile.Load(path);
                if (cf == null) return;
                cf.Save(path, cf.Resolve(index, choice));
            }
            catch (Exception ex)
            {
                ShowError(L("コンフリクトの解決"), ex.Message, ex.ToString(), new());
                return;
            }
            ShowConflict(_conflictFile);
            await Task.CompletedTask;
        };
        ConflictPanel.WholeFileRequested += async ours =>
        {
            if (_conflictFile == null) return;
            var p = _conflictFile.Path;
            await RunOp(L("コンフリクトの解決"), () => Repo.TakeSideAsync(p, ours), full: false);
            AfterConflictResolved();
        };
        ConflictPanel.KeepFileRequested += async () =>
        {
            if (_conflictFile == null) return;
            var p = _conflictFile.Path;
            await RunOp(L("コンフリクトの解決"), () => Repo.KeepFileAsync(p), full: false);
            AfterConflictResolved();
        };
        ConflictPanel.DeleteFileRequested += async () =>
        {
            if (_conflictFile == null) return;
            var p = _conflictFile.Path;
            if (!PromptDialog.Confirm(Owner, L("ファイルを削除"), L($"{p} を削除してコンフリクトを解決します。"), L("削除する"), danger: true)) return;
            await RunOp(L("コンフリクトの解決"), () => Repo.RemoveFileAsync(p), full: false);
            AfterConflictResolved();
        };
        ConflictPanel.MarkResolvedRequested += async remaining =>
        {
            if (_conflictFile == null) return;
            if (remaining > 0 && !PromptDialog.Confirm(Owner, L("解決済みにする"),
                    L($"まだ {remaining} か所にコンフリクトの印 (<<<<<<< など) が残っています。\nこのままステージすると、印がファイルに残ったままコミットされます。続けますか？"), L("このままステージ"), danger: true))
                return;
            var (repo, cf) = await RepoForAsync(_conflictFile);
            await RunOp(L("コンフリクトの解決"), () => repo.StageAsync(new[] { cf.Path }), full: false);
            AfterConflictResolved();
        };
        ConflictPanel.OpenEditorRequested += () =>
        {
            if (_conflictFile != null) OpenFile(_conflictFile.Path);
        };
    }

    /// <summary>1 ファイル解決したら次のコンフリクトへ。なくなれば完了の案内。</summary>
    private void AfterConflictResolved()
    {
        var next = _unstaged.FirstOrDefault(f => f.IsConflict);
        if (next != null)
        {
            UnstagedList.SelectedItem = next;
            UnstagedList.ScrollIntoView(next);
        }
        else
        {
            ConflictPanel.Visibility = Visibility.Collapsed;
            ChangesDiff.Visibility = Visibility.Visible;
            if (_state != RepoState.Normal)
                SetStatus(_state == RepoState.Merging ? L("すべてのコンフリクトを解決しました。「マージをコミット」で完了します")
                                                      : L("すべてのコンフリクトを解決しました。「続行」で次へ進みます"), busy: false);
        }
    }

    /// <summary>ローカル変更を開いて最初のコンフリクトを選ぶ。</summary>
    public void OpenFirstConflict()
    {
        ShowChanges();
        var first = _unstaged.FirstOrDefault(f => f.IsConflict);
        if (first == null) return;
        StagedList.UnselectAll();
        UnstagedList.SelectedItem = first;
        UnstagedList.ScrollIntoView(first);
    }

    private void OnShowConflicts(object sender, RoutedEventArgs e) => OpenFirstConflict();

    // フォルダの行を選んでいるときは、その中のすべてのファイル
    private List<FileItem> SelectedUnstaged() => FileTree.Expand(UnstagedList.SelectedItems);
    private List<FileItem> SelectedStaged() => FileTree.Expand(StagedList.SelectedItems);

    private async Task StageAsync(List<FileItem> files)
    {
        if (files.Count == 0) return;
        // 入れ子のリポジトリはそのままステージできない (壊れたサブモジュールになる): 登録の確認を出す
        if (files.All(f => f.IsNested)) { await RegisterSubmoduleAsync(files[0].Path.TrimEnd('/')); return; }
        files = files.Where(f => !f.IsNested).ToList();
        var own = files.Where(f => f.Module == null).ToList();
        var inner = files.Where(f => f.Module != null).ToList();
        var plan = own.Count > 0 ? await PlanStageAsync(own) : new StagePlan(new(), false);
        if (plan == null) return;
        if (plan.Paths.Count == 0 && inner.Count == 0) { await RefreshStatusAsync(); return; }
        await RunOp(L("ステージ"), async () =>
        {
            if (plan.Paths.Count > 0) await Repo.StageAsync(plan.Paths);
            await ForModulesAsync(inner, (r, fs) => r.StageAsync(fs.Select(f => f.Path)));
        }, full: false);
    }

    private static IEnumerable<string> PathsWithOrig(IEnumerable<FileItem> files) =>
        files.SelectMany(f => f.OrigPath != null ? new[] { f.Path, f.OrigPath } : new[] { f.Path });

    private async Task UnstageAsync(List<FileItem> files)
    {
        files = files.Where(f => !f.IsNested).ToList();
        if (files.Count == 0) return;
        var own = files.Where(f => f.Module == null).ToList();
        await RunOp(L("ステージ解除"), async () =>
        {
            if (own.Count > 0) await Repo.UnstageAsync(PathsWithOrig(own));
            await ForModulesAsync(files, (r, fs) => r.UnstageAsync(PathsWithOrig(fs)));
        }, full: false);
    }

    private async void OnUnstagedDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { } item) return;
        if (item.DataContext is FileItem f && TryOpenGitIgnoreOnDoubleClick(f.Path)) return;
        await StageAsync(SelectedUnstaged());
    }

    private async void OnStagedDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is not { } item) return;
        if (item.DataContext is FileItem f && TryOpenGitIgnoreOnDoubleClick(f.Path)) return;
        await UnstageAsync(SelectedStaged());
    }

    private async void OnUnstagedKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right && HandleFolderKey(UnstagedList, e)) { e.Handled = true; return; }
        if (e.Key is Key.Enter or Key.Space) { e.Handled = true; await StageAsync(SelectedUnstaged()); }
        else if (e.Key == Key.Delete) { e.Handled = true; await DiscardAsync(SelectedUnstaged()); }
    }

    private async void OnStagedKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right && HandleFolderKey(StagedList, e)) { e.Handled = true; return; }
        if (e.Key is Key.Enter or Key.Space or Key.Back) { e.Handled = true; await UnstageAsync(SelectedStaged()); }
    }

    private async void OnStageAll(object sender, RoutedEventArgs e)
    {
        if (_unstaged.Count > 0) await StageAllCheckedAsync();
    }

    /// <summary>すべてステージ (大きなファイルを確かめてから)。キャンセル・失敗なら false。</summary>
    /// <summary>
    /// すべてステージ (大きなファイルを確かめてから)。キャンセル・失敗なら false。
    /// 入れ子のリポジトリは含めない。サブモジュールの中の変更は、サブモジュールのリポジトリでステージする。
    /// </summary>
    private async Task<bool> StageAllCheckedAsync()
    {
        var own = _unstaged.Where(f => f.Module == null && !f.IsNested).ToList();
        var modules = _unstaged.Where(f => f.Module != null).Select(f => f.Module!).Distinct().ToList();
        var plan = own.Count > 0 ? await PlanStageAsync(own) : new StagePlan(new(), false);
        if (plan == null) return false;
        async Task StageModulesAsync()
        {
            foreach (var m in modules)
                if (await InnerRepoAsync(m) is { } r) await r.StageAllAsync();
        }
        if (!plan.Changed && own.Count > 0)
            return await RunOp(L("すべてステージ"), async () => { await Repo.StageAllAsync(); await StageModulesAsync(); }, full: false);
        if (plan.Paths.Count == 0 && modules.Count == 0) { await RefreshStatusAsync(); return true; }
        return await RunOp(L("すべてステージ"), async () =>
        {
            if (plan.Paths.Count > 0) await Repo.StageAsync(plan.Paths);
            await StageModulesAsync();
        }, full: false);
    }

    private async void OnUnstageAll(object sender, RoutedEventArgs e)
    {
        if (_staged.Count == 0) return;
        bool own = _staged.Any(f => f.Module == null);
        var modules = _staged.Where(f => f.Module != null).Select(f => f.Module!).Distinct().ToList();
        await RunOp(L("すべてのステージを解除"), async () =>
        {
            if (own) await Repo.UnstageAllAsync();
            foreach (var m in modules)
                if (await InnerRepoAsync(m) is { } r) await r.UnstageAllAsync();
        }, full: false);
    }

    private void OnChangeContextMenu(object sender, ContextMenuEventArgs e)
    {
        var lb = (ListBox)sender;
        var menu = lb.ContextMenu!;
        menu.Items.Clear();
        var files = FileTree.Expand(lb.SelectedItems);
        if (files.Count == 0) { e.Handled = true; return; }
        // 入れ子のリポジトリ: 登録 / .gitignore / タブで開く
        if (files.Count == 1 && files[0].IsNested) { BuildNestedMenu(menu, files[0].Path.TrimEnd('/')); return; }
        files = files.Where(f => !f.IsNested).ToList();
        bool staged = lb == StagedList;
        if (staged)
        {
            Add(menu, L("ステージを解除"), () => UnstageAsync(files));
        }
        else
        {
            Add(menu, L("ステージ"), () => StageAsync(files));
            Add(menu, L("変更を破棄…"), () => DiscardAsync(files), files.Any(f => !f.IsPointer));
        }
        // .gitignore は親のリポジトリのもの (サブモジュールの中のファイルには使わない)
        if (!files.Any(f => f.Module != null || f.IsPointer)) AddIgnoreMenu(menu, lb);
        AddSubmoduleMenuItems(menu, files);
        menu.Items.Add(new Separator());
        var f0 = files[0];
        if (files.Count == 1 && IsGitIgnoreFile(f0.Path))
            Add(menu, L(".gitignore のエディタで開く"), () => OpenGitIgnoreEditorAsync(f0.Path, null));
        Add(menu, L("ファイルを開く"), () => OpenFile(f0.Path), File.Exists(FullPath(f0.Path)));
        if (File.Exists(FullPath(f0.Path))) EditorMenu.Add(menu, Repo.Root, FullPath(f0.Path), ShowEditorError);
        Add(menu, L("エクスプローラーで表示"), () => RevealInExplorer(f0.Path));
        Add(menu, L("パスをコピー"), () => Copy(string.Join(Environment.NewLine, files.Select(f => f.Path))));
    }

    private async Task DiscardAsync(List<FileItem> files)
    {
        // サブモジュールの記録・入れ子のリポジトリは破棄の対象にしない (中のコミットや中身を消さない)
        files = files.Where(f => !f.IsPointer && !f.IsNested).ToList();
        if (files.Count == 0) return;
        var names = string.Join("\n", files.Take(8).Select(f => L("・") + f.Path)) + (files.Count > 8 ? L($"\n… ほか {files.Count - 8} 件") : "");
        var hasNew = files.Any(f => f.Untracked);
        var msg = L($"次のファイルの変更を破棄します。この操作は元に戻せません。\n\n{names}")
                  + (hasNew ? L("\n\n※ 未追跡 (新規) ファイルは削除されます。") : "");
        if (!PromptDialog.Confirm(Owner, L("変更を破棄"), msg, L("破棄する"), danger: true)) return;
        var own = files.Where(f => f.Module == null).ToList();
        await RunOp(L("変更を破棄"), async () =>
        {
            if (own.Count > 0) await Repo.DiscardAsync(own);
            await ForModulesAsync(files, (r, fs) => r.DiscardAsync(fs));
        }, full: false);
    }

    private async void OnHunkRequested(FileDiff diff, int hunk, HunkAction action)
    {
        if (action == HunkAction.Discard &&
            !PromptDialog.Confirm(Owner, L("ハンクを破棄"), L("このハンクの変更を作業ツリーから破棄します。元に戻せません。"), L("破棄する"), danger: true))
            return;
        var patch = diff.BuildHunkPatch(hunk);
        var label = action switch { HunkAction.Stage => L("ハンクをステージ"), HunkAction.Unstage => L("ハンクのステージを解除"), _ => L("ハンクを破棄") };
        var repo = _diffRepo ?? Repo;
        await RunOp(label, () => repo.ApplyPatchAsync(patch, cached: action != HunkAction.Discard, reverse: action != HunkAction.Stage), full: false);
    }

    /// <summary>選択行だけをステージ / ステージ解除 / 破棄する。</summary>
    private async void OnLinesRequested(FileDiff diff, IReadOnlyList<DiffLine> lines, HunkAction action)
    {
        if (action == HunkAction.Discard &&
            !PromptDialog.Confirm(Owner, L("選択行を破棄"), L($"選択した {lines.Count} 行の変更を作業ツリーから取り消します。元に戻せません。"), L("破棄する"), danger: true))
            return;
        var patch = diff.BuildLinesPatch(lines, reverse: action != HunkAction.Stage);
        if (patch == null) return;
        var label = action switch { HunkAction.Stage => L("選択行をステージ"), HunkAction.Unstage => L("選択行のステージを解除"), _ => L("選択行を破棄") };
        var repo = _diffRepo ?? Repo;
        await RunOp(label, () => repo.ApplyPatchAsync(patch, cached: action != HunkAction.Discard, reverse: action != HunkAction.Stage, recount: true), full: false);
    }

    /// <summary>差分の 統合 / 左右 はアプリ全体で共通 (保存し、もう一方の差分にも反映)。</summary>
    private void OnDiffViewModeChanged(bool sideBySide)
    {
        AppSettings.DiffSideBySide = sideBySide;
        AppSettings.Save();
        CommitDiff.SetSideBySide(sideBySide);
        ChangesDiff.SetSideBySide(sideBySide);
    }

    // ---- コミット
    private async void OnAmendChecked(object sender, RoutedEventArgs e)
    {
        if (CommitSummary.Text.Length > 0 || _refs.HeadSha == null) return;
        FillMessage(await Repo.GetCommitMessageAsync("HEAD"));
    }

    /// <param name="stripComments">git が用意したメッセージ (MERGE_MSG) の「# Conflicts:」などの行を落とす。
    /// 自分で書いたメッセージ (アメンドの元など) では落とさない (「#42 を修正」のような行が消えるため)</param>
    private void FillMessage(string msg, bool stripComments = false)
    {
        var parts = msg.Replace("\r\n", "\n").Split('\n');
        CommitSummary.Text = parts[0];
        CommitDescription.Text = string.Join(Environment.NewLine, parts.Skip(1).SkipWhile(string.IsNullOrWhiteSpace)
            .Where(l => !stripComments || !l.StartsWith('#'))).TrimEnd();
    }

    private string? MergeMessageFile()
    {
        if (_state != RepoState.Merging) return null;
        var p = Path.Combine(Repo.GitDir, "MERGE_MSG");
        return File.Exists(p) ? File.ReadAllText(p) : null;
    }

    /// <summary>
    /// コミット欄の位置: 差分の下 (既定) か、ファイル一覧 (ステージ済み) の下か。
    /// 差分の下では横に広いので、説明欄は低めにする。
    /// </summary>
    public void ApplyCommitBoxPlacement(bool belowDiff)
    {
        if (CommitPanel.Parent is Panel old) old.Children.Remove(CommitPanel);
        var target = belowDiff ? ChangesRight : ChangesLeft;
        Grid.SetRow(CommitPanel, belowDiff ? 1 : 5);
        target.Children.Add(CommitPanel);
        CommitDescription.Height = belowDiff ? 64 : 84;
    }

    /// <summary>コミット欄 (概要・説明をまとめた枠) に入力中は、枠を強調色にする。</summary>
    private void OnCommitBoxFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        CommitBoxFrame.BorderBrush = (Brush)FindResource(CommitSummary.IsKeyboardFocused || CommitDescription.IsKeyboardFocused ? "Accent" : "BorderBrush");

    /// <summary>概要は 72 文字までが目安 (git log や GitHub で 1 行に収まる長さ)。</summary>
    private void OnSummaryChanged(object sender, TextChangedEventArgs e)
    {
        int n = CommitSummary.Text.Length;
        SummaryCount.Text = n == 0 ? "" : $"{n} / 72";
        SummaryCount.Foreground = (Brush)FindResource(n > 72 ? "St.Modified" : "TextDim");
        SummaryCount.ToolTip = n > 72 ? L("概要が長すぎます。72 文字以内にして、詳しい説明は下の欄に書くのがおすすめです") : null;
    }

    /// <summary>コミット一覧: J / K で下 / 上へ (Vim 風)。</summary>
    private void OnCommitListKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.J) { SelectVisibleIndex(Math.Min(VisibleCommits.Count - 1, CommitList.SelectedIndex + 1)); e.Handled = true; }
        else if (e.Key == Key.K) { SelectVisibleIndex(Math.Max(0, CommitList.SelectedIndex - 1)); e.Handled = true; }
    }

    /// <summary>表示中の差分で前後のハンクへ移動 (Alt+↑ / Alt+↓)。</summary>
    public void JumpHunk(int direction)
    {
        var diff = IsChangesView ? ChangesDiff : CommitDiff;
        if (diff.Visibility == Visibility.Visible) diff.JumpHunk(direction);
    }

    /// <summary>
    /// コミットメッセージ欄のキー: Ctrl+Enter でコミット。概要欄の Enter は説明欄へ移る。
    /// 設定で「Enter で送信」にしていれば Enter でコミット (説明欄の改行は Shift+Enter)。
    /// </summary>
    private async void OnCommitBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (SubmitKey.IsSubmit(e))
        {
            e.Handled = true;
            await CommitAsync();
        }
        else if (sender == CommitSummary && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            CommitDescription.Focus();
            CommitDescription.CaretIndex = CommitDescription.Text.Length;
        }
    }

    /// <summary>送信キーの設定を表示に反映する (ツールチップ・説明)。</summary>
    public void ApplySubmitKey()
    {
        CommitButton.ToolTip = Terms.Tip(L("コミット")) is { Length: > 0 } tip ? $"{tip}\n({SubmitKey.Gesture})" : SubmitKey.Gesture;
        CommitDescription.Tag = Terms.T(L("詳細な説明 (任意)")) + (SubmitKey.EnterSends ? L(" ・ 改行は Shift+Enter") : "");
        CommitKeyHint.Text = SubmitKey.Hint;   // プルリクエスト / Issue のコメント欄と同じ案内 (既定は Ctrl+Enter で送信)
        GitHubPanel.ApplySubmitKey();
    }

    private async void OnCommit(object sender, RoutedEventArgs e) => await CommitAsync();

    private async Task CommitAsync()
    {
        bool amend = AmendCheck.IsChecked == true;
        var summary = CommitSummary.Text.Trim();
        if (summary.Length == 0)
        {
            MessageDialog.Show(Owner, L("コミット"), L("コミットメッセージ (概要) を入力してください。"));
            CommitSummary.Focus();
            return;
        }
        if (_staged.Count == 0 && !amend && _state != RepoState.Merging)
        {
            if (_unstaged.Count == 0)
            {
                MessageDialog.Show(Owner, L("コミット"), L("コミットする変更がありません。"));
                return;
            }
            if (!PromptDialog.Confirm(Owner, L("コミット"), L($"ステージされた変更がありません。\nすべての変更 ({_unstaged.Count} ファイル) をステージしてコミットしますか？"), L("すべてステージしてコミット")))
                return;
            if (!await StageAllCheckedAsync()) return;
            if (_staged.Count == 0) return;
        }
        // このコミットだけ別のアカウントを選んでいれば、その名前とメールで作る
        CommitIdentity? author = null;
        var asUser = _commitAccount;
        if (asUser != null)
        {
            author = await AccountIdentities.ResolveAsync(AppSettings, RepoAccountHost, asUser);
            if (author is not { IsComplete: true })
            {
                MessageDialog.Show(Owner, L("コミット"), L($"{asUser} のコミットの名前とメールアドレスを決められませんでした。\nコミット欄の「作成者」から「名前とメールを変更…」で入力してください。"));
                return;
            }
        }
        var desc = CommitDescription.Text.Trim();
        var message = desc.Length > 0 ? summary + "\n\n" + desc : summary;
        // サブモジュールの中の変更は、サブモジュールのリポジトリにコミットする (同じメッセージ)。親の記録はそのあと自分でステージしてコミットする
        var modules = _staged.Where(f => f.Module != null).Select(f => f.Module!).Distinct().ToList();
        bool parent = _staged.Any(f => f.Module == null) || amend || _state == RepoState.Merging;
        if (amend && modules.Count > 0)
        {
            MessageDialog.Show(Owner, L("コミット"), L("サブモジュールの中の変更はアメンドできません。\nサブモジュールの中の変更のステージを解除するか、アメンドをやめてください。"));
            return;
        }
        if (await RunOp(amend ? L("アメンド") : L("コミット"), async () =>
            {
                foreach (var m in modules)
                    if (await InnerRepoAsync(m) is { } r) await r.CommitAsync(message, false, author);
                if (parent) await Repo.CommitAsync(message, amend, author);
            }))
        {
            if (modules.Count > 0)
            {
                var names = string.Join(", ", modules.Select(Path.GetFileName));
                ShowNotice(L($"サブモジュール {names} にコミットしました。親のリポジトリに記録するには、「サブモジュール」の行 ({names}) をステージしてコミットします"),
                    new() { (L("記録をステージ"), () => StagePointersAsync(modules)) });
            }
            CommitSummary.Text = "";
            CommitDescription.Text = "";
            AmendCheck.IsChecked = false;
            if (asUser != null)
            {
                // 選んだアカウントはこのコミットだけ。次はまたこのリポジトリのアカウントに戻す
                _commitAccount = null;
                await UpdateCommitAuthorAsync();
                Notify(L($"✓ {asUser} ({author!.Display}) としてコミットしました。次のコミットはまた {AccountUser ?? L("いつもの設定")} です"));
            }
        }
    }

    // ================================================================== ツールバー

    private async void OnFetch(object sender, RoutedEventArgs e) => await FetchAsync();
    private async void OnPull(object sender, RoutedEventArgs e) => await PullAsync();
    private async void OnPush(object sender, RoutedEventArgs e) => await PushAsync(null);
    private async void OnStash(object sender, RoutedEventArgs e) => await StashAsync();
    private async void OnNewBranch(object sender, RoutedEventArgs e) => await NewBranchFromSelectionAsync();
    private async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshEverythingAsync();

    /// <summary>
    /// 更新 (F5・ツールバー): コミット一覧・ローカル変更・PR バッジに加えて、
    /// プルリクエスト / Issue を表示中ならその一覧と表示中の内容も読み直す。
    /// </summary>
    public async Task RefreshEverythingAsync()
    {
        SetTool("refresh", ToolPhase.Busy, L("読み直しています…"));
        try
        {
            var gh = GitHubPanel.Visibility == Visibility.Visible ? GitHubPanel.RefreshAsync() : Task.CompletedTask;
            await RefreshAllAsync();
            _ = LoadPullBadgesAsync();
            await gh;
        }
        finally { SetTool("refresh", ToolPhase.Idle); }
    }

    public async Task FetchAsync()
    {
        await RunOp(L("フェッチ"), () => Repo.FetchAsync());
        _lastAutoFetch = DateTime.Now;   // 手でフェッチした直後は、タブを切り替えても自動でフェッチし直さない
    }

    public async Task PushAsync(string? branchName)
    {
        if (_refs.RemoteNames.Count == 0)
        {
            if (PromptDialog.Confirm(Owner, L("プッシュ"), L("リモートが登録されていません。\nGitHub にリポジトリを作成するか、既存のリポジトリ・URL を指定してリモートを設定しますか？"), L("リモートを設定…")))
                await SetupRemoteAsync();
            return;
        }
        var b = branchName != null ? _refs.Locals.FirstOrDefault(x => x.Name == branchName) : _refs.Current;
        if (b == null) { MessageDialog.Show(Owner, L("プッシュ"), L("プッシュするブランチがありません (HEAD が切り離されています)。")); return; }
        if (!await ConfirmSubmodulesPushedAsync()) return;

        string remote = DefaultRemote();
        if (b.Upstream != null)
        {
            var r = _refs.RemoteNames.Where(rn => b.Upstream.StartsWith(rn + "/", StringComparison.Ordinal)).OrderByDescending(rn => rn.Length).FirstOrDefault();
            if (r != null) remote = r;
        }
        // 上流があればそのブランチ名、なければ同じ名前でプッシュする
        var remoteBranchDefault = b.Upstream != null && b.Upstream.StartsWith(remote + "/", StringComparison.Ordinal) ? b.Upstream[(remote.Length + 1)..] : b.Name;
        bool isNew = !_refs.Remotes.Any(r => r.Name == $"{remote}/{remoteBranchDefault}");

        var d = new PromptDialog(Owner, L("プッシュ"), L("プッシュ"), width: 540);
        d.AddText(L($"ローカルブランチ: {b.Name}") + (b.Upstream == null ? "" : L($"   (追跡先: {b.Upstream})")));
        var count = d.AddText(b.Ahead > 0 ? L($"{b.Ahead} 件のコミットをプッシュします") : isNew ? L("新しいブランチとしてリモートに作成します") : L("プッシュするコミットはありません"), dim: true);
        var remoteBox = d.AddCombo(L("リモート"), _refs.RemoteNames, remote);
        var remoteBranch = d.AddTextBox(L("リモートのブランチ名"), remoteBranchDefault, null, ValidateRefName);
        var upstream = d.AddCheckBox(L("上流ブランチとして追跡する (-u)"), b.Upstream == null);
        var tags = d.AddCheckBox(L("タグもプッシュする (--follow-tags: プッシュするコミットに付いた注釈付きタグ)"), false);
        var force = d.AddCheckBox(L("強制プッシュ (--force-with-lease)"), false);
        var forceWarn = d.AddText(L("⚠ 強制プッシュはリモートの履歴を上書きします。共有ブランチでは使わないでください。"), dim: false);
        forceWarn.Foreground = (Brush)FindResource("St.Modified");
        forceWarn.Visibility = Visibility.Collapsed;
        var cmd = d.AddCommandPreview();
        void Update()
        {
            var rn = remoteBox.SelectedItem as string ?? remote;
            var rb = remoteBranch.Text.Trim();
            cmd(GitRepo.PushArgs(rn, b.Name, rb.Length == 0 ? b.Name : rb, upstream.IsChecked == true, force.IsChecked == true, tags.IsChecked == true));
            forceWarn.Visibility = force.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        remoteBox.SelectionChanged += (_, _) => Update();
        remoteBranch.TextChanged += (_, _) => Update();
        foreach (var c in new[] { upstream, tags, force }) { c.Checked += (_, _) => Update(); c.Unchecked += (_, _) => Update(); }
        Update();
        if (!await ShowDialogAsync(d, Update)) return;

        var rn2 = (string)remoteBox.SelectedItem;
        var rb2 = remoteBranch.Text.Trim().Length == 0 ? b.Name : remoteBranch.Text.Trim();
        if (force.IsChecked == true &&
            !PromptDialog.Confirm(Owner, L("強制プッシュ"), L($"'{rn2}/{rb2}' を強制的に上書きします。よろしいですか？"), L("強制プッシュ"), danger: true))
            return;
        bool u = upstream.IsChecked == true, f = force.IsChecked == true, t = tags.IsChecked == true;
        await RunOp(L("プッシュ"), () => Repo.PushAsync(rn2, b.Name, rb2, u, f, t));
    }

    public async Task StashAsync()
    {
        if (ChangeCount == 0) { MessageDialog.Show(Owner, L("スタッシュ"), L("スタッシュする変更がありません。")); return; }
        var d = new PromptDialog(Owner, L("スタッシュ"), L("スタッシュ"));
        var msg = d.AddTextBox(L("メッセージ (任意)"), "", L("例: 作業途中の変更"));
        var untracked = d.AddCheckBox(L("未追跡ファイルも含める"), true);
        if (d.ShowDialog() != true) return;
        await RunOp(L("スタッシュ"), () => Repo.StashAsync(msg.Text.Trim(), untracked.IsChecked == true));
    }

    private async void OnPopStash(object sender, RoutedEventArgs e) => await PopLatestStashAsync();

    public async Task PopLatestStashAsync()
    {
        var s = _refs.Stashes.FirstOrDefault();
        if (s == null) { MessageDialog.Show(Owner, L("スタッシュ適用"), L("スタッシュはありません。")); return; }
        await ApplyStashAsync(s, pop: true);
    }

    private async Task ApplyStashAsync(StashInfo s, bool pop)
    {
        var d = new PromptDialog(Owner, pop ? L("スタッシュをポップ") : L("スタッシュを適用"), pop ? L("ポップ") : L("適用"));
        d.AddText($"{s.Name}: {s.Message}");
        var drop = d.AddCheckBox(L("適用後にスタッシュを削除する"), pop);
        if (d.ShowDialog() != true) return;
        if (drop.IsChecked == true) await RunOp(L("スタッシュをポップ"), () => Repo.StashPopAsync(s.Name));
        else await RunOp(L("スタッシュを適用"), () => Repo.StashApplyAsync(s.Name));
    }

    private async Task DropStashAsync(StashInfo s)
    {
        if (!PromptDialog.Confirm(Owner, L("スタッシュを削除"), L($"{s.Name}: {s.Message}\n\nこのスタッシュを削除します。元に戻せません。"), L("削除"), danger: true)) return;
        await RunOp(L("スタッシュを削除"), () => Repo.StashDropAsync(s.Name));
    }

    public Task NewBranchFromSelectionAsync()
    {
        if (!IsChangesView && CommitList.SelectedItem is CommitInfo c) return NewBranchAsync(c.Sha, null);
        return NewBranchAsync("HEAD", null);
    }

    private async Task NewBranchAsync(string startPoint, string? startLabel)
    {
        var label = startLabel ?? (startPoint == "HEAD" ? (_refs.CurrentBranch ?? "HEAD") : startPoint[..Math.Min(8, startPoint.Length)]);
        var d = new PromptDialog(Owner, L("ブランチを作成"), L("作成"));
        d.AddText(L($"起点: {label}"), dim: true);
        var name = d.AddTextBox(L("ブランチ名"), "", L("例: feature/login"), ValidateRefName);
        var checkout = d.AddCheckBox(L("作成後にチェックアウトする"), true);
        var cmd = d.AddCommandPreview();
        void Upd()
        {
            var n0 = name.Text.Trim().Length == 0 ? L("<名前>") : name.Text.Trim();
            cmd(checkout.IsChecked == true ? new[] { "checkout", "-b", n0, startPoint } : new[] { "branch", n0, startPoint });
        }
        name.TextChanged += (_, _) => Upd();
        checkout.Checked += (_, _) => Upd();
        checkout.Unchecked += (_, _) => Upd();
        Upd();
        if (d.ShowDialog() != true) return;
        var n = name.Text.Trim();
        await RunOp(L("ブランチを作成"), () => Repo.CreateBranchAsync(n, startPoint, checkout.IsChecked == true));
    }

    private async Task NewTagAsync(string sha)
    {
        var d = new PromptDialog(Owner, L("タグを作成"), L("作成"));
        d.AddText(L($"コミット: {sha[..8]}"), dim: true);
        var name = d.AddTextBox(L("タグ名"), "", L("例: v1.0.0"), ValidateRefName);
        var msg = d.AddTextBox(L("メッセージ (指定すると注釈付きタグ)"), "", null, null, multiline: true);
        var push = d.AddCheckBox(L("作成後にリモートへプッシュする"), false);
        push.IsEnabled = _refs.RemoteNames.Count > 0;
        if (d.ShowDialog() != true) return;
        var n = name.Text.Trim();
        if (await RunOp(L("タグを作成"), () => Repo.CreateTagAsync(n, sha, msg.Text.Trim())) && push.IsChecked == true)
            await RunOp(L("タグをプッシュ"), () => Repo.PushTagAsync(DefaultRemote(), n));
    }

    private async Task DeleteTagAsync(string name)
    {
        if (!PromptDialog.Confirm(Owner, L("タグを削除"), L($"ローカルのタグ '{name}' を削除します。"), L("削除"), danger: true)) return;
        await RunOp(L("タグを削除"), () => Repo.DeleteTagAsync(name));
    }

    private static string? ValidateRefName(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return L("名前を入力してください。");
        if (s.Any(char.IsWhiteSpace) || s.IndexOfAny(new[] { '~', '^', ':', '?', '*', '[', '\\' }) >= 0 || s.Contains("..")
            || s.StartsWith('-') || s.StartsWith('/') || s.EndsWith('/') || s.EndsWith(".lock", StringComparison.Ordinal) || s.EndsWith('.'))
            return L("名前に使用できない文字が含まれています (空白, ~ ^ : ? * [ \\ .. など)。");
        return null;
    }

    private async void OnMergeButton(object sender, RoutedEventArgs e) => await MergeWithDialogAsync();


    private static string Short(string rev) => rev.Length == 40 ? rev[..8] : rev;

    // ================================================================== GitHub (プルリクエスト / Issue)

    private GitHubService? _github;
    public GitHubService? GitHub => _github;

    private async Task DetectGitHubAsync()
    {
        _ghRepoInfo = null;
        _ = UpdateForkBarAsync();
        _github = await GitHubService.DetectAsync(Repo, _refs.RemoteNames);
        if (_github != null) _github.PreferredUser = AccountUser;
        await UpdateGitCredentialArgsAsync();
        var vis = _github != null ? Visibility.Visible : Visibility.Collapsed;
        NavPulls.Visibility = vis;
        NavIssues.Visibility = vis;
        if (_github != null)
        {
            GitHubPanel.Configure(this, _github);
            _ = LoadPullBadgesAsync();
        }
    }

    /// <summary>このリポジトリの GitHub のホスト (GitHub でなければ null)。</summary>
    public string? GitHubHost => _github?.Repo.Host;

    /// <summary>このリポジトリの GitHub のリポジトリ (通知をこのタブで開くかの判定用)。</summary>
    public GitHubRepoRef? GitHubRepo => _github?.Repo;

    /// <summary>PR / Issue を番号で開く (通知センターから)。</summary>
    public async Task OpenGitHubItemAsync(int number, bool pull)
    {
        if (_github == null) return;
        if (pull) NavPulls.IsChecked = true; else NavIssues.IsChecked = true;
        await GitHubPanel.OpenNumberAsync(number, pull);
    }

    /// <summary>アカウントを決めるホスト (GitHub のリモートがまだないリポジトリは github.com)。</summary>
    public string RepoAccountHost => GitHubHost ?? "github.com";

    /// <summary>このリポジトリ用に決めたアカウント (リポジトリごとの設定。なければ null)。</summary>
    public string? RepoAccountUser =>
        App.TestRepoAccount is { } testUser ? testUser :
        AppSettings.RepoAccounts.TryGetValue(Repo.Root.ToLowerInvariant(), out var v) && v.Split('/', 2) is [var h, var u]
        && string.Equals(h, RepoAccountHost, StringComparison.OrdinalIgnoreCase) ? u : null;

    /// <summary>Edamichi の既定のアカウント (このリポジトリのホストの。なければ null = gh の使用中)。</summary>
    public string? DefaultAccountUser => AppSettings.DefaultAccountFor(RepoAccountHost);

    /// <summary>このリポジトリで実際に使うアカウント: リポジトリごとの設定 → Edamichi の既定 → null (gh の使用中)。</summary>
    public string? AccountUser => RepoAccountUser ?? DefaultAccountUser;

    private string CredentialKey => $"credential.https://{RepoAccountHost}.username";

    /// <summary>
    /// git の認証に Edamichi の既定のアカウントを使う (このリポジトリの git に -c で渡す。リポジトリの設定ファイルは変えない)。
    /// このリポジトリの git の設定でユーザー名を決めているホスト (リポジトリごとの設定や、手で書いたもの) はそちらを優先する。
    /// </summary>
    public async Task UpdateGitCredentialArgsAsync()
    {
        var cred = await GitRepo.DefaultCredentialArgsAsync(Repo.Root, AppSettings.DefaultAccounts);
        // コミットの名前とメール: このリポジトリで使うアカウントのもの (リポジトリ用のアカウントは、リポジトリの git の設定より優先)
        var user = AccountUser;
        AccountIdentity = user != null ? await AccountIdentities.ResolveAsync(AppSettings, RepoAccountHost, user) : null;
        var ident = await GitRepo.IdentityArgsAsync(Repo.Root, AccountIdentity, overrideLocal: RepoAccountUser != null);
        IdentityFromAccount = ident.Length > 0;
        Repo.ConfigArgs = cred.Concat(ident).ToArray();
        await UpdateCommitAuthorAsync();
    }

    /// <summary>このリポジトリで使うアカウントの、コミットの名前とメール (決められなければ null)。</summary>
    public CommitIdentity? AccountIdentity { get; private set; }
    /// <summary>コミットにアカウントの名前とメールを使っている (false = リポジトリやグローバルの git の設定のまま)。</summary>
    public bool IdentityFromAccount { get; private set; }

    /// <summary>
    /// アカウントの設定を反映する: Edamichi の GitHub 連携 (PR / Issue) をそのアカウントで読み直し、
    /// git のプッシュ・フェッチの資格情報もそのアカウントを使うように、このリポジトリの git の設定 (credential.…username) を合わせる。
    /// </summary>
    public async Task ApplyRepoAccountAsync()
    {
        var user = RepoAccountUser;
        if (_github != null) _github.PreferredUser = AccountUser;
        if (user != null) await GitRunner.RunAsync(Repo.Root, new[] { "config", "--local", CredentialKey, user });
        else await GitRunner.RunAsync(Repo.Root, new[] { "config", "--local", "--unset", CredentialKey });
        await UpdateGitCredentialArgsAsync();
        await OnGitHubAccountChangedAsync();
        Notify(user != null ? L($"✓ {Repo.Name} では GitHub のアカウント {user} を使います (git の認証も {user})")
            : DefaultAccountUser is { } d ? L($"✓ {Repo.Name} 用のアカウントの設定を解除しました (既定のアカウント {d} を使います)")
            : L($"✓ {Repo.Name} 用のアカウントの設定を解除しました (既定のアカウントを使います)"));
    }

    /// <summary>Edamichi の既定のアカウントが変わった: リポジトリごとの設定がなければ、新しい既定で読み直す。</summary>
    /// <param name="reload">false = 同じアカウントのまま既定が確定しただけなので、GitHub の画面は読み直さない</param>
    public async Task ApplyDefaultAccountAsync(bool reload = true)
    {
        await UpdateGitCredentialArgsAsync();
        if (_github == null) return;
        var before = _github.PreferredUser;
        _github.PreferredUser = AccountUser;
        if (reload && before != _github.PreferredUser) await OnGitHubAccountChangedAsync();
    }

    /// <summary>gh をこのリポジトリのアカウント (リポジトリごと → Edamichi の既定) で動かすための環境変数 (どちらもなければ null = gh の使用中)。</summary>
    public Task<Dictionary<string, string>?> GhEnvAsync(string host)
    {
        var u = (string.Equals(host, RepoAccountHost, StringComparison.OrdinalIgnoreCase) ? RepoAccountUser : null)
                ?? AppSettings.DefaultAccountFor(host);
        return u != null ? GhAuth.EnvForAsync(Repo.Root, host, u) : Task.FromResult<Dictionary<string, string>?>(null);
    }

    /// <summary>gh の使用中のアカウントが変わった: トークンを取り直して、GitHub の画面とバッジを読み直す。</summary>
    public async Task OnGitHubAccountChangedAsync()
    {
        if (_github == null) return;
        _github.Reset();
        _ = LoadPullBadgesAsync();
        await GitHubPanel.OnAccountChangedAsync();
    }

    /// <summary>アカウントの管理を開く (GitHub の画面の「@名前」から)。</summary>
    public Task ManageGitHubAccountsAsync() =>
        Window.GetWindow(this) is MainWindow mw ? mw.ManageGitHubAccountsAsync(GitHubHost) : Task.CompletedTask;

    public void ShowPullRequests() { if (_github != null) NavPulls.IsChecked = true; }
    public void ShowIssues() { if (_github != null) NavIssues.IsChecked = true; }

    public void ReportGitHubError(string label, GitHubException ex)
    {
        var fixes = new List<(string, Func<Task>)>();
        if (ex.Status == System.Net.HttpStatusCode.Unauthorized)
            fixes.Add((L("ターミナルを開く (gh auth login)"), () => { OpenTerminal(); return Task.CompletedTask; }));
        ShowError(label, ex.Message, ex.Details, fixes);
    }

    public void Notify(string message) => ShowNotice(message, new());

    /// <summary>ステータスバーにお知らせとボタンを 1 つ出す (アプリの更新など、リポジトリに関係しないお知らせ)。</summary>
    public void NotifyWithAction(string message, string label, Func<Task> action) => ShowNotice(message, new() { (label, action) });

    /// <summary>git init した直後: 次にやること (リモートの設定) を案内する。</summary>
    public void NotifyInitialized(int templates) =>
        ShowNotice(L("✓ Git リポジトリとして初期化しました") + (templates > 0 ? L(" (.gitignore を作成)") : "") + L("。ローカル変更からコミットできます"),
            new() { (L("リモートを設定…"), () => SetupRemoteAsync()) });

    /// <summary>
    /// プルリクエストをマージしたあと: リモートの状態を取り込み (fetch --prune)、手元の後片付けを提案する
    /// (そのブランチにいれば取り込み先に切り替えて最新にする / 手元のブランチを削除する)。
    /// </summary>
    public async Task AfterPullRequestMergedAsync(GhItem pr, string methodLabel, string? deleteNote, bool checkoutBase = false, bool deleteLocal = false)
    {
        var remote = DefaultRemote();
        await RunOp(L("フェッチ"), () => Repo.ExecAsync("fetch", "--prune", remote));
        _ = LoadPullBadgesAsync();
        var head = pr.Head?.Ref;
        var @base = pr.Base?.Ref;
        bool sameRepo = string.Equals(pr.Head?.Repo?.FullName, _github?.Repo.FullName, StringComparison.OrdinalIgnoreCase);
        deleteLocal &= sameRepo && head != null;
        // 今いるブランチは消せないので、手元を削除するなら取り込み先に切り替える
        if (deleteLocal && _refs.CurrentBranch == head) checkoutBase = true;
        var merged = L($"✓ {pr.NumberText} を {@base} にマージしました ({methodLabel})") + (deleteNote != null ? L(" ・ ") + deleteNote : "");
        // マージのダイアログで「取り込み先をチェックアウト」を選んでいれば、そのまま切り替えて最新にする
        if (checkoutBase && @base != null)
        {
            ShowNotice(merged, new());
            if (_refs.CurrentBranch == @base)
            {
                if (_refs.Current?.Upstream != null && !await RunOp(L("プル"), () => Repo.PullAsync(false, PullFastForward.Only))) return;
                if (deleteLocal && await DeleteMergedLocalAsync(pr) is { } note) ShowNotice(merged + L(" ・ ") + note, new());
            }
            else await SwitchToMergedBaseAsync(pr, remote, deleteLocal);
            return;
        }
        if (deleteLocal)
        {
            ShowNotice(merged + (await DeleteMergedLocalAsync(pr) is { } note ? L(" ・ ") + note : ""), new());
            return;
        }
        var actions = new List<(string Label, Func<Task> Action)>();
        if (sameRepo && head != null && @base != null && _refs.CurrentBranch == head)
            actions.Add((L($"{@base} に切り替えて最新にする"), () => SwitchToMergedBaseAsync(pr, remote)));
        else if (sameRepo && head != null && CanDeleteMergedLocal(pr))
            actions.Add((DeleteMergedLocalLabel(head), () => DeleteMergedLocalWithNoticeAsync(pr)));
        ShowNotice(L($"✓ {pr.NumberText} を {@base} にマージしました ({methodLabel})") + (deleteNote != null ? L(" ・ ") + deleteNote : ""), actions);
    }

    /// <summary>
    /// PR のマージのダイアログ用: 手元にそのブランチがあるか、今そのブランチにいるか、
    /// ほかのワークツリーでチェックアウト中ならそのワークツリー (名前とメインかどうか)。
    /// </summary>
    public (bool Exists, bool IsCurrent, string? Worktree, bool WorktreeIsMain) LocalBranchState(string name) =>
        (_refs.Locals.Any(l => l.Name == name), _refs.CurrentBranch == name, WorktreeOf(name)?.Name, WorktreeOf(name)?.IsMain == true);

    /// <summary>通知の「手元の … を削除」(ワークツリーでチェックアウト中なら、ワークツリーも一緒に)。</summary>
    private string DeleteMergedLocalLabel(string head) =>
        WorktreeOf(head) is { IsMain: false } wt ? L($"手元の {head} とワークツリー {wt.Name} を削除") : L($"手元の {head} を削除");

    private async Task DeleteMergedLocalWithNoticeAsync(GhItem pr)
    {
        if (await DeleteMergedLocalAsync(pr) is { } note) ShowNotice(note, new());
    }

    /// <summary>
    /// マージした PR の手元のブランチを削除する (スカッシュでは -d が通らないので -D)。
    /// ほかのワークツリーでチェックアウト中なら、そのワークツリーも削除する (ブランチはチェックアウト中だと消せないため)。
    /// 手元にだけあるコミット (PR の最後のコミットに含まれないもの) や、ワークツリーにコミットしていない変更・未追跡のファイルがあれば、
    /// 失わないように残す。結果の一言を返す。
    /// </summary>
    private async Task<string?> DeleteMergedLocalAsync(GhItem pr)
    {
        if (pr.Head?.Ref is not { } h || _refs.Locals.FirstOrDefault(l => l.Name == h) is not { } local) return null;
        if (_refs.CurrentBranch == h) return L($"手元の {h} は今いるブランチのため残しました");
        if (!await IsContainedInAsync(Repo.Root, local.Sha, pr.Head.Sha)) return L($"手元の {h} にはプルリクエストにないコミットがあるため残しました");
        if (WorktreeOf(h) is { } wt)
        {
            if (wt.IsMain) return L($"手元の {h} はメインのワークツリーでチェックアウト中のため残しました");
            if (wt.IsLocked) return L($"ワークツリー {wt.Name} はロックされているため、{h} とワークツリーを残しました");
            if (!wt.IsPrunable && Directory.Exists(wt.Path))
            {
                var st = await GitRunner.RunAsync(wt.Path, new[] { "status", "--porcelain" });
                if (!st.Ok || st.Stdout.Trim().Length > 0)
                    return L($"ワークツリー {wt.Name} にコミットしていない変更 (未追跡のファイルを含む) があるため、{h} とワークツリーを残しました");
            }
            // タブで開いていれば先に閉じる (開いたままだとフォルダを消せないことがある)
            WorktreeRemoved?.Invoke(wt.Path);
            bool removed = await RunOp(L("ワークツリーを削除"), async () =>
            {
                if (wt.IsPrunable || !Directory.Exists(wt.Path)) await Repo.PruneWorktreesAsync();
                else await Repo.RemoveWorktreeAsync(wt.Path, false);
                await Repo.DeleteBranchAsync(h, force: true);
            });
            return removed ? L($"手元の {h} とワークツリー {wt.Name} を削除しました") : null;
        }
        return await RunOp(L("ブランチを削除"), () => Repo.DeleteBranchAsync(h, force: true)) ? L($"手元の {h} を削除しました") : null;
    }

    /// <summary>手元のコミット localSha が、PR の最後のコミット headSha とその祖先に含まれるか (消しても失うものがないか)。headSha が手元になければ false。</summary>
    public static async Task<bool> IsContainedInAsync(string root, string localSha, string? headSha) =>
        localSha == headSha ||
        (headSha is { Length: > 0 } && (await GitRunner.RunAsync(root, new[] { "merge-base", "--is-ancestor", localSha, headSha })).Ok);

    /// <summary>手元のブランチが PR の最後のコミットと同じなら、消しても失うものはない (スカッシュでは -d が通らないので -D で消す)。</summary>
    private bool CanDeleteMergedLocal(GhItem pr) =>
        pr.Head?.Ref is { } h && _refs.CurrentBranch != h && _refs.Locals.FirstOrDefault(l => l.Name == h) is { } local && local.Sha == pr.Head.Sha;

    private async Task SwitchToMergedBaseAsync(GhItem pr, string remote, bool deleteLocal = false)
    {
        var @base = pr.Base!.Ref;
        bool ok = _refs.Locals.Any(l => l.Name == @base)
            ? await CheckoutWithConfirmAsync(@base, @base)
            : await CheckoutWithConfirmAsync(@base, "-b", @base, "--track", $"{remote}/{@base}");
        if (!ok) return;
        if (_refs.Current?.Upstream != null && !await RunOp(L("プル"), () => Repo.PullAsync(false, PullFastForward.Only))) return;
        if (deleteLocal)
        {
            ShowNotice(L($"✓ {@base} に切り替えて最新にしました") + (await DeleteMergedLocalAsync(pr) is { } note ? L(" ・ ") + note : ""), new());
            return;
        }
        var actions = new List<(string Label, Func<Task> Action)>();
        if (pr.Head?.Ref is { } h && CanDeleteMergedLocal(pr))
            actions.Add((DeleteMergedLocalLabel(h), () => DeleteMergedLocalWithNoticeAsync(pr)));
        ShowNotice(L($"✓ {@base} に切り替えて最新にしました"), actions);
    }
    public void OpenTerminal() => OnTerminal(this, new RoutedEventArgs());

    /// <summary>プルリクエストを作成する。タイトルと説明は、取り込み先との差分のコミットから下書きする。</summary>
    public async Task CreatePullRequestAsync(string? headBranch)
    {
        if (_github == null) return;
        GitHubClient client;
        GhRepo info;
        try
        {
            client = await _github.GetClientAsync();
            info = await client.GetRepoAsync();
        }
        catch (GitHubException ex) { ReportGitHubError(L("プルリクエストの作成"), ex); return; }

        var head = headBranch ?? _refs.CurrentBranch;
        if (head == null) { MessageDialog.Show(Owner, L("プルリクエストの作成"), L("ブランチがチェックアウトされていません。")); return; }
        var remote = DefaultRemote();
        var baseCandidates = _refs.Remotes.Where(r => r.Remote == remote).Select(r => r.ShortName).Distinct().ToList();
        if (!baseCandidates.Contains(info.DefaultBranch)) baseCandidates.Insert(0, info.DefaultBranch);
        var baseDefault = info.DefaultBranch != head ? info.DefaultBranch : baseCandidates.FirstOrDefault(b => b != head) ?? info.DefaultBranch;

        bool NeedPush(string h) =>
            !_refs.Remotes.Any(r => r.Name == $"{remote}/{h}") || (_refs.Locals.FirstOrDefault(l => l.Name == h)?.Ahead ?? 0) > 0;
        var log = await GitRunner.RunAsync(Repo.Root, new[] { "log", "--reverse", "--format=%s", $"{remote}/{baseDefault}..{head}" });
        var subjects = log.Ok ? log.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : new List<string>();

        var d = new PromptDialog(Owner, L("プルリクエストを作成"), L("作成"), width: 660);
        d.AddText($"{_github.Repo.FullName}  ({_github.Repo.Host})", dim: true);
        var headBox = d.AddCombo(L("この変更を (head)"), _refs.Locals.Select(l => l.Name), head);
        var baseBox = d.AddCombo(L("このブランチへ取り込む (base)"), baseCandidates, baseDefault);
        d.AddText(subjects.Count > 0 ? L($"{subjects.Count} 件のコミットが含まれます") : L("⚠ 取り込み先との間にコミットがありません (変更がないとプルリクエストは作れません)"), dim: true);
        var title = d.AddTextBox(L("タイトル"), subjects.Count > 0 ? subjects[^1] : head, null, s => string.IsNullOrWhiteSpace(s) ? L("タイトルを入力してください。") : null);
        d.AddText(L("説明"), dim: true).Margin = new Thickness(0, 0, 0, 4);
        var body = new MarkdownBox(async t => await client.RenderMarkdownAsync(t),
            subjects.Count > 1 ? L("## 変更内容\n") + string.Join("\n", subjects.Select(s => "- " + s)) : "", height: 180) { IsDocument = true };
        d.AddElement(body);
        var draft = d.AddCheckBox(L("下書き (Draft) として作成する — レビュー依頼はまだ出さない"), false);
        var push = d.AddCheckBox(L($"作成する前に {remote} へプッシュする (-u)"), NeedPush(head));
        void UpdatePush()
        {
            var h = headBox.SelectedItem as string ?? head;
            bool need = NeedPush(h);
            push.Visibility = need ? Visibility.Visible : Visibility.Collapsed;
            push.IsChecked = need;
        }
        headBox.SelectionChanged += (_, _) => UpdatePush();
        UpdatePush();
        if (!await ShowDialogAsync(d)) return;

        var hsel = headBox.SelectedItem as string ?? head;
        var bsel = baseBox.SelectedItem as string ?? baseDefault;
        if (push.Visibility == Visibility.Visible && push.IsChecked == true &&
            !await RunOp(L("プッシュ"), () => Repo.PushAsync(remote, hsel, true, false)))
            return;
        try
        {
            var created = await client.CreatePullAsync(title.Text.Trim(), hsel, bsel, body.Text, draft.IsChecked == true);
            NavPulls.IsChecked = true;
            await GitHubPanel.ShowCreatedAsync(created);
            _ = LoadPullBadgesAsync();
            ShowNotice(L($"✓ プルリクエスト {created.NumberText} を作成しました"),
                new() { (L("ブラウザで開く"), () => { GitHubView.OpenUrl(created.HtmlUrl); return Task.CompletedTask; }) });
        }
        catch (GitHubException ex) { ReportGitHubError(L("プルリクエストの作成"), ex); }
    }

    public async Task CreateIssueAsync()
    {
        if (_github == null) return;
        GitHubClient client;
        try { client = await _github.GetClientAsync(); }
        catch (GitHubException ex) { ReportGitHubError(L("Issue の作成"), ex); return; }

        // Issue テンプレート (.github/ISSUE_TEMPLATE) があれば、GitHub のページと同じく先に選ぶ
        IssueTemplateSet templates;
        ShowNotice(L("Issue テンプレートを確認しています…"), new());
        try { templates = await client.GetIssueTemplatesAsync(); }
        catch (GitHubException ex)
        {
            templates = new IssueTemplateSet();
            ShowNotice(L("Issue テンプレートを読み込めませんでした (テンプレートなしで作成します): ") + ex.Message, new());
        }
        if (StatusText.Text == L("Issue テンプレートを確認しています…")) ClearError();
        IssueTemplate? template = null;
        if (App.TestIssueTemplate is { } ti && ti < templates.Templates.Count) template = templates.Templates[ti];   // テスト用
        else if (!templates.IsEmpty)
        {
            var (ok, chosen) = await IssueTemplateUi.ChooseAsync(Owner, templates, w => ShowDialogAsync(w));
            if (!ok) return;
            template = chosen;
        }
        Func<string, Task<string>> render = async t => await client.RenderMarkdownAsync(t);

        var d = new PromptDialog(Owner, template != null ? L($"Issue を作成 — {template.Name}") : L("Issue を作成"), L("作成"), width: template?.IsForm == true ? 720 : 660);
        d.AddText($"{_github.Repo.FullName}  ({_github.Repo.Host})" + (template != null ? L($"   テンプレート: {template.FileName}") : ""), dim: true);
        var title = d.AddTextBox(L("タイトル"), template?.Title ?? "", L("例: ログイン画面でエラーが出る"), s =>
            string.IsNullOrWhiteSpace(s) ? L("タイトルを入力してください。")
            : template != null && template.Title.Length > 0 && s.Trim() == template.Title.Trim() ? L("タイトルの続きを入力してください。") : null);
        MarkdownBox? body = null;
        IssueFormEditor? form = null;
        if (template?.Form is { } fields)
        {
            // Issue フォーム: 項目ごとの入力欄。本文は GitHub と同じ形式 (### 見出し + 入力) で組み立てる
            form = new IssueFormEditor(fields);
            d.AddElement(new ScrollViewer
            {
                Content = form.Panel, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0, 0, 0, 8), Focusable = false,
            });
            var preview = new Button
            {
                Content = L("本文をプレビュー"), Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 12), ToolTip = L("入力から組み立てた本文を GitHub と同じ形式で表示します"),
            };
            preview.Click += async (_, _) => await IssueTemplateUi.ShowPreviewAsync(d, form.ComposeBody(), render);
            d.AddElement(preview);
            d.AddValidator(form.Validate);
        }
        else
        {
            d.AddText(L("説明"), dim: true).Margin = new Thickness(0, 0, 0, 4);
            body = new MarkdownBox(render, template?.Body ?? "", height: template != null ? 300 : 220, placeholder: L("再現手順・期待する動作など (Markdown が使えます)")) { IsDocument = true };
            d.AddElement(body);
        }
        var labels = d.AddTextBox(L("ラベル (カンマ区切り・任意)"), string.Join(", ", template?.Labels ?? new()), L("例: bug, enhancement"));
        var assignees = d.AddTextBox(L("担当者 (GitHub のユーザー名、カンマ区切り・任意)"), string.Join(", ", template?.Assignees ?? new()), L("例: hanako"));
        if (!await ShowDialogAsync(d)) return;
        static List<string> Split(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.TrimStart('@')).ToList();
        try
        {
            var created = await client.CreateIssueAsync(title.Text.Trim(), form?.ComposeBody() ?? body!.Text,
                Split(labels.Text), Split(assignees.Text));
            NavIssues.IsChecked = true;
            await GitHubPanel.ShowCreatedAsync(created);
            ShowNotice(L($"✓ Issue {created.NumberText} を作成しました"),
                new() { (L("ブラウザで開く"), () => { GitHubView.OpenUrl(created.HtmlUrl); return Task.CompletedTask; }) });
        }
        catch (GitHubException ex) { ReportGitHubError(L("Issue の作成"), ex); }
    }

    /// <summary>プルリクエストのブランチを手元に取り出す (同じリポジトリならそのブランチ、フォークなら pr-番号)。</summary>
    /// <summary>コンフリクトを解決中のプルリクエスト (「マージをコミット」のあとにプッシュを案内する)。</summary>
    private GhItem? _prConflict;

    /// <summary>
    /// プルリクエストのコンフリクトを手元で解決する: head に切り替え → 最新の取り込み先を取り込む (マージ) →
    /// ぶつかったファイルを解決して「マージをコミット」→ プッシュ。最初に手順を見せてから始める。
    /// </summary>
    public async Task ResolvePullConflictsAsync(GhItem pr)
    {
        if (pr.Head == null || pr.Base == null) return;
        var head = pr.Head.Ref;
        var @base = pr.Base.Ref;
        var remote = DefaultRemote();
        bool sameRepo = string.Equals(pr.Head.Repo?.FullName, _github?.Repo.FullName, StringComparison.OrdinalIgnoreCase);
        var title = L($"{pr.NumberText} のコンフリクトを解決");
        if (!sameRepo)
        {
            MessageDialog.Show(Owner, title, L($"フォークからのプルリクエストのため、手元から {head} にプッシュできません。作成者に、{@base} を取り込んでコンフリクトを解決してもらってください。"));
            return;
        }
        if (_state != RepoState.Normal)
        {
            MessageDialog.Show(Owner, title, L("ほかのマージやリベースが進行中です。先に完了するか中止してください。"));
            ShowChanges();
            return;
        }
        var d = new PromptDialog(Owner, title, L("始める"), width: 560);
        d.AddText(L($"{@base} に入った変更と、このプルリクエストの変更が同じ箇所でぶつかっています。手元で次の順に進めると、GitHub でマージできるようになります。"))
            .Margin = new Thickness(0, 0, 0, 10);
        string[] steps =
        {
            L($"{head} に切り替える"),
            L($"最新の {remote}/{@base} を取り込む (マージ)"),
            L("ぶつかったファイルごとに使う内容を選んで解決し、「マージをコミット」"),
            L("プッシュして、プルリクエストを更新する"),
        };
        for (int i = 0; i < steps.Length; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var num = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top,
                Background = (Brush)FindResource("Bg3"),
                Child = new TextBlock { Text = (i + 1).ToString(CultureInfo.InvariantCulture), FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            DockPanel.SetDock(num, Dock.Left);
            row.Children.Add(num);
            row.Children.Add(new TextBlock { Text = Terms.T(steps[i]), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            d.AddElement(row);
        }
        d.AddText(L("1 と 2 は「始める」で自動で行います。途中でやめたくなったら、上部の「中止」で取り込む前の状態に戻せます。"), dim: true)
            .Margin = new Thickness(0, 8, 0, 0);
        if (!await ShowDialogAsync(d)) return;

        if (!await RunOp(L("フェッチ"), () => Repo.ExecAsync("fetch", remote))) return;
        if (_refs.CurrentBranch != head)
        {
            await CheckoutPullRequestAsync(pr);
            if (_refs.CurrentBranch != head) return;   // 切り替えなかった (未コミットの変更で止めた など)
        }
        // 手元のブランチが GitHub より古ければ先に最新にする (古いまま取り込むとプッシュで拒否される)
        if (_refs.Current is { Upstream: not null, Behind: > 0 } && !await RunOp(L("プル"), () => Repo.PullAsync(false, PullFastForward.Only))) return;
        _prConflict = pr;
        bool merged = await RunOp(L("マージ"), () => Repo.MergeAsync($"{remote}/{@base}", MergeMode.Default));
        ShowChanges();
        if (merged && _state == RepoState.Normal) OfferPullConflictPush(pr, L("手元ではコンフリクトなく取り込めました"));
    }

    /// <summary>コンフリクトを解決したあと: プッシュしてプルリクエストを更新するよう案内する。</summary>
    private void OfferPullConflictPush(GhItem pr, string what)
    {
        ShowNotice(L($"✓ {what}。プッシュすると {pr.NumberText} が更新され、マージできるようになります"),
            new() { (L("プッシュ"), async () => { await PushAsync(null); _prConflict = null; }) });
    }

    public async Task CheckoutPullRequestAsync(GhItem pr)
    {
        if (pr.Head == null) return;
        var remote = DefaultRemote();
        bool sameRepo = string.Equals(pr.Head.Repo?.FullName, _github?.Repo.FullName, StringComparison.OrdinalIgnoreCase);
        if (sameRepo)
        {
            var branch = pr.Head.Ref;
            if (_refs.Locals.Any(l => l.Name == branch))
                await CheckoutWithConfirmAsync(branch, branch);
            else
                await RunOp(L("チェックアウト"), async () =>
                {
                    await Repo.ExecAsync("fetch", remote, branch);
                    await Repo.CheckoutTrackingAsync($"{remote}/{branch}", branch);
                });
        }
        else
        {
            var local = $"pr-{pr.Number}";
            await RunOp(L("チェックアウト"), async () =>
            {
                await Repo.ExecAsync("fetch", remote, $"+pull/{pr.Number}/head:{local}");
                await Repo.CheckoutAsync(local);
            });
        }
        if (_refs.CurrentBranch != null) Notify(L($"✓ {pr.NumberText} のブランチ {_refs.CurrentBranch} をチェックアウトしました"));
    }

    /// <summary>テスト用: kind = pulls / issues / history (G1 のバッジ確認)。</summary>
    public async Task OpenGitHubForTestAsync(string kind, int? number, string? tab, string? mine)
    {
        await LoadPullBadgesAsync();
        if (tab == "tools")
        {
            // ツールバーの状態表示 (実行中・完了・失敗) を撮る
            SetToolForTest("fetch", ToolPhase.Busy);
            SetToolForTest("pull", ToolPhase.Done);
            SetToolForTest("push", ToolPhase.Fail);
        }
        if (kind == "history") { ShowHistory(); return; }
        bool pulls = kind == "pulls";
        if (pulls) NavPulls.IsChecked = true; else NavIssues.IsChecked = true;
        App.Trace("github: show kind");
        await GitHubPanel.ShowKindAsync(pulls, reload: true);
        App.Trace("github: list loaded");
        if (App.ScreenshotGitHubSort != null) { GitHubPanel.SetSortForTest(App.ScreenshotGitHubSort); await Task.Delay(800); }
        if (mine != null) { GitHubPanel.SelectMineForTest(mine); await Task.Delay(800); }
        if (number is { } n) await GitHubPanel.LoadDetailAsync(n, pulls);
        App.Trace("github: detail loaded");
        if (tab == "comment") GitHubPanel.ExpandCommentForTest();   // コメント欄を開いた状態
        if (tab == "navback")
        {
            // 戻る → 進む → 戻る: 最初の「すべてのコミット」に戻っていることを撮る
            await GoNavAsync(-1); await Task.Delay(400);
            await GoNavAsync(1); await Task.Delay(800);
            await GoNavAsync(-1); await Task.Delay(400);
            App.Trace("nav: " + NavStateForTest);
            return;
        }
        if (tab == "switch")
        {
            // 開いた状態で反対の種類 (PR ⇔ Issue) に切り替える (前の詳細が残らないことの確認)
            await Task.Delay(800);
            if (pulls) NavIssues.IsChecked = true; else NavPulls.IsChecked = true;
            return;
        }
        if (tab == "refresh")
        {
            // 変更ファイルを開いた状態で F5 (タブと選択が保たれることの確認)
            await GitHubPanel.SelectTabForTest("pending");
            await RefreshEverythingAsync();
            await Task.Delay(800);
            return;
        }
        if (tab == "refresh-new")
        {
            // 表示中に GitHub 側でコメントが付いた → 上部の「更新」で、一覧 (コメント数) と表示中の会話に出ることの確認
            await GitHubPanel.AddCommentElsewhereForTestAsync(L("ほかの画面から付けたコメント"));
            await Task.Delay(300);
            await RefreshEverythingAsync();
            await Task.Delay(500);
            await GitHubPanel.ScrollTimelineToEndForTestAsync();
            await Task.Delay(500);
            return;
        }
        if (tab != null) await GitHubPanel.SelectTabForTest(tab);
    }

    public async Task OpenResolveConflictForTestAsync(int number)
    {
        await OpenGitHubForTestAsync("pulls", number, null, null);
        await Task.Delay(500);
        await GitHubPanel.ResolveConflictForTestAsync();
    }

    public async Task OpenMergeForTestAsync(int number)
    {
        await OpenGitHubForTestAsync("pulls", number, null, null);
        await Task.Delay(500);
        await GitHubPanel.MergeForTestAsync();
    }

    public async Task OpenReviewForTestAsync(int number)
    {
        await OpenGitHubForTestAsync("pulls", number, null, null);
        await GitHubPanel.SubmitReviewForTestAsync();
    }

    // ================================================================== G1: ブランチのプルリクエスト

    private Dictionary<string, GhItem> _prByBranch = new();

    /// <summary>オープンな PR を取得し、ブランチ名 → PR を覚える (同じリポジトリのブランチのみ)。サイドバーのオープンな PR / Issue の数も更新する。</summary>
    public async Task LoadPullBadgesAsync()
    {
        if (_github == null) return;
        _ = LoadOpenCountsAsync();
        _ = LoadVisibilityAsync();
        try
        {
            var prs = await (await _github.GetClientAsync()).ListPullsAsync("open");
            _prByBranch = prs
                .Where(p => p.Head != null && string.Equals(p.Head.Repo?.FullName, _github.Repo.FullName, StringComparison.OrdinalIgnoreCase))
                .GroupBy(p => p.Head!.Ref).ToDictionary(g => g.Key, g => g.First());
        }
        catch (GitHubException) { return; } // 未ログインなど: バッジは出さない
        BuildSidebar();
        ApplyPrBadges();
    }

    /// <summary>サイドバーの「プルリクエスト」「Issue」に、オープンなものの数を出す (ローカル変更の数と同じ形)。</summary>
    private async Task LoadOpenCountsAsync()
    {
        if (_github == null) return;
        int? pulls = null, issues = null;
        try
        {
            var client = await _github.GetClientAsync();
            var c = await client.OpenCountsAsync((true, ""), (false, ""));
            pulls = c[0];
            issues = c[1];
        }
        catch (GitHubException) { }   // 未ログインなど: 数は出さない
        catch (System.Net.Http.HttpRequestException) { }
        SetCountBadge(PullsBadge, PullsCount, RailPullsBadge, RailPullsCount, pulls);
        SetCountBadge(IssuesBadge, IssuesCount, RailIssuesBadge, RailIssuesCount, issues);
    }

    /// <summary>リポジトリ名の後ろに、GitHub での公開状態のアイコン (公開 / 非公開 / 組織内) を出す。</summary>
    private async Task LoadVisibilityAsync()
    {
        if (_github == null) return;
        GhRepo info;
        try { info = _ghRepoInfo = await (await _github.GetClientAsync()).GetRepoAsync(); }
        catch (GitHubException) { return; }   // 未ログインなど: 出さない
        catch (System.Net.Http.HttpRequestException) { return; }
        var (glyph, text) = info.VisibilityKind switch
        {
            "private" => ("", L("非公開 (Private): 招待した人だけが見られます")),
            "internal" => ("", L("組織内 (Internal): 組織のメンバーだけが見られます")),
            _ => ("", L("公開 (Public): 誰でも見られます")),
        };
        VisibilityIcon.Text = glyph;
        VisibilityBadge.ToolTip = $"{_github.Repo.FullName}\n{text}";
        VisibilityBadge.Visibility = Visibility.Visible;
        await UpdateForkBarAsync(force: true);
    }

    /// <summary>テスト用: 公開状態のアイコンの文字。</summary>
    public string? VisibilityGlyphForTest => VisibilityBadge.Visibility == Visibility.Visible ? VisibilityIcon.Text : null;

    private static void SetCountBadge(Border badge, TextBlock text, Border rail, TextBlock railText, int? n)
    {
        var vis = n is > 0 ? Visibility.Visible : Visibility.Collapsed;
        text.Text = n?.ToString(CultureInfo.InvariantCulture) ?? "";
        railText.Text = n is > 99 ? "99+" : n?.ToString(CultureInfo.InvariantCulture) ?? "";
        badge.Visibility = vis;
        rail.Visibility = vis;
    }

    private GhItem? PrForBranch(BranchInfo b) =>
        _prByBranch.TryGetValue(b.Kind == RefKind.RemoteBranch ? b.ShortName : b.Name, out var pr) ? pr : null;

    /// <summary>コミット一覧のブランチのバッジの横に PR の番号を付ける。</summary>
    private void ApplyPrBadges()
    {
        bool changed = false;
        foreach (var c in _commits)
        {
            if (c.Refs.RemoveAll(r => r.Kind == RefKind.PullRequest) > 0) changed = true;
            if (_prByBranch.Count == 0 || c.Refs.Count == 0) continue;
            var added = new HashSet<int>();
            for (int i = 0; i < c.Refs.Count; i++)
            {
                var r = c.Refs[i];
                if (r.Kind is not (RefKind.LocalBranch or RefKind.RemoteBranch)) continue;
                var name = r.Kind == RefKind.RemoteBranch
                    ? _refs.RemoteNames.Where(rn => r.Name.StartsWith(rn + "/", StringComparison.Ordinal)).Select(rn => r.Name[(rn.Length + 1)..]).FirstOrDefault() ?? r.Name
                    : r.Name;
                if (!_prByBranch.TryGetValue(name, out var pr) || !added.Add(pr.Number)) continue;
                c.Refs.Insert(++i, new RefBadge(pr.NumberText, RefKind.PullRequest)
                {
                    Number = pr.Number,
                    ToolTipText = Terms.T(L($"プルリクエスト {pr.NumberText} {pr.Title}\nクリックで開く")),
                });
                changed = true;
            }
        }
        if (changed) CommitList.Items.Refresh();
    }

    private async void OnBadgeClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RefBadge { Kind: RefKind.PullRequest } r })
        {
            e.Handled = true;
            await OpenPullRequestAsync(r.Number);
        }
    }

    private async void OnNodePrClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SidebarNode { PrNumber: { } n } })
        {
            e.Handled = true;
            await OpenPullRequestAsync(n);
        }
    }

    public async Task OpenPullRequestAsync(int number)
    {
        if (_github == null) return;
        NavPulls.IsChecked = true;
        await GitHubPanel.OpenNumberAsync(number, pull: true);
    }

    /// <summary>WebView2 は WPF の上に描画されるので、クイック起動を出す間は隠す。</summary>
    public void SetWebHidden(bool hidden)
    {
        GitHubPanel.SetWebHidden(hidden);
        FilesPanel.SetWebHidden(hidden);
        CommitDiff.SetWebHidden(hidden);
        ChangesDiff.SetWebHidden(hidden);
    }



    // ================================================================== 分岐の解決

    private string RemoteOfUpstream(string upstream) =>
        _refs.RemoteNames.Where(rn => upstream.StartsWith(rn + "/", StringComparison.Ordinal)).OrderByDescending(rn => rn.Length).FirstOrDefault()
        ?? upstream.Split('/')[0];

    /// <summary>
    /// 現在のブランチと追跡先が分岐しているときに、原因を調べて解決方法を選んでもらう。
    /// 最新の状態をフェッチしてから、両側のコミットを並べて表示する。
    /// </summary>
    public async Task ResolveDivergenceAsync()
    {
        var cur = _refs.Current;
        if (cur?.Upstream == null)
        {
            MessageDialog.Show(Owner, L("分岐の解決"), L("現在のブランチに追跡先 (上流ブランチ) が設定されていません。"));
            return;
        }
        var upstream = cur.Upstream;
        var remote = RemoteOfUpstream(upstream);
        if (_state != RepoState.Normal)
        {
            MessageDialog.Show(Owner, L("分岐の解決"), L("マージやリベースの途中です。先に完了するか中止してください。"));
            return;
        }

        SetStatus(L($"{upstream} の最新の状態を確認しています…"), busy: true);
        var fr = await Repo.FetchBranchQuietAsync(remote, upstream[(remote.Length + 1)..]);
        SetStatus(fr.Ok ? L($"✓ {upstream} の最新の状態を確認しました") : L("⚠ フェッチできなかったため、前回フェッチした時点の情報で調べます"),
            busy: false, error: !fr.Ok);
        await RefreshAllAsync();

        var info = await Repo.AnalyzeDivergenceAsync(cur.Name, upstream, remote);
        if (info == null) { MessageDialog.Show(Owner, L("分岐の解決"), L("ブランチの状態を調べられませんでした。")); return; }

        if (!info.IsDiverged)
        {
            if (info.RemoteCommits.Count > 0)
            {
                if (PromptDialog.Confirm(Owner, L("分岐の解決"),
                        L($"分岐はしていません。リモートが {info.RemoteCommits.Count} 件進んでいるだけなので、そのままプルで取り込めます (fast-forward)。"), L("プルする")))
                    await RunOp(L("プル"), () => Repo.PullAsync(false, PullFastForward.Only));
            }
            else if (info.LocalCommits.Count > 0)
            {
                if (PromptDialog.Confirm(Owner, L("分岐の解決"),
                        L($"分岐はしていません。手元の {info.LocalCommits.Count} 件のコミットを、そのままプッシュできます。"), L("プッシュへ")))
                    await PushAsync(null);
            }
            else MessageDialog.Show(Owner, L("分岐の解決"), L($"手元の {cur.Name} と {upstream} は同じ状態です。"));
            return;
        }

        var d = new DivergenceDialog(Owner, info, ChangeCount, AppSettings.PullRebase);
        if (!await ShowDialogAsync(d)) return;

        var commands = d.BuildCommands();
        var action = d.Action;
        bool makeBackup = d.Backup;
        string? backup = null; // 退避 (スタッシュ) の SHA
        bool stashed = false, pushed = false;
        bool ok = await RunOp(L("分岐の解決"), async () =>
        {
            if (makeBackup) backup = await Repo.CreateBackupStashAsync(cur.Name, info.LocalSha, L("分岐の解決の前"));
            foreach (var c in commands)
            {
                if (c[0] == "stash" && c[1] == "push")
                {
                    // 退避するものがないと stash push は何も積まずに成功する (サブモジュールの中だけの変更など)。
                    // そのまま pop すると、前からあった別のスタッシュや直前の「Edamichi 退避」を取り出して消してしまう
                    var before = await Repo.StashTopAsync();
                    await Repo.ExecAsync(c);
                    stashed = await Repo.StashTopAsync() != before;
                    continue;
                }
                if (c[0] == "stash" && c[1] == "pop")
                {
                    if (!stashed) continue;
                    await Repo.ExecAsync(c);
                    stashed = false;
                    continue;
                }
                await Repo.ExecAsync(c);
                if (c[0] == "push") pushed = true;
            }
        });

        var undo = new List<(string, Func<Task>)>();
        if (backup != null && !pushed)
            undo.Add((L("元に戻す"), () => UndoToBackupAsync(backup)));

        if (ok)
        {
            var msg = action switch
            {
                DivergenceAction.Merge => L($"{upstream} をマージで取り込みました。プッシュできます"),
                DivergenceAction.Rebase => L($"{upstream} の先頭に付け替えました。プッシュできます"),
                DivergenceAction.Replant => L($"{upstream} の上に {d.SelectedLocalOldestFirst.Count} 件のコミットを載せ直しました") +
                                            (d.SelectedLocalOldestFirst.Count > 0 ? L("。通常のプッシュで送れます") : ""),
                DivergenceAction.MatchRemote => L($"{upstream} と同じ状態にしました"),
                _ => L($"{upstream} を手元の内容で上書きしました"),
            };
            if (backup != null) msg += L($" (今までの状態はスタッシュの「{GitRepo.BackupPrefix} {cur.Name} @ {info.LocalSha[..8]}」に退避しています)");
            var actions = new List<(string, Func<Task>)>();
            if (action is DivergenceAction.Merge or DivergenceAction.Rebase || (action == DivergenceAction.Replant && d.SelectedLocalOldestFirst.Count > 0))
                actions.Add((L("プッシュ"), () => PushAsync(null)));
            actions.AddRange(undo);
            ShowNotice("✓ " + msg, actions);
        }
        else
        {
            // 途中で止まった: 状況に応じて「コンフリクトを解決 / 退避した変更を戻す / 元に戻す」を足す
            if (stashed) AddStatusAction(L("退避した変更を戻す"), async () => { ClearError(); await PopLatestStashAsync(); }, primary: true,
                tip: L("実行前に一時退避 (スタッシュ) した、コミットしていない変更を戻します"));
            if (backup != null && !pushed) AddStatusAction(L("元に戻す"), async () => { ClearError(); await UndoToBackupAsync(backup); }, primary: true,
                tip: L("途中の操作を中止して、実行前の状態 (スタッシュの「Edamichi 退避」) に戻します"));
        }
    }

    /// <summary>
    /// 「Edamichi 退避」(スタッシュ) に記録した状態に、現在のブランチを戻す。
    /// 退避コミットの 1 番目の親 (^1) が記録したブランチの先端。途中のマージ・リベース・チェリーピックは中止する。
    /// </summary>
    private async Task UndoToBackupAsync(string backupStashSha)
    {
        var tip = backupStashSha + "^1";
        if (!PromptDialog.Confirm(Owner, L("元に戻す"),
                L($"現在のブランチ ({_refs.CurrentBranch ?? "HEAD"}) を、退避したときの状態に戻します。\nこの操作のあとに行った、コミットしていない変更は失われます。"), L("元に戻す"), danger: true))
            return;
        var st = Repo.GetState();
        await RunOp(L("元に戻す"), async () =>
        {
            if (st != RepoState.Normal) await Repo.AbortAsync(st);
            await Repo.ExecAsync("reset", "--hard", tip);
        });
        if (Repo.GetState() == RepoState.Normal) ShowNotice(L("✓ 退避したときの状態に戻しました (スタッシュの「Edamichi 退避」はそのまま残しています)"), new());
    }

    /// <summary>ステータスバーにお知らせ (成功・案内) とボタンを出す。次の操作で消える。</summary>
    private void ShowNotice(string message, List<(string Label, Func<Task> Action)> actions)
    {
        _statusCmd = null;
        _statusDetail = null;
        StatusBar.Background = (Brush)FindResource("Bg3");
        StatusText.Text = Terms.T(message);
        StatusText.Foreground = (Brush)FindResource("Text");
        StatusText.FontFamily = (FontFamily)FindResource("UiFont");
        StatusText.ToolTip = null;
        _spin.Stop();
        Spinner.Visibility = Visibility.Collapsed;
        StatusActions.Children.Clear();
        foreach (var (text, action) in actions)
            AddStatusAction(text, async () => { ClearError(); await action(); }, primary: true);
        AddStatusAction("×", () => { ClearError(); return Task.CompletedTask; }, primary: false, tip: L("閉じる"));
    }

    public Task OpenDivergenceForTestAsync() => ResolveDivergenceAsync();


    /// <summary>テスト用: 設定されているとダイアログを表示せず、内容を整えてからこのフックに渡す (前面に出さない)。</summary>
    public Action<Window>? DialogTestHook { get; set; }

    /// <summary>ダイアログを表示する (テスト時はフックに渡す)。GitHub 画面からも使う。</summary>
    public async Task<bool> ShowDialogAsync(Window d, Action? onShown = null)
    {
        if (DialogTestHook is { } hook)
        {
            DialogTestHook = null;
            onShown?.Invoke();
            await Task.Delay(1500); // 非同期の確認 (コンフリクト予測など) を待つ
            hook(d);
            return App.TestRunDialog; // --run-dialog: 既定の選択のまま「実行」したことにする
        }
        // 表示されたら読み込みを始める (プル・取り込み・取り消しのプレビュー、コンフリクトの予測など)。
        // ここで呼ばないと、テスト以外ではプレビューが空のままになる
        if (onShown != null) d.Loaded += (_, _) => onShown();
        return d.ShowDialog() == true;
    }


    private Task CherryPickAsync(CommitInfo c) =>
        RunOp(L("チェリーピック"), () => Repo.CherryPickAsync(c.Sha));

    private async Task ResetAsync(CommitInfo c, string mode)
    {
        var d = new PromptDialog(Owner, L("リセット"), L("リセット"), danger: mode == "hard");
        d.AddText(L($"'{_refs.CurrentBranch ?? "HEAD"}' を {c.ShortSha} 「{c.Subject}」 までリセットします。"));
        var sel = d.AddRadios(new[]
        {
            ("soft", L("コミットだけを取り消し、変更はステージに残します")),
            ("mixed", L("コミットとステージを取り消し、変更は作業ツリーに残します")),
            ("hard", L("コミット・ステージ・作業ツリーの変更をすべて破棄します (元に戻せません)")),
        }, mode switch { "soft" => 0, "hard" => 2, _ => 1 });
        if (d.ShowDialog() != true) return;
        var m = sel() switch { 0 => "soft", 2 => "hard", _ => "mixed" };
        if (m == "hard" && ChangeCount > 0 &&
            !PromptDialog.Confirm(Owner, L("リセット (hard)"), L("コミットされていない変更がすべて失われます。続行しますか？"), L("破棄してリセット"), danger: true))
            return;
        await RunOp(L("リセット"), () => Repo.ResetAsync(c.Sha, m));
    }

    private async Task CheckoutDetachedAsync(string rev)
    {
        var label = rev.Length == 40 ? rev[..8] : rev;
        if (!PromptDialog.Confirm(Owner, L("チェックアウト"), L($"'{label}' をチェックアウトします。\nHEAD がブランチから切り離された状態になります。"), L("チェックアウト"))) return;
        await CheckoutWithConfirmAsync(rev, rev);
    }

    private async Task CheckoutRemoteAsync(BranchInfo remote)
    {
        var local = _refs.Locals.FirstOrDefault(l => l.Upstream == remote.Name) ?? _refs.Locals.FirstOrDefault(l => l.Name == remote.ShortName);
        if (local != null)
        {
            if (local.IsCurrent) return;
            await CheckoutWithConfirmAsync(local.Name, local.Name);
            return;
        }
        var d = new PromptDialog(Owner, L("リモートブランチをチェックアウト"), L("チェックアウト"));
        d.AddText(L($"'{remote.Name}' を追跡するローカルブランチを作成します。"));
        var name = d.AddTextBox(L("ローカルブランチ名"), remote.ShortName, null, ValidateRefName);
        if (d.ShowDialog() != true) return;
        var n = name.Text.Trim();
        await CheckoutWithConfirmAsync(n, "-b", n, "--track", remote.Name);
    }

    private async Task RenameBranchAsync(BranchInfo b)
    {
        var d = new PromptDialog(Owner, L("ブランチ名を変更"), L("変更"));
        var name = d.AddTextBox(L("新しい名前"), b.Name, null, ValidateRefName);
        if (d.ShowDialog() != true) return;
        var n = name.Text.Trim();
        if (n != b.Name) await RunOp(L("ブランチ名を変更"), () => Repo.RenameBranchAsync(b.Name, n));
    }

    private async Task DeleteBranchAsync(BranchInfo b)
    {
        var d = new PromptDialog(Owner, L("ブランチを削除"), L("削除"), danger: true);
        d.AddText(L($"ローカルブランチ '{b.Name}' を削除します。"));
        var force = d.AddCheckBox(L("マージされていなくても削除する (-D)"), false);
        string? remoteName = null;
        CheckBox? alsoRemote = null;
        if (b.Upstream != null && _refs.Remotes.Any(r => r.Name == b.Upstream))
        {
            remoteName = b.Upstream;
            alsoRemote = d.AddCheckBox(L($"リモートブランチ '{b.Upstream}' も削除する"), false);
        }
        if (d.ShowDialog() != true) return;
        if (await RunOp(L("ブランチを削除"), () => Repo.DeleteBranchAsync(b.Name, force.IsChecked == true)) && alsoRemote?.IsChecked == true)
        {
            var rb = _refs.Remotes.First(r => r.Name == remoteName);
            await RunOp(L("リモートブランチを削除"), () => Repo.DeleteRemoteBranchAsync(rb.Remote!, rb.ShortName));
        }
    }

    private async Task DeleteRemoteBranchAsync(BranchInfo b)
    {
        if (!PromptDialog.Confirm(Owner, L("リモートブランチを削除"), L($"リモート '{b.Remote}' からブランチ '{b.ShortName}' を削除します。\n他の人にも影響します。"), L("削除"), danger: true))
            return;
        await RunOp(L("リモートブランチを削除"), () => Repo.DeleteRemoteBranchAsync(b.Remote!, b.ShortName));
    }

    private void OnExplorer(object sender, RoutedEventArgs e) => StartProcess("explorer.exe", Repo.Root);

    private void OnTerminal(object sender, RoutedEventArgs e)
    {
        var wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
        if (File.Exists(wt))
        {
            StartProcess(wt, $"-d \"{Repo.Root}\"");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("powershell.exe", "-NoExit") { WorkingDirectory = Repo.Root, UseShellExecute = true });
        }
        catch (Exception ex) { MessageDialog.Show(Owner, L("ターミナル"), ex.Message); }
    }

    // ---- 状態バナー
    private void UpdateBanner()
    {
        int conflicts = _unstaged.Count(f => f.IsConflict);
        if (_state == RepoState.Normal && conflicts == 0) { Banner.Visibility = Visibility.Collapsed; return; }
        Banner.Visibility = Visibility.Visible;
        var what = _state switch
        {
            RepoState.Merging => L($"マージ中です ({Repo.GetIncomingName() ?? "MERGE_HEAD"} → {_refs.CurrentBranch ?? "HEAD"})。"),
            RepoState.Rebasing => L($"リベース中です ({Repo.GetIncomingName() ?? L("ブランチ")} を付け替え中)。"),
            RepoState.CherryPicking => L("チェリーピック中です。"),
            RepoState.Reverting => L("リバート中です。"),
            _ => L("変更を取り込んだときにコンフリクトが発生しました。"),
        };
        var next = conflicts > 0
            ? L($"コンフリクトが {conflicts} ファイルあります。ファイルごとに使う内容を選んで解決してください。")
            : _state == RepoState.Merging ? L("すべてのコンフリクトを解決しました。「マージをコミット」で完了します。")
            : L("すべてのコンフリクトを解決しました。「続行」で次へ進みます。");
        BannerText.Text = Terms.T(what + " " + next);
        BannerShowConflicts.Visibility = conflicts > 0 ? Visibility.Visible : Visibility.Collapsed;
        BannerContinue.Visibility = _state == RepoState.Normal ? Visibility.Collapsed : Visibility.Visible;
        BannerAbort.Visibility = _state == RepoState.Normal ? Visibility.Collapsed : Visibility.Visible;
        BannerContinue.IsEnabled = conflicts == 0;
        BannerContinue.Content = Terms.T(_state == RepoState.Merging ? L("マージをコミット") : L("続行"));
        BannerContinue.ToolTip = conflicts > 0 ? Terms.T(L("先にすべてのコンフリクトを解決してください")) : null;
    }

    private async void OnContinueOp(object sender, RoutedEventArgs e)
    {
        if (_unstaged.Any(f => f.Status == 'U'))
        {
            MessageDialog.Show(Owner, L("続行"), L("未解決のコンフリクトがあります。解決してからステージしてください。"));
            ShowChanges();
            return;
        }
        var st = _state;
        if (await RunOp(L("続行"), () => Repo.ContinueAsync(st)) && _state == RepoState.Normal
            && _prConflict is { } pr && _refs.CurrentBranch == pr.Head?.Ref)
            OfferPullConflictPush(pr, L("コンフリクトを解決しました"));
    }

    private async void OnAbortOp(object sender, RoutedEventArgs e)
    {
        var st = _state;
        if (!PromptDialog.Confirm(Owner, L("中止"), L("進行中の操作を中止して、開始前の状態に戻します。"), L("中止する"), danger: true)) return;
        await RunOp(L("中止"), () => Repo.AbortAsync(st));
    }

    // ================================================================== 共通

    /// <summary>変更系の操作を実行し、失敗したらステータスバーにエラーと解決ボタンを出す。完了後に再読込。</summary>
    private async Task<bool> RunOp(string label, Func<Task> op, bool full = true)
    {
        if (_busy) return false;
        _busy = true;
        bool ok = false;
        var tool = ToolFor(label);
        SetTool(tool, ToolPhase.Busy, Terms.T(L($"{label}しています…")));
        string? fail = null;
        string? clobbered = null;   // フェッチでタグが拒否された (would clobber existing tag) ときの出力
        string? tooLarge = null;    // プッシュが容量の上限で拒否された (GH001: Large files detected) ときの出力
        bool multiUpstream = false; // プルの取り込み元 (上流) が複数設定されている (Cannot fast-forward to multiple branches など)
        try
        {
            await op();
            ok = true;
        }
        catch (GitException ex)
        {
            var output = ex.Result.Message;
            fail = Explain(output) ?? FirstLine(ex.Message);
            ShowError(label, fail, output, SuggestFixes(output).ToList(), ex.Command);
            if (TagClobber.IsClobber(output)) clobbered = output;
            if (LargeFilePush.IsRejected(output)) tooLarge = output;
            if (MultipleUpstream.IsMultiple(output)) multiUpstream = true;
        }
        catch (Exception ex)
        {
            fail = ex.Message;
            ShowError(label, ex.Message, ex.ToString(), new());
        }
        finally
        {
            _busy = false;
        }
        SetTool(tool, ok ? ToolPhase.Done : ToolPhase.Fail, ok ? Terms.T(L($"✓ {label}しました")) : Terms.T(L($"✗ {label}に失敗しました — {fail}")));
        if (full) await RefreshAllAsync();
        else await RefreshStatusAsync();
        if (!ok && _unstaged.Any(f => f.IsConflict)) OpenFirstConflict();
        // タグの食い違い: 考えられる原因を説明して、リモートのタグで置き換えるかをその場で聞く
        if (clobbered != null) await ResolveTagClobberAsync(clobbered);
        // 容量の上限を超えるファイル: どのファイルかを示して、Git LFS に移す / コミットから外すかをその場で聞く
        if (tooLarge != null) await ResolveLargeFilesAsync(tooLarge);
        // 取り込み元が複数: 原因を説明して、取り込むブランチを 1 つ選んでもらう
        if (multiUpstream) await ResolveMultipleUpstreamAsync();
        return ok;
    }

    // ---- ステータスバーの右クリック: 実行したコマンドとメッセージをコピー

    /// <summary>ステータスバーに出しているもののコマンド (git … / gh …) と、git の出力などの詳細。</summary>
    private string? _statusCmd, _statusDetail;

    private void OnStatusBarMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = StatusBar.ContextMenu!;
        menu.Items.Clear();
        var text = StatusText.Text.Trim();
        var detail = _statusDetail != null && _statusDetail != text ? _statusDetail : null;
        var message = detail != null ? text + Environment.NewLine + Environment.NewLine + detail : text;
        void Item(string header, string? value, string? tip = null)
        {
            var mi = new MenuItem { Header = Terms.T(header), IsEnabled = !string.IsNullOrWhiteSpace(value), ToolTip = tip };
            mi.Click += (_, _) => CopyMenu.Copy(value ?? "");
            menu.Items.Add(mi);
        }
        Item(L("実行したコマンドをコピー"), _statusCmd, _statusCmd);
        Item(L("メッセージをコピー"), message.Trim().Length > 0 ? message : null);
        Item(L("コマンドとメッセージをコピー"), _statusCmd != null && text.Length > 0 ? "$ " + _statusCmd + Environment.NewLine + message : null);
        if (menu.Items.Cast<MenuItem>().All(m => !m.IsEnabled)) e.Handled = true;
    }

    // ---- ステータスバーのエラー表示

    /// <summary>失敗をステータスバーに赤で表示し、「詳細」と解決のためのボタンを並べる (モーダルにしない)。</summary>
    private void ShowError(string label, string message, string? details, List<(string Label, Func<Task> Action)> fixes, string? command = null)
    {
        _statusCmd = command;
        _statusDetail = details?.Trim();
        StatusBar.Background = (Brush)FindResource("Banner.Error");
        StatusText.Text = Terms.T(L($"✗ {label}に失敗しました — {message}"));
        StatusText.Foreground = (Brush)FindResource("St.Deleted");
        StatusText.FontFamily = (FontFamily)FindResource("UiFont");
        StatusText.ToolTip = details;
        _spin.Stop();
        Spinner.Visibility = Visibility.Collapsed;

        StatusActions.Children.Clear();
        if (!string.IsNullOrWhiteSpace(details))
            AddStatusAction(L("詳細"), () => { MessageDialog.Show(Owner, label + L("に失敗しました"), message, details); return Task.CompletedTask; }, primary: false);
        foreach (var (text, action) in fixes)
            AddStatusAction(text, async () => { ClearError(); await action(); }, primary: true);
        AddStatusAction("×", () => { ClearError(); return Task.CompletedTask; }, primary: false, tip: L("閉じる"));
    }

    private void AddStatusAction(string text, Func<Task> action, bool primary, string? tip = null)
    {
        var b = new Button
        {
            Content = Terms.T(text),
            Style = (Style)FindResource(primary ? "FlatButton" : "LinkButton"),
            Margin = new Thickness(6, 0, 0, 0),
            Padding = primary ? new Thickness(10, 0, 10, 0) : new Thickness(4, 0, 4, 0),
            FontSize = 11.5,
            ToolTip = tip ?? Terms.Tip(text),
        };
        b.Click += async (_, _) => await action();
        StatusActions.Children.Add(b);
    }

    private void ClearError()
    {
        foreach (var (key, t) in _tools)
            if (t.Phase == ToolPhase.Fail && !t.AutoReset) SetTool(key, ToolPhase.Idle);
        if (StatusActions.Children.Count == 0) return;
        StatusActions.Children.Clear();
        StatusBar.Background = (Brush)FindResource("Bg2");
        StatusText.Foreground = (Brush)FindResource("TextDim");
        StatusText.FontFamily = (FontFamily)FindResource("MonoFont");
        StatusText.ToolTip = null;
    }

    /// <summary>よくある失敗を日本語で説明する (該当しなければ null = git の 1 行目を表示)。</summary>
    private static string? Explain(string output)
    {
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (TagClobber.IsClobber(output))
            return L($"手元のタグとリモートの同じ名前のタグが、別のコミットを指しています ({string.Join(", ", TagClobber.Parse(output).Select(t => t.Name))})");
        if (LargeFilePush.IsRejected(output))
        {
            var bigNames = string.Join(", ", LargeFilePush.Parse(output).Select(f => System.IO.Path.GetFileName(f.Path)));
            return bigNames.Length > 0
                ? L($"容量の上限を超えるファイルがあるため、プッシュが拒否されました ({bigNames})")
                : L("容量の上限を超えるファイルがあるため、プッシュが拒否されました");
        }
        if (MultipleUpstream.IsMultiple(output))
            return L("このブランチには、プルで取り込むリモートブランチ (上流) が複数設定されています。「取り込み元を 1 つにする」で選んでください");
        if (Has("rejected") && (Has("fetch first") || Has("non-fast-forward") || Has("Updates were rejected")))
            return L("リモートに手元にないコミットがあるため拒否されました。先にプルしてください");
        if (Has("Not possible to fast-forward") || Has("Diverging branches") || Has("divergent branches"))
            return L("ブランチが分岐しているため fast-forward できません。「分岐を解決」で原因と対応を確認できます");
        if (Has("failed to remove") && (Has("Invalid argument") || Has("Permission denied") || Has("Device or resource busy")))
            return L("使用中のファイルを消せませんでした。そのファイルを使っているアプリ (実行中の .exe など) を閉じてからやり直してください");
        if (Has("would be overwritten"))
            return L("コミットしていない変更が上書きされるため中止しました。スタッシュかコミットしてください");
        if (Has("cannot pull with rebase") || Has("cannot rebase: You have unstaged changes") || Has("Your index contains uncommitted changes"))
            return L("コミットしていない変更があるため、リベースを始められませんでした。スタッシュかコミットしてください");
        if (Has("has no upstream branch") || Has("no tracking information"))
            return L("上流ブランチが設定されていません");
        if (Has("CONFLICT") || Has("could not apply"))
        {
            int n = System.Text.RegularExpressions.Regex.Matches(output, @"CONFLICT \(").Count;
            return (n > 0 ? L($"{n} 個のファイルで") : "") + L("コンフリクトが発生しました。下のローカル変更で、ファイルごとに使う内容を選んで解決してください");
        }
        if (Has("Authentication failed") || Has("could not read Username"))
            return L("認証に失敗しました。資格情報を確認してください");
        if (Has("Permission denied (publickey)"))
            return L("SSH 鍵での認証に失敗しました");
        // GitHub CLI (gh) のエラー
        if (Has("Name already exists"))
            return L("同じ名前のリポジトリが GitHub にすでにあります。別の名前にするか、「GitHub の既存のリポジトリを使う」を選んでください");
        if (Has("gh auth login") || Has("not logged into"))
            return L("GitHub CLI (gh) にログインしていません。ターミナルで gh auth login を実行してください");
        if (Has("Resource not accessible") || Has("must have admin rights"))
            return L("この所有者 (組織) にリポジトリを作る権限がありません");
        if (Has("Could not resolve host") || Has("unable to access"))
            return L("リモートに接続できません。ネットワークを確認してください");
        return null;
    }

    /// <summary>git の出力から、次にやるとよい操作を推測する。</summary>
    private IEnumerable<(string Label, Func<Task> Action)> SuggestFixes(string output)
    {
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (TagClobber.IsClobber(output))
            yield return (L("タグを置き換える…"), () => ResolveTagClobberAsync(output));
        if (MultipleUpstream.IsMultiple(output))
            yield return (L("取り込み元を 1 つにする…"), ResolveMultipleUpstreamAsync);
        if (Has("rejected") && (Has("fetch first") || Has("non-fast-forward") || Has("Updates were rejected")))
        {
            yield return (L("プルする"), PullAsync);
            yield return (L("分岐を解決…"), ResolveDivergenceAsync);
        }
        if (Has("Not possible to fast-forward") || Has("Diverging branches") || Has("divergent branches"))
        {
            yield return (L("分岐を解決…"), ResolveDivergenceAsync);
            yield return (L("マージでプル"), () => RunOp(L("プル"), () => Repo.PullAsync(false, PullFastForward.Allow)));
        }
        if (Has("would be overwritten") || Has("commit your changes or stash them") || Has("commit or stash them"))
            yield return (L("スタッシュする"), StashAsync);
        if (Has("has no upstream branch") || Has("no tracking information"))
            yield return (L("上流を設定してプッシュ"), () => PushAsync(null));
        if (Has("CONFLICT") || Has("could not apply") || Has("Merge conflict"))
            yield return (L("コンフリクトを解決"), () => { OpenFirstConflict(); return Task.CompletedTask; });
        if (Has("Authentication failed") || Has("could not read Username") || Has("Permission denied"))
            yield return (L("ターミナルで確認"), () => { OnTerminal(this, new RoutedEventArgs()); return Task.CompletedTask; });
    }

    private void SetStatus(string text, bool busy, bool error = false)
    {
        if (busy) ClearError(); // 次の操作が始まったらエラー表示を消す
        else if (StatusActions.Children.Count > 0) return; // エラー表示中は上書きしない
        StatusText.Text = Terms.T(text);
        StatusText.Foreground = (Brush)FindResource(error ? "St.Deleted" : "TextDim");
        if (busy)
        {
            Spinner.Visibility = Visibility.Visible;
            _spin.Begin();
        }
        else
        {
            _spin.Stop();
            Spinner.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>GitHub のリモート (origin があれば origin)。プルリクエストのマージのプレビューで使う。</summary>
    public string GitHubRemoteName => DefaultRemote();

    private string DefaultRemote() =>
        _refs.RemoteNames.Contains("origin") ? "origin" : _refs.RemoteNames.FirstOrDefault() ?? "origin";

    private string FullPath(string rel) => Path.Combine(Repo.Root, rel.Replace('/', '\\'));

    private void RevealInExplorer(string rel)
    {
        var p = FullPath(rel);
        if (File.Exists(p)) StartProcess("explorer.exe", $"/select,\"{p}\"");
        else StartProcess("explorer.exe", Path.GetDirectoryName(p) ?? Repo.Root);
    }

    private void OpenFile(string rel)
    {
        try { Process.Start(new ProcessStartInfo(FullPath(rel)) { UseShellExecute = true }); }
        catch (Exception ex) { MessageDialog.Show(Owner, L("ファイルを開く"), ex.Message); }
    }

    private void StartProcess(string exe, string args)
    {
        try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }); }
        catch (Exception ex) { MessageDialog.Show(Owner, L("起動に失敗しました"), ex.Message); }
    }

    private static void Copy(string text)
    {
        try { Clipboard.SetText(text); } catch { }
    }

    private static string FirstLine(string s)
    {
        var lines = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // "hint:" 行より error/fatal 行を優先
        return lines.FirstOrDefault(l => l.StartsWith("error", StringComparison.Ordinal) || l.StartsWith("fatal", StringComparison.Ordinal) || l.StartsWith("CONFLICT", StringComparison.Ordinal))
               ?? lines.FirstOrDefault() ?? "";
    }

    private static void Add(ItemsControl menu, string header, Func<Task> action, bool? enabled = null, string? gesture = null)
    {
        var mi = new MenuItem { Header = Terms.T(header), ToolTip = Terms.Tip(header), IsEnabled = enabled ?? true, InputGestureText = gesture ?? "" };
        mi.Click += async (_, _) => await action();
        menu.Items.Add(mi);
    }

    private static void Add(ItemsControl menu, string header, Action action, bool? enabled = null)
    {
        var mi = new MenuItem { Header = Terms.T(header), ToolTip = Terms.Tip(header), IsEnabled = enabled ?? true };
        mi.Click += (_, _) => action();
        menu.Items.Add(mi);
    }

    public static T? FindAncestorOf<T>(DependencyObject? d) where T : DependencyObject => FindAncestor<T>(d);

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    // ---- テスト (スクリーンショット) 用
    public void SelectChangeLinesForTest(int count) => ChangesDiff.SelectChangeLinesForTest(count);
    public string? SelectChangeTextForTest(int fromRow, int fromOffset, int toRow, int toOffset, int side) =>
        ChangesDiff.SelectTextForTest(fromRow, fromOffset, toRow, toOffset, side);

    /// <summary>テスト用: 未ステージ (なければステージ済み) の一覧で、パスが path の行を選ぶ。</summary>
    public void SelectChangeForTest(string path)
    {
        var u = _unstaged.FirstOrDefault(f => f.Path == path);
        if (u != null) { StagedList.UnselectAll(); UnstagedList.SelectedItem = u; return; }
        var s = _staged.FirstOrDefault(f => f.Path == path);
        if (s != null) { UnstagedList.UnselectAll(); StagedList.SelectedItem = s; }
    }

    /// <summary>テスト用: n 番目のコンフリクトファイルを選ぶ。</summary>
    public void SelectConflictForTest(int n)
    {
        var f = _unstaged.Where(x => x.IsConflict).Skip(n).FirstOrDefault();
        if (f != null) { ShowChanges(); UnstagedList.SelectedItem = f; }
    }

    /// <summary>テスト用: ダイアログなしでマージする (コンフリクト時の表示の確認)。</summary>
    public Task TryMergeForTestAsync(string rev) => RunOp(L("マージ"), () => Repo.MergeAsync(rev, MergeMode.Default));

    /// <summary>テスト用: ダイアログなしで現在のブランチをプッシュする (拒否時のエラー表示の確認)。</summary>
    public Task TryPushForTestAsync()
    {
        var b = _refs.Current;
        return b == null ? Task.CompletedTask : RunOp(L("プッシュ"), () => Repo.PushAsync(DefaultRemote(), b.Name, false, false));
    }

    public void SelectFirstChangeForTest()
    {
        if (_unstaged.Count > 0) SelectFirstFile(UnstagedList);
        else if (_staged.Count > 0) SelectFirstFile(StagedList);
    }
}
