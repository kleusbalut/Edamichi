using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Edamichi.Git;
using Edamichi.Graph;
using Edamichi.Linux.Views;
using Edamichi.Views;
using System.Globalization;

namespace Edamichi.Linux;

/// <summary>
/// Linux 版・macOS 版のメインウィンドウ (Windows 版の MainWindow + RepoView の、1 つのリポジトリを開く部分に相当)。
/// 上: ツールバー / 左: ローカル変更・すべてのコミット・ブランチ・リモート・タグ / 右: 履歴 (グラフ付き) とコミットの詳細・差分、またはローカル変更と差分。
/// git の操作・解析は Edamichi.Core (GitRepo・GraphBuilder・DiffParser) を使い、ここは表示と操作の受け付けだけ。
/// </summary>
public sealed class MainWindow : Window
{
    private const int MaxCommits = 5000;

    private GitRepo? _repo;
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
    private readonly Button _fetchBtn, _pullBtn, _pushBtn, _mergeBtn, _refreshBtn;

    // 左
    private readonly ListBox _nav = new() { SelectionMode = SelectionMode.Single };
    private readonly ListBox _branches = new() { SelectionMode = SelectionMode.Single };
    private readonly NavItem _navChanges = new(NavKind.Changes), _navHistory = new(NavKind.History);

