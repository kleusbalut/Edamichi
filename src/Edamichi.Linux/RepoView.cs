using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Git;
using Edamichi.Graph;
using Edamichi.Linux.Views;
using Edamichi.Views;
using System.Globalization;

namespace Edamichi.Linux;

/// <summary>
/// リポジトリ 1 つの画面 = タブの中身 (Windows 版の RepoView に相当)。
/// 上: ツールバー / 左: ローカル変更・すべてのコミット・ブランチ・リモート・タグ / 右: 履歴 (グラフ付き) とコミットの詳細・差分、またはローカル変更と差分。
/// ローカル変更・コンフリクト・スタッシュ・ブランチとタグ・コミットの操作は RepoView.*.cs に分けてある。
/// git の操作・解析は Edamichi.Core (GitRepo・GraphBuilder・DiffParser) を使い、ここは表示と操作の受け付けだけ。
/// </summary>
public sealed partial class RepoView : UserControl
{
    private const int MaxCommits = 5000;

    private readonly MainWindow _window;
    private readonly GitRepo _repo;
    private RefsSnapshot _refs = new();
    private List<CommitInfo> _commits = new();
    private RepoState _state;
    private double _graphWidth = GraphCell.WidthFor(1);
    private List<FileItem> _unstaged = new(), _staged = new();
    private CommitDetail? _detail;
    private int _detailReq, _diffReq;

    // ツールバー
    private readonly TextBlock _repoName = Palette.Label("Edamichi", 14, Palette.Text, FontWeight.SemiBold);
    private readonly TextBlock _branchText = Palette.Label("", 11.5, Palette.TextDim);
    private readonly Button _fetchBtn, _pullBtn, _pushBtn, _stashBtn, _popBtn, _branchBtn, _mergeBtn, _refreshBtn, _webBtn;

    // 左
    private readonly ListBox _nav = new() { SelectionMode = SelectionMode.Single };
    private readonly ListBox _branches = new() { SelectionMode = SelectionMode.Single };
    private readonly NavItem _navChanges = new(NavKind.Changes), _navHistory = new(NavKind.History), _navFiles = new(NavKind.Files),
        _navPulls = new(NavKind.Pulls), _navIssues = new(NavKind.Issues);

    // 履歴
    private readonly Grid _historyPanel = new() { RowDefinitions = new RowDefinitions("Auto,*,5,320") };
    private readonly FilesPanel _files;
    private readonly ListBox _commitList = new() { SelectionMode = SelectionMode.Single };
    private readonly TextBlock _detailSubject = new() { FontWeight = FontWeight.SemiBold, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Text, Margin = new Thickness(0, 0, 0, 4) };
    private readonly SelectableTextBlock _detailBody = new() { Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
    private readonly SelectableTextBlock _detailSha = new() { FontFamily = Palette.MonoFont, FontSize = 11.5, Foreground = Palette.Text };
    private readonly TextBlock _detailAuthor = new() { FontSize = 12, Foreground = Palette.Accent };
    private readonly TextBlock _detailDate = new() { FontSize = 12, Foreground = Palette.Text };
    private readonly TextBlock _detailParents = new() { FontFamily = Palette.MonoFont, FontSize = 11.5, Foreground = Palette.Accent };
    private readonly TextBlock _detailFilesHeader = Palette.Label("", 11.5, Palette.TextDim);
    private readonly ListBox _commitFiles = new() { SelectionMode = SelectionMode.Single };
    private readonly DiffPanel _commitDiff = new();
    private readonly StackPanel _detailPanel = new() { IsVisible = false };

    // ローカル変更
    private readonly Grid _changesPanel = new() { ColumnDefinitions = new ColumnDefinitions("400,5,*"), IsVisible = false };
    private readonly ListBox _unstagedList = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ListBox _stagedList = new() { SelectionMode = SelectionMode.Multiple };
    private readonly TextBlock _unstagedHeader = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBlock _stagedHeader = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBox _summary = new() { PlaceholderText = Terms.T(L("コミットメッセージ (概要)")) };
    private readonly TextBox _description = new() { PlaceholderText = L("詳細な説明 (任意)"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 84, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _commitBtn = new() { Classes = { "accent" }, MinWidth = 150, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly CheckBox _amend = new() { Content = new TextBlock { Text = Terms.T(L("直前のコミットを修正 (アメンド)")), FontSize = 12 }, VerticalAlignment = VerticalAlignment.Center };
    private readonly DiffPanel _changesDiff = new();
    private readonly ConflictPanel _conflict = new();

    // 状態
    private readonly Border _commitBox = new();
    private readonly Border _commitBoxInList = new() { BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12) };
    private readonly Border _commitBoxBelowDiff = new() { Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12) };
    private readonly Border _banner = new() { Background = Palette.BannerWarn, Padding = new Thickness(12, 6), IsVisible = false };
    private readonly TextBlock _bannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Text };
    private readonly Button _bannerConflicts = new() { Content = Terms.T(L("コンフリクトを解決")), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _bannerContinue = new() { Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _bannerAbort = new() { Content = Terms.T(L("中止")) };
    private readonly TextBlock _statusText = Palette.Label("", 11.5, Palette.TextDim);
    private readonly StackPanel _statusActions = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _countText = Palette.Label("", 11.5, Palette.TextDim);

    public RepoView(MainWindow window, GitRepo repo)
    {
        _window = window;
        _repo = repo;
        _repoName.Text = repo.Name;
        _refresh = new Coalescer(RefreshCoreAsync);
        _statusRefresh = new Coalescer(RefreshStatusCoreAsync);
        _subs = new SubmoduleChanges(repo);
        _files = new FilesPanel(this) { IsVisible = false };
        _githubPanel = new GitHubPanel(this) { IsVisible = false };
        BuildForkRow();
        _fetchBtn = Palette.ToolButton("fetch", Terms.T(L("フェッチ")), Terms.Tip(L("フェッチ")));
        _pullBtn = Palette.ToolButton("pull", Terms.T(L("プル")), Terms.Tip(L("プル")));
        _pushBtn = Palette.ToolButton("push", Terms.T(L("プッシュ")), Terms.Tip(L("プッシュ")));
        _stashBtn = Palette.ToolButton("stash", Terms.T(L("スタッシュ")), Terms.Tip(L("スタッシュ")));
        _popBtn = Palette.ToolButton("pop", Terms.T(L("スタッシュ適用")), Terms.T(L("最新のスタッシュを取り出して作業ツリーに戻します")));
        _branchBtn = Palette.ToolButton("branch", Terms.T(Pick("ブランチ", "Branch")), Terms.T(L("ブランチを作成")));
        _stashBtn.Click += async (_, _) => await StashAsync();
        _popBtn.Click += async (_, _) => await PopLatestStashAsync();
        _branchBtn.Click += async (_, _) => await NewBranchFromSelectionAsync();
        _mergeBtn = Palette.ToolButton("merge", Terms.T(L("マージ")), Terms.T(L("ブランチを取り込む")));
        _refreshBtn = Palette.ToolButton("refresh", L("更新"));
        _webBtn = Palette.ToolButton("web", L("ブラウザ"), Terms.T(L("リポジトリのページをブラウザで開く")));
        _webBtn.Click += async (_, _) => await OpenRemoteWebAsync();
        var openBtn = Palette.ToolButton("open", L("開く"), Terms.T(L("リポジトリを開く")));
        openBtn.Click += async (_, _) => await _window.OpenWithPromptAsync();
        _fetchBtn.Click += async (_, _) => await FetchAsync();
        _pullBtn.Click += async (_, _) => await PullAsync();
        _pushBtn.Click += async (_, _) => await PushAsync(null);
        _mergeBtn.Click += async (_, _) => await IntegrateAsync(null, rebase: false);
        _refreshBtn.Click += async (_, _) => await RefreshEverythingAsync();

        var branchLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new Border { Margin = new Thickness(0, 0, 5, 0), Child = Icons.Create("branch", 11, Palette.StAdded) }, _branchText },
        };
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 220, Margin = new Thickness(16, 0, 12, 0), Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { _repoName, _visibility } }, branchLine, _forkRow } };
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { openBtn, Separator(), _fetchBtn, _pullBtn, _pushBtn, Separator(), _stashBtn, _popBtn, Separator(), _branchBtn, _mergeBtn, Separator(), _webBtn, _refreshBtn },
        };
        var toolbar = new Border
        {
            Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Height = 64,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { title, tools } },
        };

        // ---- 左のサイドバー
        _nav.ItemsSource = NavItems();
        _nav.ItemTemplate = new FuncDataTemplate<NavItem>((n, _) => n == null ? new Panel() : NavRow(n), supportsRecycling: false);
        _nav.SelectionChanged += (_, _) => { if (_nav.SelectedItem is NavItem n) ShowView(n.Kind); };
        _branches.ItemTemplate = new FuncDataTemplate<SideItem>((s, _) => s == null ? new Panel() : SideRow(s), supportsRecycling: false);
        _branches.SelectionChanged += (_, _) => OnBranchSelected();
        _branches.DoubleTapped += async (_, _) => await OnBranchDoubleTapped();
        var sidebar = new DockPanel { Background = Palette.Bg1 };
        var navBorder = new Border { Padding = new Thickness(6, 8, 6, 6), BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Child = _nav };
        DockPanel.SetDock(navBorder, Dock.Top);
        sidebar.Children.Add(navBorder);
        sidebar.Children.Add(new Border { Padding = new Thickness(6, 4, 6, 6), Child = _branches });

        BuildHistoryPanel();
        BuildChangesPanel();

        // ---- 状態のバナー (マージ中など)
        _bannerContinue.Click += async (_, _) => { var st = _state; if (await RunOp(L("続行"), () => _repo.ContinueAsync(st)) && st == RepoState.Merging) OfferPullConflictPush(L("コンフリクトを解決しました")); };
        _bannerAbort.Click += async (_, _) => await AbortAsync();
        _bannerConflicts.Click += (_, _) => OpenFirstConflict();
        var bannerButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), Children = { _bannerConflicts, _bannerContinue, _bannerAbort } };
        var bannerDock = new DockPanel();
        DockPanel.SetDock(bannerButtons, Dock.Right);
        bannerDock.Children.Add(bannerButtons);
        bannerDock.Children.Add(_bannerText);
        _banner.Child = bannerDock;

        var main = new Grid();
        main.Children.Add(_historyPanel);
        main.Children.Add(_changesPanel);
        main.Children.Add(_files);
        main.Children.Add(_githubPanel);
        var mainDock = new DockPanel();
        DockPanel.SetDock(_banner, Dock.Top);
        mainDock.Children.Add(_banner);
        mainDock.Children.Add(main);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("240,1,*") };
        body.Children.Add(sidebar);
        var line = new Border { Background = Palette.BorderBrush };
        Grid.SetColumn(line, 1);
        body.Children.Add(line);
        Grid.SetColumn(mainDock, 2);
        body.Children.Add(mainDock);

        var statusDock = new DockPanel();
        DockPanel.SetDock(_countText, Dock.Right);
        statusDock.Children.Add(_countText);
        statusDock.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _statusText, _statusActions } });
        var statusBar = new Border
        {
            Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Height = 26,
            Padding = new Thickness(12, 0), Child = statusDock,
        };

        var root = new DockPanel();
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(statusBar, Dock.Bottom);
        root.Children.Add(toolbar);
        root.Children.Add(statusBar);
        root.Children.Add(body);
        Content = root;

        WireNavigation();
        UpdateToolbar();
        _autoFetch.Tick += async (_, _) => await AutoFetchAsync();
        ApplySettings();
    }

    private static Control Separator() => new Border { Width = 1, Background = Palette.BorderBrush, Margin = new Thickness(8, 14) };

    // ------------------------------------------------------------------ 画面の組み立て

    private void BuildHistoryPanel()
    {
        // 列の見出し (Windows 版と同じ: グラフ / メッセージ・作者・日時・SHA)
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,140,142,80"), Height = 28 };
        void Head(string text, int col)
        {
            var t = Palette.Label(text, 11.5, Palette.TextDim);
            t.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(t, col);
            header.Children.Add(t);
        }
        Head(Terms.T(L("グラフ / メッセージ")), 0);
        BuildSearch(header);
        Head(L("作者"), 1);
        Head(L("日時"), 2);
        Head("SHA", 3);
        var headerBorder = new Border { Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
        _historyPanel.Children.Add(headerBorder);

        _commitList.ItemTemplate = new FuncDataTemplate<CommitInfo>((c, _) => c == null ? new Panel() : CommitRow(c), supportsRecycling: false);
        _commitList.SelectionChanged += async (_, _) => await OnCommitSelectedAsync();
        Grid.SetRow(_commitList, 1);
        _historyPanel.Children.Add(_commitList);

        var split = new GridSplitter { Background = Palette.Bg1, ResizeDirection = GridResizeDirection.Rows };
        Grid.SetRow(split, 2);
        _historyPanel.Children.Add(split);

        // コミットの詳細 (情報 + 変更ファイル / 差分)
        var info = new Grid { ColumnDefinitions = new ColumnDefinitions("52,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
        void InfoRow(int row, string label, Control value)
        {
            var l = Palette.Label(label, 11.5, Palette.TextDim);
            l.Margin = new Thickness(0, 1);
            Grid.SetRow(l, row);
            info.Children.Add(l);
            value.Margin = new Thickness(0, 1);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            info.Children.Add(value);
        }
        InfoRow(0, "SHA", _detailSha);
        InfoRow(1, L("作者"), _detailAuthor);
        InfoRow(2, L("日時"), _detailDate);
        InfoRow(3, L("親"), _detailParents);
        _detailPanel.Children.Add(_detailSubject);
        _detailPanel.Children.Add(_detailBody);
        _detailPanel.Children.Add(info);

        var detailInfo = new DockPanel { Background = Palette.Bg1 };
        var infoScroll = new ScrollViewer { MaxHeight = 190, Content = new Border { Padding = new Thickness(12, 10, 12, 6), Child = _detailPanel } };
        DockPanel.SetDock(infoScroll, Dock.Top);
        detailInfo.Children.Add(infoScroll);
        var filesHeader = Palette.SectionHeader(_detailFilesHeader);
        DockPanel.SetDock(filesHeader, Dock.Top);
        detailInfo.Children.Add(filesHeader);
        _commitFiles.ItemTemplate = FileTemplate();
        _commitFiles.AddHandler(KeyDownEvent, (_, e) => { if (HandleFolderKey(_commitFiles, e.Key)) e.Handled = true; }, RoutingStrategies.Tunnel);
        LazyMenu(_commitFiles, CommitFileMenu);
        _commitFiles.SelectionChanged += async (_, _) => await OnCommitFileSelectedAsync();
        detailInfo.Children.Add(_commitFiles);

        var detail = new Grid { ColumnDefinitions = new ColumnDefinitions("380,5,*") };
        detail.Children.Add(detailInfo);
        var vsplit = new GridSplitter { Background = Palette.Bg1, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(vsplit, 1);
        detail.Children.Add(vsplit);
        Grid.SetColumn(_commitDiff, 2);
        detail.Children.Add(_commitDiff);
        Grid.SetRow(detail, 3);
        _historyPanel.Children.Add(detail);
    }

    private void BuildChangesPanel()
    {
        var stageAll = LinkButton(Terms.T(L("すべてステージ")) + " ↓");
        stageAll.Click += async (_, _) => await StageAllAsync();
        var unstageAll = LinkButton(Terms.T(L("すべて戻す")) + " ↑");
        unstageAll.Click += async (_, _) => await UnstageAllAsync();

        Border ListHeader(TextBlock text, Button action)
        {
            var d = new DockPanel();
            DockPanel.SetDock(action, Dock.Right);
            d.Children.Add(action);
            d.Children.Add(text);
            return new Border { Background = Palette.Bg2, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 2, 8, 2), Height = 30, Child = d };
        }

        foreach (var list in new[] { _unstagedList, _stagedList })
        {
            list.ItemTemplate = FileTemplate();
            WireChangeList(list);
        }

        _commitBtn.Click += async (_, _) => await CommitAsync();
        _summary.AddHandler(KeyDownEvent, OnCommitBoxKey, RoutingStrategies.Tunnel);
        _description.AddHandler(KeyDownEvent, OnCommitBoxKey, RoutingStrategies.Tunnel);
        BuildCommitBox();

        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,*,Auto"), Background = Palette.Bg1 };
        void Put(Control c, int row) { Grid.SetRow(c, row); left.Children.Add(c); }
        Put(ListHeader(_unstagedHeader, stageAll), 0);
        Put(_unstagedList, 1);
        Put(ListHeader(_stagedHeader, unstageAll), 2);
        Put(_stagedList, 3);
        Grid.SetRow(_commitBoxInList, 4);
        left.Children.Add(_commitBoxInList);
        _changesPanel.Children.Add(left);
        var split = new GridSplitter { Background = Palette.Bg1, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(split, 1);
        _changesPanel.Children.Add(split);
        var detail = new DockPanel();
        DockPanel.SetDock(_commitBoxBelowDiff, Dock.Bottom);
        detail.Children.Add(_commitBoxBelowDiff);
        detail.Children.Add(new Panel { Children = { _changesDiff, _conflict } });
        Grid.SetColumn(detail, 2);
        _changesPanel.Children.Add(detail);
        WireChangeDrag();
        WireDiff();
        WireConflict();
    }

    private static Button LinkButton(string text) => Palette.LinkButton(text, () => { });

    // ---- 行のテンプレート

    internal enum NavKind { Changes, History, Files, Pulls, Issues }

    private NavItem[] NavItems() => _github == null ? new[] { _navChanges, _navHistory, _navFiles } : new[] { _navChanges, _navHistory, _navPulls, _navIssues, _navFiles };

    private void RebuildNav()
    {
        var sel = _nav.SelectedItem;
        _nav.ItemsSource = NavItems();
        _nav.SelectedItem = sel;
    }

    private sealed class NavItem
    {
        public NavItem(NavKind kind) { Kind = kind; }
        public NavKind Kind { get; }
        public int Count { get; set; }
    }

    private Control NavRow(NavItem n)
    {
        var (text, icon) = n.Kind switch
        {
            NavKind.Changes => (Terms.T(L("ローカル変更")), "changes"),
            NavKind.Files => (L("ファイル"), "open"),
            NavKind.Pulls => (Terms.T(L("プルリクエスト")), "pr"),
            NavKind.Issues => ("Issue", "issue"),
            _ => (Terms.T(L("すべてのコミット")), "history"),
        };
        var row = new DockPanel { Height = 32, Margin = new Thickness(8, 0) };
        if (n.Count > 0)
        {
            var badge = new Border
            {
                Background = Palette.Accent, CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 0), Height = 18, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = n.Count.ToString(CultureInfo.InvariantCulture), FontSize = 11, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
            };
            DockPanel.SetDock(badge, Dock.Right);
            row.Children.Add(badge);
        }
        row.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { new Border { Width = 22, Child = Icons.Create(icon, 14, Palette.Text), HorizontalAlignment = HorizontalAlignment.Left }, new TextBlock { Text = text, Foreground = Palette.Text, FontSize = 13.5 } },
        });
        return row;
    }

    private enum SideKind { Section, Remote, LocalBranch, RemoteBranch, Tag, Stash, Submodule, Worktree }

    private sealed record SideItem(SideKind Kind, string Text, int Depth, BranchInfo? Branch = null, int Count = 0, StashInfo? Stash = null,
        WorktreeInfo? Worktree = null, SubmoduleInfo? Submodule = null, bool Pinned = false, string? Key = null);

    private Control SideRow(SideItem s)
    {
        if (s.Kind == SideKind.Section)
        {
            var d = new DockPanel { Height = 26, Margin = new Thickness(8, 6, 8, 0), Background = Brushes.Transparent };
            LazyMenu(d, () => SectionMenu(s.Key));
            var count = Palette.Label(s.Count.ToString(CultureInfo.InvariantCulture), 11.5, Palette.TextDim);
            DockPanel.SetDock(count, Dock.Right);
            d.Children.Add(count);
            d.Children.Add(Palette.Label(s.Text, 12, Palette.TextDim));
            return d;
        }
        var b = s.Branch;
        var elsewhere = s.Kind == SideKind.LocalBranch ? _refs.WorktreeOf(b!.Name) : null;
        bool current = b?.IsCurrent == true || s.Worktree?.IsCurrent == true;
        var icon = s.Pinned ? "pin" : s.Kind switch { SideKind.Remote => "remote", SideKind.Worktree => "groups", SideKind.Submodule => "open", SideKind.Tag => "tag", SideKind.Stash => "stash", _ => "branch" };
        var row = new DockPanel { Height = 26, Margin = new Thickness(8 + s.Depth * 16, 0, 8, 0), Background = Brushes.Transparent };
        var extra = s.Worktree?.Detail ?? s.Submodule?.StateText
            ?? (b != null && s.Kind == SideKind.LocalBranch ? (elsewhere != null ? L("別のフォルダ") + " " : "") + (b.Ahead > 0 ? $"↑{b.Ahead}" : "") + (b.Behind > 0 ? $" ↓{b.Behind}" : "") : "");
        if (extra.Length > 0)
        {
            var ab = Palette.Label(extra, 11, Palette.TextDim);
            ab.MaxWidth = 110;
            DockPanel.SetDock(ab, Dock.Right);
            row.Children.Add(ab);
        }
        if (PrForBranch(b) is { } pr)
        {
            var badge = PrBadge(pr.Number, PrTip(pr));
            badge.Margin = new Thickness(4, 0, 0, 0);
            DockPanel.SetDock(badge, Dock.Right);
            row.Children.Add(badge);
        }
        // DockPanel なので、長い名前は右の ↑↓ に重ならずに … で切れる
        row.Children.Add(new DockPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border { Width = 20, Child = Icons.Create(icon, 12, current ? Palette.StAdded : Palette.TextDim), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock
                {
                    Text = s.Text, Foreground = current ? Palette.StAdded : Palette.Text, FontWeight = current ? FontWeight.Bold : FontWeight.Normal,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        });
        LazyMenu(row, () => s switch
        {
            { Branch: not null } => BranchMenu(s),
            { Stash: { } stash } => StashMenu(stash),
            { Worktree: { } w } => WorktreeMenu(w),
            { Submodule: { } m } => SubmoduleMenu(m),
            _ => RemoteMenu(s.Text),
        });
        ToolTip.SetTip(row, elsewhere != null ? L($"{b!.Name}\nワークツリー {elsewhere.Name} でチェックアウト中 ({elsewhere.Path})\nダブルクリックでそのワークツリーを開きます")
            : b?.Name ?? s.Stash?.Message ?? s.Worktree?.Tip ?? s.Submodule?.Tip);
        return row;
    }

    private Control CommitRow(CommitInfo c)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,140,142,80"), Height = 24, Background = Brushes.Transparent };
        var msg = new DockPanel { Margin = new Thickness(Searching ? 10 : 0, 0, 0, 0) };
        var graph = new GraphCell { Row = c.Graph, Width = _graphWidth, Height = 24, IsVisible = !Searching };   // 絞り込み中は線がつながらないので出さない
        DockPanel.SetDock(graph, Dock.Left);
        msg.Children.Add(graph);
        if (c.HasRefs)
        {
            var badges = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var r in c.Refs)
                badges.Children.Add(r.Kind == RefKind.PullRequest ? PrBadge(r.Number, r.ToolTipText ?? "") : new Border
                {
                    Background = Palette.BadgeBrush(r), CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(0, 0, 4, 0), Height = 17,
                    Child = new TextBlock { Text = r.Display, FontSize = 11, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, FontWeight = r.IsCurrent ? FontWeight.SemiBold : FontWeight.Normal },
                });
            DockPanel.SetDock(badges, Dock.Left);
            msg.Children.Add(badges);
        }
        msg.Children.Add(new TextBlock
        {
            Text = c.Subject, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Palette.Text,
            FontWeight = c.IsHead ? FontWeight.SemiBold : FontWeight.Normal,
        });
        grid.Children.Add(msg);
        TextBlock Cell(string text, int col, bool mono = false)
        {
            var t = Palette.Label(text, mono ? 11.5 : 13, Palette.TextDim);
            if (mono) t.FontFamily = Palette.MonoFont;
            t.Margin = new Thickness(10, 0, 4, 0);
            Grid.SetColumn(t, col);
            grid.Children.Add(t);
            return t;
        }
        LazyMenu(grid, () => CommitMenu(c));
        Cell(c.Author, 1);
        Cell(c.DateText, 2);
        Cell(c.ShortSha, 3, mono: true);
        return grid;
    }

    private FuncDataTemplate<object> FileTemplate() =>
        new((o, _) => o switch { FileItem f => FileRow(f), FolderRow r => FolderRowView(r), _ => new Panel() }, supportsRecycling: false);

    private Control FileRow(FileItem f)
    {
        var badge = new Border
        {
            Width = 16, Height = 16, CornerRadius = new CornerRadius(3), Background = Palette.StatusBrush(f.Status), Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = f.StatusLabel, FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = Palette.StatusBadgeFg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var name = new TextBlock { Text = f.FileName, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center };
        var folder = new TextBlock { Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Control text;
        if (Program.AppSettings.FilePathMode == "full")
        {
            // リポジトリのルートからのパス。狭いときはフォルダを省略し、ファイル名は必ず見せる
            folder.Text = f.DirectoryPrefix;
            text = new PathPanel { Children = { folder, name } };
        }
        else
        {
            folder.Text = Program.AppSettings.FilePathMode == "tree" ? "" : f.Directory;
            folder.FontSize = 11.5;
            folder.Margin = new Thickness(8, 1, 0, 0);
            text = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, folder } };
        }
        DockPanel.SetDock(badge, Dock.Left);
        var row = new DockPanel { Height = 26, Margin = new Thickness(10 + f.TreeIndent, 0, 10, 0), Background = Brushes.Transparent, Children = { badge } };
        void Chip(string chip, string? tip)
        {
            var c = new Border
            {
                Background = Palette.Bg3, CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = chip, FontSize = 10.5, Foreground = Palette.TextDim },
            };
            if (tip != null) ToolTip.SetTip(c, tip);
            DockPanel.SetDock(c, Dock.Right);
            row.Children.Add(c);
        }
        if (f.Chip != null) Chip(f.Chip, f.ChipTip);
        if (f.IsLfs) Chip("LFS", L("Git LFS で管理しているファイル"));
        if (f.Note != null)
        {
            var note = Palette.Label(f.Note, 11.5, Palette.TextDim);
            note.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(note, Dock.Right);
            row.Children.Add(note);
        }
        row.Children.Add(text);
        ToolTip.SetTip(row, f.ToolTip);
        return row;
    }

    // ------------------------------------------------------------------ 起動・読み込み

    private Task? _init;

    /// <summary>まだなら、最初の読み込みをする (復元したタブは、表示したときか裏で順番に読み込む)。</summary>
    public async Task EnsureInitializedAsync()
    {
        var init = _init ??= InitializeAsync();
        try { await init; }
        catch
        {
            if (_init == init) _init = null;   // 次に表示したときに読み直す
            throw;
        }
    }

    private async Task InitializeAsync()
    {
        await RefreshAllAsync();
        await _ghDetect;
        if (_nav.SelectedItem == null) _nav.SelectedItem = _navHistory;
        if (_commitList.SelectedItem == null && _commits.Count > 0) SelectCommit(Math.Max(0, _commits.FindIndex(c => c.IsHead)));
        _ = StartAutoFetchAsync();
    }

    internal void SelectCommit(int index)
    {
        if (index < 0 || index >= _commits.Count) return;
        _commitList.SelectedItem = _commits[index];
        _commitList.ScrollIntoView(_commits[index]);
    }

    /// <summary>
    /// 読み直しを 1 つずつにする。実行中に頼まれたら、終わったあとにもう一度読み直してから、頼んだ側にも戻る
    /// (操作の前に始まった読み直しの、古い結果のまま先へ進まないように)。
    /// </summary>
    private sealed class Coalescer
    {
        private readonly Func<Task> _load;
        private Task _running = Task.CompletedTask;
        private bool _again;
        public bool IsIdle => _running.IsCompleted;
        public Coalescer(Func<Task> load) { _load = load; }

        public Task RunAsync()
        {
            if (!_running.IsCompleted) { _again = true; return _running; }
            return _running = LoopAsync();
        }

        private async Task LoopAsync()
        {
            do { _again = false; await _load(); } while (_again);
        }
    }

    private readonly Coalescer _refresh, _statusRefresh;

    /// <summary>テスト用: 操作も読み直しもしていない。</summary>
    internal bool IsIdle => _init is not { IsCompleted: false } && _ghDetect.IsCompleted && !_busy && _refresh.IsIdle && _statusRefresh.IsIdle;

    /// <summary>参照・履歴・ステータスを読み直す。</summary>
    public Task RefreshAllAsync() => _refresh.RunAsync();

    private Task RefreshStatusAsync() => _statusRefresh.RunAsync();

    private async Task RefreshCoreAsync()
    {
        var repo = _repo;
        var refs = await repo.GetRefsAsync();
        var commits = await repo.GetLogAsync(MaxCommits, refs);
        int lanes = await Task.Run(() => GraphBuilder.Build(commits));
        _refs = refs;
        _state = repo.GetState();
        AddPrBadges(commits, refs);

        var selectedSha = (_commitList.SelectedItem as CommitInfo)?.Sha;
        bool same = _commits.Count == commits.Count && _commits.Select(c => c.Sha + string.Join(",", c.Refs.Select(r => r.Name))).SequenceEqual(commits.Select(c => c.Sha + string.Join(",", c.Refs.Select(r => r.Name))));
        if (!same)
        {
            _commits = commits;
            _graphWidth = GraphCell.WidthFor(lanes);
            if (Searching) RefreshSearch(selectedSha);
            else
            {
                _commitList.ItemsSource = commits;
                var idx = selectedSha != null ? commits.FindIndex(c => c.Sha == selectedSha) : -1;
                if (idx >= 0) _commitList.SelectedIndex = idx;
            }
        }

        _branchText.Text = (refs.CurrentBranch ?? (refs.HeadSha != null ? L("HEAD (切り離し) ") + refs.HeadSha[..8] : Terms.T(L("(コミットなし)"))));
        _countText.Text = Terms.T(commits.Count >= MaxCommits ? L($"{commits.Count:N0}+ コミット") : L($"{commits.Count:N0} コミット"));
        BuildBranches();
        await RefreshStatusAsync();
        UpdateToolbar();
        _ = DetectGitHubAsync();
        _ = UpdateForkBarAsync();   // ブランチが変わったら、同期の対象も変わる
    }

    private void BuildBranches()
    {
        var items = new List<SideItem>();
        void Section(string text, string key, int count) => items.Add(new SideItem(SideKind.Section, Terms.T(text), 0, Count: count, Key: key));
        Section(Pick("ブランチ", "Branches"), "branches", _refs.Locals.Count);
        foreach (var b in PinnedFirst(_refs.Locals)) items.Add(new SideItem(SideKind.LocalBranch, b.Name, 1, b, Pinned: IsPinned(b)));
        Section(L("リモート"), "remotes", _refs.Remotes.Count);
        foreach (var rn in _refs.RemoteNames)
        {
            items.Add(new SideItem(SideKind.Remote, rn, 1));
            foreach (var b in PinnedFirst(_refs.Remotes.Where(b => b.Remote == rn))) items.Add(new SideItem(SideKind.RemoteBranch, b.ShortName, 2, b, Pinned: IsPinned(b)));
        }
        Section(Pick("タグ", "Tags"), "tags", _refs.Tags.Count);
        foreach (var t in _refs.Tags) items.Add(new SideItem(SideKind.Tag, t.Name, 1, t));
        Section(Pick("スタッシュ", "Stashes"), "stashes", _refs.Stashes.Count);
        foreach (var s in _refs.Stashes) items.Add(new SideItem(SideKind.Stash, s.Message, 1, Stash: s));
        // あるときだけ出すもの
        if (_subs.All.Count > 0) Section(Pick("サブモジュール", "Submodules"), "submodules", _subs.All.Count);
        foreach (var m in _subs.All) items.Add(new SideItem(SideKind.Submodule, m.Path, 1, Submodule: m));
        if (_refs.Worktrees.Count > 1)
        {
            Section(L("ワークツリー"), "worktrees", _refs.Worktrees.Count);
            foreach (var w in _refs.Worktrees) items.Add(new SideItem(SideKind.Worktree, w.Name + (w.IsMain ? L(" (メイン)") : ""), 1, Worktree: w));
        }
        _branches.ItemsSource = items;
    }

    private async Task RefreshStatusCoreAsync()
    {
        var repo = _repo;
        var status = await repo.GetStatusAsync();
        _state = repo.GetState();
        var unstaged = status.Where(e => e.HasUnstaged).Select(e => FileItem.FromStatus(e, staged: false)).ToList();
        var staged = status.Where(e => e.HasStaged).Select(e => FileItem.FromStatus(e, staged: true)).ToList();
        // サブモジュールの中の変更と、親の記録との違い・入れ子のリポジトリの行
        var subs = await _subs.ApplyAsync(status, unstaged, staged);
        (_unstaged, _staged) = (FileTree.Sort(subs.Unstaged), FileTree.Sort(subs.Staged));
        if (subs.Changed) BuildBranches();
        var lfs = await repo.GetLfsPathsAsync(_unstaged.Concat(_staged).Where(f => f.Module == null && f.Special == null).Select(f => f.Path).Distinct());
        foreach (var f in _unstaged.Concat(_staged)) f.IsLfs = lfs.Contains(f.Path);
        SetChangeLists();
        _unstagedHeader.Text = Terms.T(L($"未ステージ ({_unstaged.Count})"));
        _stagedHeader.Text = Terms.T(L($"ステージ済み ({_staged.Count})"));
        UpdateCommitButton();
        await FillMergeMessageAsync();
        _navChanges.Count = _unstaged.Count + _staged.Count(s => !_unstaged.Any(u => u.Path == s.Path));
        RebuildNav();
        await SelectDefaultChangeAsync();
        UpdateBanner();
        HeaderChanged?.Invoke();
    }

    private void UpdateBanner()
    {
        int conflicts = _unstaged.Count(f => f.IsConflict);
        if (_state == RepoState.Normal && conflicts == 0) { _banner.IsVisible = false; return; }
        _banner.IsVisible = true;
        var what = _state switch
        {
            RepoState.Merging => L($"マージ中です ({_repo.GetIncomingName() ?? "MERGE_HEAD"} → {_refs.CurrentBranch ?? "HEAD"})。"),
            RepoState.Rebasing => L($"リベース中です ({_repo.GetIncomingName() ?? L("ブランチ")} を付け替え中)。"),
            RepoState.CherryPicking => L("チェリーピック中です。"),
            RepoState.Reverting => L("リバート中です。"),
            _ => L("変更を取り込んだときにコンフリクトが発生しました。"),
        };
        var next = conflicts > 0
            ? L($"コンフリクトが {conflicts} ファイルあります。ファイルごとに使う内容を選んで解決してください。")
            : _state == RepoState.Merging ? L("すべてのコンフリクトを解決しました。「マージをコミット」で完了します。")
            : L("すべてのコンフリクトを解決しました。「続行」で次へ進みます。");
        _bannerText.Text = Terms.T(what + " " + next);
        _bannerContinue.IsVisible = _bannerAbort.IsVisible = _state != RepoState.Normal;
        _bannerConflicts.IsVisible = conflicts > 0;
        _bannerContinue.IsEnabled = conflicts == 0;
        _bannerContinue.Content = Terms.T(_state == RepoState.Merging ? L("マージをコミット") : L("続行"));
    }

    private void UpdateToolbar()
    {
        foreach (var b in new[] { _fetchBtn, _pullBtn, _pushBtn, _stashBtn, _branchBtn, _mergeBtn, _refreshBtn }) b.IsEnabled = true;
        _pullBtn.IsEnabled = _refs.Current != null;
        _pushBtn.IsEnabled = _refs.Current != null;
        _popBtn.IsEnabled = _refs.Stashes.Any(s => !s.IsBackup);
        _mergeBtn.IsEnabled = _refs.Current != null;
    }

    internal void ShowView(NavKind kind)
    {
        if (_github == null && kind is NavKind.Pulls or NavKind.Issues) kind = NavKind.History;   // GitHub のリポジトリでなくなった
        bool github = kind is NavKind.Pulls or NavKind.Issues, same = kind == CurrentView;
        _githubPanel.IsVisible = github;
        _historyPanel.IsVisible = kind == NavKind.History;
        _changesPanel.IsVisible = kind == NavKind.Changes;
        _files.IsVisible = kind == NavKind.Files;
        var item = NavItems().First(n => n.Kind == kind);
        if (_nav.SelectedItem != item) _nav.SelectedItem = item;
        if (kind == NavKind.Files) _ = RefreshFilesAsync();
        if (github)
        {
            if (!same && _githubPanel.Current?.IsPull != (kind == NavKind.Pulls)) Visit(kind, null);
            _ = _githubPanel.ShowKindAsync(kind == NavKind.Pulls);
            if (!same && _githubPanel.Current is { } shown) VisitGitHub(shown);
            return;
        }
        Visit(kind, kind switch { NavKind.History => (_commitList.SelectedItem as CommitInfo)?.Sha, NavKind.Files => _files.SelectedPath, _ => null });
        _ = SelectDefaultChangeAsync();
    }

    private NavKind CurrentView => _githubPanel.IsVisible ? (_githubPanel.ShowingPulls ? NavKind.Pulls : NavKind.Issues) : _files.IsVisible ? NavKind.Files : _changesPanel.IsVisible ? NavKind.Changes : NavKind.History;

    // ------------------------------------------------------------------ 履歴・詳細・差分

    private bool _syncingCommits;   // 同じコミットのまま、行を作り直している

    private async Task OnCommitSelectedAsync()
    {
        if (_syncingCommits || _commitList.SelectedItem is not CommitInfo c) return;
        if (CurrentView == NavKind.History) Visit(NavKind.History, c.Sha);
        await LoadDetailAsync(c.Sha);
    }

    /// <summary>コミット (スタッシュも) の詳細と変更ファイルを出す。</summary>
    private async Task LoadDetailAsync(string sha)
    {
        var req = ++_detailReq;
        var detail = await _repo.GetCommitDetailAsync(sha);
        if (req != _detailReq || detail == null) return;
        _detail = detail;
        var lines = detail.Message.TrimEnd().Split('\n', 2);
        _detailSubject.Text = lines[0];
        _detailBody.Text = lines.Length > 1 ? lines[1].Trim('\n', '\r') : "";
        _detailBody.IsVisible = _detailBody.Text.Length > 0;
        _detailSha.Text = detail.Sha;
        _detailAuthor.Text = detail.Author;
        ToolTip.SetTip(_detailAuthor, detail.AuthorEmail);
        _detailDate.Text = detail.AuthorDate.LocalDateTime.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
        _detailParents.Text = string.Join("  ", detail.Parents.Select(p => p.Length > 8 ? p[..8] : p));
        _detailPanel.IsVisible = true;
        _detailFilesHeader.Text = L($"変更されたファイル ({detail.Files.Count})");
        SetCommitFiles(keepSelection: false);
        if (detail.Files.Count == 0) _commitDiff.Clear(L("変更されたファイルはありません"));
    }

    private async Task OnCommitFileSelectedAsync()
    {
        if (_detail is not { } detail) return;
        var req = ++_diffReq;
        if (_commitFiles.SelectedItem is FolderRow r) { _commitDiff.Clear(L($"{r.Path}/ ({r.Files.Count} ファイル)")); return; }
        if (_commitFiles.SelectedItem is not FileItem f) return;
        var bytes = await _repo.GetCommitFileDiffAsync(detail.Sha, detail.Parents.FirstOrDefault(), f);
        if (req != _diffReq) return;
        var parent = detail.Parents.FirstOrDefault();
        SetExternalDiff(_commitDiff, f.OrigPath ?? f.Path, parent, f.Path, detail.Sha, parent != null && f.Status != 'A', f.Status != 'D');
        _commitDiff.Show(f, bytes);
    }

    private void OnBranchSelected()
    {
        if (_branches.SelectedItem is not SideItem s) return;
        // スタッシュは中身を表示する。「Edamichi 退避」は変更ではなくブランチの状態の記録なので、記録したコミットを選ぶ
        if (s.Stash is { IsBackup: false } stash)
        {
            ShowView(NavKind.History);
            _commitList.SelectedItem = null;
            _ = LoadDetailAsync(stash.Sha);
            return;
        }
        // ブランチを選ぶと、その先端のコミットを履歴で選ぶ
        if ((s.Branch?.Sha ?? s.Stash?.BaseSha) is { } sha) JumpTo(sha);
    }

    private void JumpTo(string sha)
    {
        var idx = _commits.FindIndex(c => c.Sha == sha);
        if (idx < 0) return;
        if (Searching && !_commitList.Items.Contains(_commits[idx])) _search.Text = "";
        ShowView(NavKind.History);
        SelectCommit(idx);
    }

    private async Task OnBranchDoubleTapped()
    {
        // ダブルクリック: ブランチは切り替え、スタッシュは適用
        if (_branches.SelectedItem is not SideItem s) return;
        if (s.Kind == SideKind.LocalBranch && !s.Branch!.IsCurrent) await CheckoutWithConfirmAsync(s.Branch.Name, s.Branch.Name);
        else if (s.Kind == SideKind.RemoteBranch) await CheckoutRemoteAsync(s.Branch!);
        else if (s.Stash is { IsBackup: false } stash) await ApplyStashAsync(stash, pop: false);
        else if (s.Worktree is { IsCurrent: false } w) await OpenWorktreeAsync(w);
        else if (s.Submodule is { HasRepo: true } m) await _window.OpenRepoAsync(_repo.FullPathOf(m.Path));
    }

    // ------------------------------------------------------------------ 操作

    private void SetStatus(string text)
    {
        _statusActions.Children.Clear();
        _statusText.Text = text;
    }

    /// <summary>お知らせと、次にすることのボタンをステータスバーに出す。</summary>
    private void ShowNotice(string text, params (string Text, Func<Task> Run)[] actions)
    {
        SetStatus(Terms.T(text));
        if (actions.Length == 0) return;
        foreach (var (label, run) in actions)
        {
            var b = Palette.SmallButton(Terms.T(label), async () => { SetStatus(""); await run(); });
            b.Margin = new Thickness(8, 0, 0, 0);
            _statusActions.Children.Add(b);
        }
        _statusActions.Children.Add(Palette.LinkButton("×", () => SetStatus(""), L("閉じる")));
    }

    private bool _busy;

    /// <summary>
    /// git の操作を実行し、終わったら読み直す (full = false ならステータスだけ)。
    /// 失敗したら、原因の説明と、次にするとよい操作のボタンを出す。コンフリクトで止まったときは、代わりに解決の画面を開く。
    /// </summary>
    /// <param name="onFail">失敗したときに足すボタン (退避した変更を戻すなど)。</param>
    internal async Task<bool> RunOp(string name, Func<Task> op, bool full = true, Func<IEnumerable<(string Text, Func<Task> Run)>>? onFail = null)
    {
        if (_busy) return false;
        _busy = true;
        SetStatus(Terms.T(L($"{name}しています…")));
        bool hadConflicts = _unstaged.Any(f => f.IsConflict);
        string? error = null, output = null;
        try { await op(); SetStatus(Terms.T(L($"✓ {name}しました"))); }
        catch (Exception ex)
        {
            output = (ex as GitException)?.Result.Message ?? "";
            error = GitErrors.Explain(output) ?? ex.Message;
            var fail = error.Split('\n')[0];
            SetStatus(Terms.T(L($"✗ {name}に失敗しました — {fail}")));
        }
        finally { _busy = false; }
        if (full) await RefreshAllAsync();
        else await RefreshStatusAsync();
        if (error == null) return true;
        var extra = onFail?.Invoke().ToArray() ?? Array.Empty<(string, Func<Task>)>();
        if (!hadConflicts && _unstaged.Any(f => f.IsConflict))
        {
            ShowNotice(L("変更を取り込んだときにコンフリクトが発生しました。"), extra);
            OpenFirstConflict();
        }
        else if (Program.ScreenshotPath != null) Console.Error.WriteLine(error);   // 撮影中はダイアログを出さない
        else if (await ResolveKnownFailureAsync(output!)) { }
        else await ShowFailureAsync(name, error, output!, extra.Concat(SuggestFixes(output!)).ToList());
        return false;
    }

    private async Task ShowFailureAsync(string name, string error, string output, IReadOnlyList<(string Text, Func<Task> Run)> fixes)
    {
        var d = new Dialog(Terms.T(name) + L("に失敗しました"), fixes.Count > 0 ? L("閉じる") : "OK", 600);
        d.CancelButton.IsVisible = false;
        d.AddText(Terms.T(error));
        if (output.Length > 0 && output.Trim() != error.Trim())
            d.AddBox(new ScrollViewer { MaxHeight = 200, Content = new SelectableTextBlock { Text = output.Trim(), FontFamily = Palette.MonoFont, FontSize = 11.5, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap } });
        Func<Task>? chosen = null;
        foreach (var (text, run) in fixes) d.AddFooterButton(Terms.T(text), () => { chosen = run; d.Close(false); }).Classes.Add("accent");
        if (fixes.Count > 0) d.OkButton.Classes.Remove("accent");
        await d.ShowAsync(_window);
        if (chosen != null) await chosen();
    }

    /// <summary>進行中の操作 (マージ・リベースなど) を中止する。</summary>
    private async Task AbortAsync()
    {
        var st = _state;
        if (!await Dialog.ConfirmAsync(_window, L("中止"), L("進行中の操作を中止して、開始前の状態に戻します。"), L("中止する"), danger: true)) return;
        if (await RunOp(L("中止"), () => _repo.AbortAsync(st))) _prConflict = null;
    }

    private async Task IntegrateAsync(string? target, bool rebase)
    {
        var cur = _refs.Current;
        if (cur == null) { await Dialog.ShowMessageAsync(_window, Terms.T(L("マージ")), L("ブランチがチェックアウトされていません (HEAD が切り離されています)。")); return; }
        if (target == null && !_refs.Locals.Any(b => !b.IsCurrent) && _refs.Remotes.Count == 0)
        {
            await Dialog.ShowMessageAsync(_window, Terms.T(L("マージ")), L("取り込めるブランチがありません。"));
            return;
        }
        var choice = await new IntegrateDialog(_repo, _refs, cur, target, rebase, deliver: false).ShowAsync(_window);
        if (choice != null) await ExecuteIntegrateAsync(cur, choice, pull: false);
    }

    /// <summary>取り込みのダイアログで選んだ内容を実行する。</summary>
    private async Task ExecuteIntegrateAsync(BranchInfo cur, IntegrateChoice choice, bool pull)
    {
        if (pull) { await PullWithLocalActionAsync(choice.Rebase, choice.Ff, choice.Local, choice.CommitMessage); return; }
        if (choice.Goal == IntegrateGoal.Deliver)
        {
            // 入れる: 相手のブランチに切り替えてから、いまのブランチをマージする
            if (choice.DeliverLocal == null || choice.Rebase) return;
            if (!await RunOp(L("チェックアウト"), () => _repo.CheckoutAsync(choice.DeliverLocal))) return;
            await RunOp(L("マージ"), () => _repo.MergeAsync(cur.Name, choice.Mode));
            return;
        }
        if (choice.Rebase) await RunOp(L("リベース"), () => _repo.RebaseAsync(choice.Target));
        else if (await RunOp(L("マージ"), () => _repo.MergeAsync(choice.Target, choice.Mode)) && choice.Mode == MergeMode.Squash)
        {
            FillMessage($"Merge {choice.Target} (squash)");
            ShowView(NavKind.Changes);
        }
    }
}