    // 履歴
    private readonly Grid _historyPanel = new() { RowDefinitions = new RowDefinitions("Auto,*,5,320") };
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
    private readonly ListBox _unstagedList = new() { SelectionMode = SelectionMode.Single };
    private readonly ListBox _stagedList = new() { SelectionMode = SelectionMode.Single };
    private readonly TextBlock _unstagedHeader = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBlock _stagedHeader = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBox _summary = new() { PlaceholderText = Terms.T(L("コミットメッセージ (概要)")) };
    private readonly TextBox _description = new() { PlaceholderText = L("詳細な説明 (任意)"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 84, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _commitBtn = new() { Classes = { "accent" }, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 150, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
    private readonly DiffPanel _changesDiff = new();

    // 状態
    private readonly Border _banner = new() { Background = Palette.BannerWarn, Padding = new Thickness(12, 6), IsVisible = false };
    private readonly TextBlock _bannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Text };
    private readonly Button _bannerContinue = new() { Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _bannerAbort = new() { Content = Terms.T(L("中止")) };
    private readonly TextBlock _statusText = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBlock _countText = Palette.Label("", 11.5, Palette.TextDim);
    private readonly Border _startPage = new();

    public MainWindow()
    {
        Title = "Edamichi";
        Width = 1360;
        Height = 860;
        MinWidth = 800;
        MinHeight = 500;
        Background = Palette.Bg0;
        FontFamily = Palette.UiFont;
        FontSize = 13;
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Edamichi.Linux/Assets/Edamichi.png"))); } catch { }

        _fetchBtn = Palette.ToolButton("fetch", Terms.T(L("フェッチ")), Terms.Tip(L("フェッチ")));
        _pullBtn = Palette.ToolButton("pull", Terms.T(L("プル")), Terms.Tip(L("プル")));
        _pushBtn = Palette.ToolButton("push", Terms.T(L("プッシュ")), Terms.Tip(L("プッシュ")));
        _mergeBtn = Palette.ToolButton("merge", Terms.T(L("マージ")), Terms.T(L("ブランチを取り込む")));
        _refreshBtn = Palette.ToolButton("refresh", L("更新"));
        var openBtn = Palette.ToolButton("open", L("開く"), Terms.T(L("リポジトリを開く")));
        openBtn.Click += async (_, _) => await OpenWithPromptAsync();
        _fetchBtn.Click += async (_, _) => await RunOp(L("フェッチ"), () => _repo!.FetchAsync());
        _pullBtn.Click += async (_, _) => await PullAsync();
        _pushBtn.Click += async (_, _) => await PushAsync();
        _mergeBtn.Click += async (_, _) => await IntegrateAsync(null, rebase: false);
        _refreshBtn.Click += async (_, _) => await RefreshAllAsync();

        var branchLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new Border { Margin = new Thickness(0, 0, 5, 0), Child = Icons.Create("branch", 11, Palette.StAdded) }, _branchText },
        };
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 220, Margin = new Thickness(16, 0, 12, 0), Children = { _repoName, branchLine } };
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { openBtn, Separator(), _fetchBtn, _pullBtn, _pushBtn, Separator(), _mergeBtn, Separator(), _refreshBtn },
        };
        var toolbar = new Border
        {
            Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Height = 64,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { title, tools } },
        };

        // ---- 左のサイドバー
        _nav.ItemsSource = new[] { _navChanges, _navHistory };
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
        BuildStartPage();

        // ---- 状態のバナー (マージ中など)
        _bannerContinue.Click += async (_, _) => { var st = _state; await RunOp(L("続行"), () => _repo!.ContinueAsync(st)); };
        _bannerAbort.Click += async (_, _) => { var st = _state; await RunOp(L("中止"), () => _repo!.AbortAsync(st)); };
        var bannerButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0), Children = { _bannerContinue, _bannerAbort } };
        var bannerDock = new DockPanel();
        DockPanel.SetDock(bannerButtons, Dock.Right);
        bannerDock.Children.Add(bannerButtons);
        bannerDock.Children.Add(_bannerText);
        _banner.Child = bannerDock;

        var main = new Grid();
        main.Children.Add(_historyPanel);
        main.Children.Add(_changesPanel);
        main.Children.Add(_startPage);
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
        statusDock.Children.Add(_statusText);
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

        UpdateToolbar();
        if (OperatingSystem.IsMacOS()) BuildMacMenu();
        // フォルダをウィンドウにドラッグ＆ドロップして開く
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            if (e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is { } dropped && Directory.Exists(dropped)) await OpenRepoAsync(dropped);
        });
        Opened += async (_, _) =>
        {
            try { await OnStartupAsync(); }
            finally { _started.TrySetResult(); }
        };
        // ほかのツール (ターミナルの git など) で変えたときのために、ウィンドウに戻ったら読み直す
        Activated += async (_, _) => { if (_repo != null && Program.ScreenshotPath == null) await RefreshAllAsync(); };
    }

    /// <summary>macOS のメニューバー。キーは Windows 版の Ctrl を ⌘ にしたもの。</summary>
    private void BuildMacMenu()
    {
        NativeMenuItem Item(string header, Func<Task> action, Key key = Key.None, bool shift = false) => MacIntegration.Item(this, header, action, key, shift);
        // ツールバーのボタンが使えないときは、メニューからも実行しない
        Func<Task> IfEnabled(Button b, Func<Task> action) => () => b.IsEnabled ? action() : Task.CompletedTask;
        Task View(NavKind kind)
        {
            if (_repo != null) ShowView(kind);
            return Task.CompletedTask;
        }
        NativeMenu.SetMenu(this, new NativeMenu
        {
            new NativeMenuItem(L("ファイル"))
            {
                Menu = new NativeMenu
                {
                    Item(Terms.T(L("リポジトリを開く…")), OpenWithPromptAsync, Key.O),
                    Item(L("閉じる"), () => { Close(); return Task.CompletedTask; }, Key.W),
                },
            },
            new NativeMenuItem(L("表示"))
            {
                Menu = new NativeMenu
                {
                    Item(L("ローカル変更"), () => View(NavKind.Changes), Key.D1),
                    Item(Terms.T(L("すべてのコミット")), () => View(NavKind.History), Key.D2),
                    Item(L("更新"), IfEnabled(_refreshBtn, RefreshAllAsync), Key.R),
                },
            },
            new NativeMenuItem(Terms.T(L("リポジトリ")))
            {
                Menu = new NativeMenu
                {
                    Item(Terms.T(L("フェッチ")), IfEnabled(_fetchBtn, () => RunOp(L("フェッチ"), () => _repo!.FetchAsync())), Key.F, shift: true),
                    Item(Terms.T(L("プル")), IfEnabled(_pullBtn, PullAsync), Key.L, shift: true),
                    Item(Terms.T(L("プッシュ")), IfEnabled(_pushBtn, PushAsync), Key.P, shift: true),
                    Item(Terms.T(L("マージ")), IfEnabled(_mergeBtn, () => IntegrateAsync(null, rebase: false))),
                },
            },
        });
    }

    private static Control Separator() => new Border { Width = 1, Background = Palette.BorderBrush, Margin = new Thickness(8, 14) };

    // ------------------------------------------------------------------ 画面の組み立て

    private void BuildHistoryPanel()
    {
        // 列の見出し (Windows 版と同じ: グラフ / メッセージ・作者・日時・SHA)
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,140,122,80"), Height = 28 };
        void Head(string text, int col)
        {
            var t = Palette.Label(text, 11.5, Palette.TextDim);
            t.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(t, col);
            header.Children.Add(t);
        }
        Head(Terms.T(L("グラフ / メッセージ")), 0);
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
        _commitFiles.ItemTemplate = new FuncDataTemplate<FileItem>((f, _) => f == null ? new Panel() : FileRow(f), supportsRecycling: false);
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
        stageAll.Click += async (_, _) => await RunOp(L("ステージ"), () => _repo!.StageAllAsync(), full: false);
        var unstageAll = LinkButton(Terms.T(L("すべて戻す")) + " ↑");
        unstageAll.Click += async (_, _) => await RunOp(L("ステージ解除"), () => _repo!.UnstageAllAsync(), full: false);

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
            list.ItemTemplate = new FuncDataTemplate<FileItem>((f, _) => f == null ? new Panel() : FileRow(f), supportsRecycling: false);
            list.SelectionChanged += async (s, _) => await OnChangeSelectedAsync((ListBox)s!);
            // ダブルクリックでステージ / ステージ解除
            list.DoubleTapped += async (s, _) =>
            {
                if (((ListBox)s!).SelectedItem is not FileItem f) return;
                if (f.Staged) await RunOp(L("ステージ解除"), () => _repo!.UnstageAsync(new[] { f.Path }), full: false);
                else await RunOp(L("ステージ"), () => _repo!.StageAsync(new[] { f.Path }), full: false);
            };
        }

        _commitBtn.Click += async (_, _) => await CommitAsync();
        var commitBox = new StackPanel { Children = { _summary, _description, _commitBtn } };

        var left = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,*,Auto"), Background = Palette.Bg1 };
        void Put(Control c, int row) { Grid.SetRow(c, row); left.Children.Add(c); }
        Put(ListHeader(_unstagedHeader, stageAll), 0);
        Put(_unstagedList, 1);
        Put(ListHeader(_stagedHeader, unstageAll), 2);
        Put(_stagedList, 3);
        Put(new Border { BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12), Child = commitBox }, 4);
        _changesPanel.Children.Add(left);
        var split = new GridSplitter { Background = Palette.Bg1, ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(split, 1);
        _changesPanel.Children.Add(split);
        Grid.SetColumn(_changesDiff, 2);
        _changesPanel.Children.Add(_changesDiff);
    }

    private void BuildStartPage()
    {
        var open = new Button { Content = Terms.T(L("リポジトリを開く")), Classes = { "accent" }, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(18, 6) };
        open.Click += async (_, _) => await OpenWithPromptAsync();
        _startPage.Background = Palette.Bg0;
        _startPage.Child = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 14,
            Children =
            {
                Palette.Label("Edamichi", 22, Palette.Text, FontWeight.SemiBold),
                new TextBlock { Text = L("フォルダをウィンドウにドラッグ＆ドロップしても開けます"), Foreground = Palette.TextDim, HorizontalAlignment = HorizontalAlignment.Center },
                open,
            },
        };
    }

    private static Button LinkButton(string text) => new()
    {
        Content = new TextBlock { Text = text, Foreground = Palette.Accent, FontSize = 11.5 },
        Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2), VerticalAlignment = VerticalAlignment.Center,
    };

    // ---- 行のテンプレート

    private enum NavKind { Changes, History }

    private sealed class NavItem
    {
        public NavItem(NavKind kind) { Kind = kind; }
        public NavKind Kind { get; }
        public int Count { get; set; }
    }

    private Control NavRow(NavItem n)
    {
        var text = n.Kind == NavKind.Changes ? Terms.T(L("ローカル変更")) : Terms.T(L("すべてのコミット"));
        var icon = n.Kind == NavKind.Changes ? "changes" : "history";
        var row = new DockPanel { Height = 32, Margin = new Thickness(8, 0) };
        if (n.Kind == NavKind.Changes && n.Count > 0)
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

    private enum SideKind { Section, Remote, LocalBranch, RemoteBranch, Tag }

    private sealed record SideItem(SideKind Kind, string Text, int Depth, BranchInfo? Branch = null, int Count = 0);

    private Control SideRow(SideItem s)
    {
        if (s.Kind == SideKind.Section)
        {
            var d = new DockPanel { Height = 26, Margin = new Thickness(8, 6, 8, 0) };
            var count = Palette.Label(s.Count.ToString(CultureInfo.InvariantCulture), 11.5, Palette.TextDim);
            DockPanel.SetDock(count, Dock.Right);
            d.Children.Add(count);
            d.Children.Add(Palette.Label(s.Text, 12, Palette.TextDim));
            return d;
        }
        var b = s.Branch;
        bool current = b?.IsCurrent == true;
        var icon = s.Kind switch { SideKind.Remote => "remote", SideKind.Tag => "tag", _ => "branch" };
        var row = new DockPanel { Height = 26, Margin = new Thickness(8 + s.Depth * 16, 0, 8, 0) };
        if (b != null && s.Kind == SideKind.LocalBranch && (b.Ahead > 0 || b.Behind > 0))
        {
            var ab = Palette.Label((b.Ahead > 0 ? $"↑{b.Ahead}" : "") + (b.Behind > 0 ? $" ↓{b.Behind}" : ""), 11, Palette.TextDim);
            DockPanel.SetDock(ab, Dock.Right);
            row.Children.Add(ab);
        }
        row.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border { Width = 18, Child = Icons.Create(icon, 12, current ? Palette.StAdded : Palette.TextDim), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock
                {
                    Text = s.Text, Foreground = current ? Palette.StAdded : Palette.Text, FontWeight = current ? FontWeight.Bold : FontWeight.Normal,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        });
        if (b != null) row.ContextMenu = BranchMenu(s);
        ToolTip.SetTip(row, b?.Name);
        return row;
    }

    private Control CommitRow(CommitInfo c)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,140,122,80"), Height = 24, Background = Brushes.Transparent };
        var msg = new DockPanel();
        var graph = new GraphCell { Row = c.Graph, Width = _graphWidth, Height = 24 };
        DockPanel.SetDock(graph, Dock.Left);
        msg.Children.Add(graph);
        if (c.HasRefs)
        {
            var badges = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var r in c.Refs)
                badges.Children.Add(new Border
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
        Cell(c.Author, 1);
        Cell(c.DateText, 2);
        Cell(c.ShortSha, 3, mono: true);
        return grid;
    }

    private static Control FileRow(FileItem f)
    {
        var badge = new Border
        {
            Width = 16, Height = 16, CornerRadius = new CornerRadius(3), Background = Palette.StatusBrush(f.Status), Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = f.StatusLabel, FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = Palette.StatusBadgeFg, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, Height = 26, Margin = new Thickness(10, 0),
            Children =
            {
                badge,
                new TextBlock { Text = f.FileName, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = f.Directory, Foreground = Palette.TextDim, FontSize = 11.5, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center },
            },
        };
        ToolTip.SetTip(row, f.ToolTip);
        return row;
    }

    private ContextMenu BranchMenu(SideItem s)
    {
        var b = s.Branch!;
        var cur = _refs.CurrentBranch;
        var items = new List<MenuItem>();
        void Add(string header, Func<Task> action, bool enabled = true)
        {
            var mi = new MenuItem { Header = Terms.T(header), IsEnabled = enabled };
            mi.Click += async (_, _) => await action();
            items.Add(mi);
        }
        switch (s.Kind)
        {
            case SideKind.LocalBranch:
                Add(L("チェックアウト"), () => CheckoutAsync(b), !b.IsCurrent);
                Add(L($"'{b.Name}' を '{cur}' にマージ…"), () => IntegrateAsync(b.Name, rebase: false), !b.IsCurrent && cur != null);
                Add(L($"'{cur}' を '{b.Name}' にリベース…"), () => IntegrateAsync(b.Name, rebase: true), !b.IsCurrent && cur != null);
                break;
            case SideKind.RemoteBranch:
                Add(L("チェックアウト (ローカルブランチを作成)"), () => CheckoutAsync(b));
                Add(L($"'{b.Name}' を '{cur}' にマージ…"), () => IntegrateAsync(b.Name, rebase: false), cur != null);
                Add(L($"'{cur}' を '{b.Name}' にリベース…"), () => IntegrateAsync(b.Name, rebase: true), cur != null);
                break;
            case SideKind.Tag:
                Add(L("このタグをチェックアウト…"), () => RunOp(L("チェックアウト"), () => _repo!.CheckoutAsync(b.Name)));
                break;
        }
        return new ContextMenu { ItemsSource = items };
    }

    // ------------------------------------------------------------------ 起動・読み込み

    private readonly TaskCompletionSource _started = new();

    /// <summary>OS から渡されたフォルダを開く (macOS の Dock など)。起動の途中なら、終わるのを待ってから。</summary>
    public async Task OpenFromOsAsync(string path)
    {
        await _started.Task;
        await OpenRepoAsync(path);
    }

    private async Task OnStartupAsync()
    {
        if (Program.StartupRepo != null) await OpenRepoAsync(Program.StartupRepo);
        else ShowView(null);
        if (_repo != null && Program.StartView == "changes") ShowView(NavKind.Changes);
        if (Program.SelectIndex is { } si && si >= 0 && si < _commits.Count) _commitList.SelectedIndex = si;

        if (Program.ScreenshotPath is { } shot) await TakeScreenshotAsync(shot);
    }

    /// <summary>テスト・確認用: 読み込みを待って画面 (--dialog ならそのダイアログ) を PNG に保存して終了する。</summary>
    private async Task TakeScreenshotAsync(string path)
    {
        try
        {
            await Settle();
            if (Program.StartDialog is { } dlg && _repo != null && _refs.Current is { } cur)
            {
                var (kind, arg) = (dlg.Split(':', 2)[0], dlg.Contains(':') ? dlg.Split(':', 2)[1] : null);
                var d = kind == "pull"
                    ? new IntegrateDialog(_repo, _refs, cur, null, rebase: false, deliver: false, pull: true)
                    : new IntegrateDialog(_repo, _refs, cur, arg, rebase: kind == "rebase", deliver: kind == "deliver");
                var shown = d.ShowAsync(this);
                await Task.WhenAny(d.Ready, Task.Delay(15000));
                await Settle();
                if (Program.RunDialog)
                {
                    // --run-dialog: 既定の選択のまま実行して、結果の画面を撮る
                    d.Accept();
                    if (await shown is { } choice) await ExecuteIntegrateAsync(cur, choice, pull: kind == "pull");
                    await Settle();
                    Save(this, path);
                }
                else
                {
                    Save(d.Window, path);
                    d.Window.Close();
                }
            }
            else Save(this, path);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        Close();

        static async Task Settle()
        {
            for (int i = 0; i < 6; i++)
            {
                await Task.Delay(150);
                Dispatcher.UIThread.RunJobs();
            }
        }

        static void Save(TopLevel w, string file)
        {
            var scale = w.RenderScaling;
            var size = new PixelSize((int)Math.Ceiling(w.ClientSize.Width * scale), (int)Math.Ceiling(w.ClientSize.Height * scale));
            using var bmp = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
            bmp.Render(w);
            bmp.Save(file, PngBitmapEncoderOptions.Default);
            Console.WriteLine(file);
        }
    }

    private async Task OpenWithPromptAsync()
    {
        string? path = null;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Terms.T(L("リポジトリを開く")), AllowMultiple = false });
            path = folders.FirstOrDefault()?.TryGetLocalPath();
        }
        catch
        {
            // フォルダの選択画面を出せない環境 (ポータルや GTK がない) では、パスを入力してもらう
            var d = new Dialog(Terms.T(L("リポジトリを開く")), L("開く"));
            var box = d.AddTextBox(L("フォルダを入力してください。"), _repo?.Root ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (await d.ShowAsync(this)) path = box.Text;
        }
        if (!string.IsNullOrWhiteSpace(path)) await OpenRepoAsync(path.Trim());
    }

    private async Task OpenRepoAsync(string path)
    {
        var repo = await GitRepo.OpenAsync(path);
        if (repo == null)
        {
            ShowView(_repo == null ? null : (_nav.SelectedItem as NavItem)?.Kind);
            // git がない (macOS では、コマンドラインツールを入れるまで /usr/bin/git が失敗する) のを、リポジトリではないと言わない
            var hasGit = (await GitRunner.RunAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), new[] { "--version" })).Ok;
            var msg = hasGit ? Terms.T(L($"このフォルダは Git リポジトリではありません:\n{path}"))
                : OperatingSystem.IsMacOS() ? L("git を使えません。ターミナルで xcode-select --install を実行するか、Homebrew (brew install git) でインストールしてから、もう一度開いてください。")
                : L("git を使えません。git をインストールしてから、もう一度開いてください。");
            SetStatus(msg.Replace('\n', ' '));
            if (Program.ScreenshotPath == null) await Dialog.ShowMessageAsync(this, Terms.T(L("リポジトリを開く")), msg);
            return;
        }
        while (_refreshing) await Task.Delay(30);   // 前のリポジトリを読み込み中だと、下の RefreshAllAsync が何もせずに戻ってしまう
        _repo = repo;
        Title = $"{repo.Name} - Edamichi";
        _repoName.Text = repo.Name;
        if (!AppEnv.TestMode)
        {
            Program.AppSettings.AddRecent(repo.Root);
            Program.AppSettings.Save();
        }
        await RefreshAllAsync();
        if (_nav.SelectedItem == null) _nav.SelectedItem = _navHistory;
        var head = _commits.FindIndex(c => c.IsHead);
        if (_commits.Count > 0) _commitList.SelectedIndex = head >= 0 ? head : 0;
        if (_commitList.SelectedItem != null) _commitList.ScrollIntoView(_commitList.SelectedItem);
    }

    private bool _refreshing;

    /// <summary>参照・履歴・ステータスを読み直す。</summary>
    public async Task RefreshAllAsync()
    {
        if (_repo == null || _refreshing) return;
        _refreshing = true;
        try
        {
            var repo = _repo;
            var refs = await repo.GetRefsAsync();
            var commits = await repo.GetLogAsync(MaxCommits, refs);
            int lanes = await Task.Run(() => GraphBuilder.Build(commits));
            _refs = refs;
            _state = repo.GetState();

            var selectedSha = (_commitList.SelectedItem as CommitInfo)?.Sha;
            bool same = _commits.Count == commits.Count && _commits.Select(c => c.Sha + string.Join(",", c.Refs.Select(r => r.Name))).SequenceEqual(commits.Select(c => c.Sha + string.Join(",", c.Refs.Select(r => r.Name))));
            if (!same)
            {
                _commits = commits;
                _graphWidth = GraphCell.WidthFor(lanes);
                _commitList.ItemsSource = commits;
                var idx = selectedSha != null ? commits.FindIndex(c => c.Sha == selectedSha) : -1;
                if (idx >= 0) _commitList.SelectedIndex = idx;
            }

            _branchText.Text = (refs.CurrentBranch ?? (refs.HeadSha != null ? L("HEAD (切り離し) ") + refs.HeadSha[..8] : Terms.T(L("(コミットなし)"))));
            _countText.Text = Terms.T(commits.Count >= MaxCommits ? L($"{commits.Count:N0}+ コミット") : L($"{commits.Count:N0} コミット"));
            BuildBranches();
            await RefreshStatusAsync();
            UpdateToolbar();
        }
        finally { _refreshing = false; }
    }

    private void BuildBranches()
    {
        var items = new List<SideItem>();
        items.Add(new SideItem(SideKind.Section, Terms.T(Pick("ブランチ", "Branches")), 0, Count: _refs.Locals.Count));
        foreach (var b in _refs.Locals) items.Add(new SideItem(SideKind.LocalBranch, b.Name, 1, b));
        items.Add(new SideItem(SideKind.Section, Terms.T(L("リモート")), 0, Count: _refs.Remotes.Count));
        foreach (var rn in _refs.RemoteNames)
        {
            items.Add(new SideItem(SideKind.Remote, rn, 1));
            foreach (var b in _refs.Remotes.Where(b => b.Remote == rn)) items.Add(new SideItem(SideKind.RemoteBranch, b.ShortName, 2, b));
        }
        items.Add(new SideItem(SideKind.Section, Terms.T(Pick("タグ", "Tags")), 0, Count: _refs.Tags.Count));
        foreach (var t in _refs.Tags) items.Add(new SideItem(SideKind.Tag, t.Name, 1, t));
        _branches.ItemsSource = items;
    }

    private async Task RefreshStatusAsync()
    {
        if (_repo == null) return;
        var status = await _repo.GetStatusAsync();
        var keyU = (_unstagedList.SelectedItem as FileItem)?.Path;
        var keyS = (_stagedList.SelectedItem as FileItem)?.Path;
        _unstaged = status.Where(e => e.HasUnstaged).Select(e => FileItem.FromStatus(e, staged: false)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        _staged = status.Where(e => e.HasStaged).Select(e => FileItem.FromStatus(e, staged: true)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        _unstagedList.ItemsSource = _unstaged;
        _stagedList.ItemsSource = _staged;
        if (keyU != null) _unstagedList.SelectedItem = _unstaged.FirstOrDefault(f => f.Path == keyU);
        if (keyS != null) _stagedList.SelectedItem = _staged.FirstOrDefault(f => f.Path == keyS);
        _unstagedHeader.Text = Terms.T(L($"未ステージ ({_unstaged.Count})"));
        _stagedHeader.Text = Terms.T(L($"ステージ済み ({_staged.Count})"));
        _commitBtn.Content = Terms.T(_staged.Count > 0 ? L($"コミット ({_staged.Count})") : L("コミット"));
        _commitBtn.IsEnabled = _staged.Count > 0;
        _navChanges.Count = _unstaged.Count + _staged.Count(s => !_unstaged.Any(u => u.Path == s.Path));
        var sel = _nav.SelectedItem;
        _nav.ItemsSource = new[] { _navChanges, _navHistory };
        _nav.SelectedItem = sel;
        if (_changesPanel.IsVisible && _unstagedList.SelectedItem == null && _stagedList.SelectedItem == null)
        {
            if (_unstaged.Count > 0) _unstagedList.SelectedIndex = 0;
            else if (_staged.Count > 0) _stagedList.SelectedIndex = 0;
            else _changesDiff.Clear(L("変更はありません"));
        }
        UpdateBanner();
    }

    private void UpdateBanner()
    {
        int conflicts = _unstaged.Count(f => f.IsConflict);
        if (_repo == null || _state == RepoState.Normal && conflicts == 0) { _banner.IsVisible = false; return; }
        _banner.IsVisible = true;
        var what = _state switch
        {
            RepoState.Merging => L($"マージ中です ({_repo.GetIncomingName() ?? "MERGE_HEAD"} → {_refs.CurrentBranch ?? "HEAD"})。"),
            RepoState.Rebasing => L($"リベース中です ({_repo.GetIncomingName() ?? L("ブランチ")} を付け替え中)。"),
            RepoState.CherryPicking => L("チェリーピック中です。"),
            RepoState.Reverting => L("リバート中です。"),
            _ => L("変更を取り込んだときにコンフリクトが発生しました。"),
        };
        // この版 (Linux・macOS) にはコンフリクトの解決の画面がないので、エディタなどで解決してステージしてもらう
        var next = conflicts > 0
            ? L($"コンフリクトが {conflicts} ファイルあります。エディタで解決してからステージしてください (この版には解決の画面はありません)。")
            : _state == RepoState.Merging ? L("すべてのコンフリクトを解決しました。「マージをコミット」で完了します。")
            : L("すべてのコンフリクトを解決しました。「続行」で次へ進みます。");
        _bannerText.Text = Terms.T(what + " " + next);
        _bannerContinue.IsVisible = _bannerAbort.IsVisible = _state != RepoState.Normal;
        _bannerContinue.IsEnabled = conflicts == 0;
        _bannerContinue.Content = Terms.T(_state == RepoState.Merging ? L("マージをコミット") : L("続行"));
    }

    private void UpdateToolbar()
    {
        bool open = _repo != null;
        foreach (var b in new[] { _fetchBtn, _pullBtn, _pushBtn, _mergeBtn, _refreshBtn }) b.IsEnabled = open;
        _pullBtn.IsEnabled = open && _refs.Current?.Upstream != null;
        _pushBtn.IsEnabled = open && _refs.Current != null && _refs.RemoteNames.Count > 0;
        _mergeBtn.IsEnabled = open && _refs.Current != null;
    }

    private void ShowView(NavKind? kind)
    {
        _startPage.IsVisible = _repo == null;
        _historyPanel.IsVisible = _repo != null && kind != NavKind.Changes;
        _changesPanel.IsVisible = _repo != null && kind == NavKind.Changes;
        var item = kind == NavKind.Changes ? _navChanges : kind == NavKind.History ? _navHistory : null;
        if (item != null && _nav.SelectedItem != item) _nav.SelectedItem = item;
        if (_changesPanel.IsVisible && _unstagedList.SelectedItem == null && _stagedList.SelectedItem == null)
        {
            if (_unstaged.Count > 0) _unstagedList.SelectedIndex = 0;
            else if (_staged.Count > 0) _stagedList.SelectedIndex = 0;
            else _changesDiff.Clear(L("変更はありません"));
        }
    }

    // ------------------------------------------------------------------ 履歴・詳細・差分

    private async Task OnCommitSelectedAsync()
    {
        if (_repo == null || _commitList.SelectedItem is not CommitInfo c) return;
        var req = ++_detailReq;
        var detail = await _repo.GetCommitDetailAsync(c.Sha);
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
        _commitFiles.ItemsSource = detail.Files;
        if (detail.Files.Count > 0) _commitFiles.SelectedIndex = 0;
        else _commitDiff.Clear(L("変更されたファイルはありません"));
    }

    private async Task OnCommitFileSelectedAsync()
    {
        if (_repo == null || _detail is not { } detail || _commitFiles.SelectedItem is not FileItem f) return;
        var req = ++_diffReq;
        var bytes = await _repo.GetCommitFileDiffAsync(detail.Sha, detail.Parents.FirstOrDefault(), f);
        if (req == _diffReq) _commitDiff.Show(f, bytes);
    }

    private async Task OnChangeSelectedAsync(ListBox list)
    {
        if (_repo == null || list.SelectedItem is not FileItem f) return;
        // もう片方の一覧の選択は外す (差分は 1 つだけ)
        var other = list == _unstagedList ? _stagedList : _unstagedList;
        other.SelectedItem = null;
        var req = ++_diffReq;
        var bytes = await _repo.GetWorkingDiffAsync(f);
        if (req == _diffReq) _changesDiff.Show(f, bytes);
    }

    private void OnBranchSelected()
    {
        // ブランチを選ぶと、その先端のコミットを履歴で選ぶ
        if (_branches.SelectedItem is not SideItem { Branch: { } b }) return;
        var idx = _commits.FindIndex(c => c.Sha == b.Sha);
        if (idx < 0) return;
        ShowView(NavKind.History);
        _commitList.SelectedIndex = idx;
        _commitList.ScrollIntoView(_commits[idx]);
    }

    private async Task OnBranchDoubleTapped()
    {
        // ダブルクリックでブランチを切り替える
        if (_branches.SelectedItem is SideItem { Branch: { } b } s && s.Kind is SideKind.LocalBranch or SideKind.RemoteBranch && !b.IsCurrent)
            await CheckoutAsync(b);
    }

    // ------------------------------------------------------------------ 操作

    private void SetStatus(string text) => _statusText.Text = text;

    /// <summary>git の操作を実行し、失敗したらメッセージを出す。終わったら読み直す (full = false ならステータスだけ)。</summary>
    private async Task<bool> RunOp(string name, Func<Task> op, bool full = true)
    {
        if (_repo == null) return false;
        SetStatus(Terms.T(L($"{name}しています…")));
        bool ok = true;
        try { await op(); SetStatus(Terms.T(L($"✓ {name}しました"))); }
        catch (Exception ex)
        {
            ok = false;
            var fail = ex.Message.Split('\n')[0];
            SetStatus(Terms.T(L($"✗ {name}に失敗しました — {fail}")));
            if (Program.ScreenshotPath != null) Console.Error.WriteLine(ex.Message);   // 撮影中はダイアログを出さない
            else await Dialog.ShowMessageAsync(this, Terms.T(name), ex.Message);
        }
        if (full) await RefreshAllAsync();
        else await RefreshStatusAsync();
        return ok;
    }

    private async Task CheckoutAsync(BranchInfo b)
    {
        if (b.Kind == RefKind.RemoteBranch)
        {
            // リモートブランチ: 同じ名前のローカルブランチがあればそれに、なければ追跡するブランチを作って切り替える
            var local = _refs.Locals.FirstOrDefault(l => l.Upstream == b.Name || l.Name == b.ShortName);
            if (local != null) await RunOp(L("チェックアウト"), () => _repo!.CheckoutAsync(local.Name));
            else await RunOp(L("チェックアウト"), () => _repo!.CheckoutTrackingAsync(b.Name, b.ShortName));
            return;
        }
        await RunOp(L("チェックアウト"), () => _repo!.CheckoutAsync(b.Name));
    }

    private async Task IntegrateAsync(string? target, bool rebase)
    {
        if (_repo == null) return;
        var cur = _refs.Current;
        if (cur == null) { await Dialog.ShowMessageAsync(this, Terms.T(L("マージ")), L("ブランチがチェックアウトされていません (HEAD が切り離されています)。")); return; }
        if (target == null && !_refs.Locals.Any(b => !b.IsCurrent) && _refs.Remotes.Count == 0)
        {
            await Dialog.ShowMessageAsync(this, Terms.T(L("マージ")), L("取り込めるブランチがありません。"));
            return;
        }
        var choice = await new IntegrateDialog(_repo, _refs, cur, target, rebase, deliver: false).ShowAsync(this);
        if (choice != null) await ExecuteIntegrateAsync(cur, choice, pull: false);
    }

    /// <summary>取り込みのダイアログで選んだ内容を実行する。</summary>
    private async Task ExecuteIntegrateAsync(BranchInfo cur, IntegrateChoice choice, bool pull)
    {
        if (_repo == null) return;
        if (pull)
        {
            await RunOp(L("プル"), () => _repo.PullAsync(choice.Rebase));
            return;
        }
        if (choice.Goal == IntegrateGoal.Deliver)
        {
            // 入れる: 相手のブランチに切り替えてから、いまのブランチをマージする
            if (choice.DeliverLocal == null || choice.Rebase) return;
            if (!await RunOp(L("チェックアウト"), () => _repo.CheckoutAsync(choice.DeliverLocal))) return;
            await RunOp(L("マージ"), () => _repo.MergeAsync(cur.Name, choice.Mode));
            return;
        }
        if (choice.Rebase) await RunOp(L("リベース"), () => _repo.RebaseAsync(choice.Target));
        else await RunOp(L("マージ"), () => _repo.MergeAsync(choice.Target, choice.Mode));
    }

    private async Task PullAsync()
    {
        if (_repo == null || _refs.Current is not { Upstream: not null } cur) return;
        var d = new IntegrateDialog(_repo, _refs, cur, null, rebase: Program.AppSettings.PullRebase, deliver: false, pull: true);
        var choice = await d.ShowAsync(this);
        if (choice != null) await ExecuteIntegrateAsync(cur, choice, pull: true);
    }

    private async Task PushAsync()
    {
        if (_repo == null || _refs.Current is not { } cur) return;
        // 上流があればそこへ、なければ最初のリモートへ同じ名前で (上流に設定する)
        var remote = cur.Upstream != null ? cur.Upstream.Split('/')[0] : _refs.RemoteNames.Contains("origin") ? "origin" : _refs.RemoteNames.First();
        var remoteBranch = cur.Upstream != null && cur.Upstream.StartsWith(remote + "/", StringComparison.Ordinal) ? cur.Upstream[(remote.Length + 1)..] : cur.Name;
        var d = new Dialog(Terms.T(L("プッシュ")), Terms.T(L("プッシュ")));
        d.AddText((cur.Upstream != null ? Terms.T(L($"{cur.Ahead} 件のコミットをプッシュします")) + "\n" : "") + $"{cur.Name} → {remote}/{remoteBranch}");
        if (!await d.ShowAsync(this)) return;
        await RunOp(L("プッシュ"), () => _repo.PushAsync(remote, cur.Name, remoteBranch, setUpstream: cur.Upstream == null, force: false, followTags: false));
    }

    private async Task CommitAsync()
    {
        if (_repo == null) return;
        var summary = _summary.Text?.Trim() ?? "";
        if (summary.Length == 0) { await Dialog.ShowMessageAsync(this, Terms.T(L("コミット")), Terms.T(L("コミットメッセージ (概要) を入力してください。"))); return; }
        var desc = _description.Text?.Trim() ?? "";
        var message = desc.Length > 0 ? summary + "\n\n" + desc : summary;
        if (await RunOp(L("コミット"), () => _repo.CommitAsync(message, amend: false)))
        {
            _summary.Text = "";
            _description.Text = "";
        }
    }
}
