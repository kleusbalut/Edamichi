using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.GitHub;

namespace Edamichi.Linux.Views;

/// <summary>
/// GitHub のプルリクエスト / Issue の画面 (Windows 版の GitHubView に相当)。ここは一覧: 絞り込み・並び順・検索・続きの読み込み・自動更新。
/// 詳細は GitHubPanel.Detail.cs、レビューは GitHubPanel.Review.cs、マージは GitHubPanel.Merge.cs。
/// </summary>
public sealed partial class GitHubPanel : Grid
{
    private readonly RepoView _view;
    private MainWindow Window => _view.Window;
    private GitHubService? _svc;
    private bool _pulls = true, _loaded, _applyingFilter;
    private bool? _filterKind;
    private string _state = "open", _mine = "";
    private GhSort _sort = GhSort.Default;

    private readonly Segment _mineSeg, _stateSeg;
    private readonly ComboBox _sortBox = new() { Width = 170, MinHeight = 0, Height = 28, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _new, _emptyNew, _login, _more;
    private readonly TextBox _search = new() { PlaceholderText = L("検索 (番号・タイトル・本文・作成者・ラベル)"), MinHeight = 0, Height = 28, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single };
    private readonly TextBlock _footer = Palette.Label("", 11, Palette.TextDim), _message = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = Palette.TextDim };
    private readonly Border _footerBar;
    private readonly StackPanel _messagePanel;

    public GitHubPanel(RepoView view)
    {
        _view = view;
        Background = Palette.Bg0;
        RowDefinitions = new RowDefinitions("Auto,*");
        ColumnDefinitions = new ColumnDefinitions("360,5,*");
        ColumnDefinitions[0].MinWidth = 240;

        // ---- 上の段: 自分の作業・状態・並び順・作成
        _mineSeg = new Segment(("", L("すべて"), null), ("author:@me", L("自分が作成"), L("自分が作成したもの")),
            ("review-requested:@me", L("レビュー依頼"), L("自分にレビューが依頼されているプルリクエスト")), ("assignee:@me", L("担当"), L("自分が担当者になっているもの")));
        _stateSeg = new Segment(("open", Terms.State("open"), null), ("closed", Terms.State("closed"), null), ("all", L("すべて"), null));
        _stateSeg.Tint("open", Palette.GhOpenFg);
        _stateSeg.Tint("closed", Palette.GhDoneFg);
        _mineSeg.Changed += async v => { _mine = v; await FilterChangedAsync(); };
        _stateSeg.Changed += async v => { _state = v; await FilterChangedAsync(); };
        _sortBox.ItemsSource = GhSort.Options;
        ToolTip.SetTip(_sortBox, L("並び順 (作成日時・更新日時・番号)。選んだ順番は保存されます"));
        _sortBox.SelectionChanged += async (_, _) =>
        {
            if (_applyingFilter || _sortBox.SelectedItem is not GhSortOption o) return;
            _sort = GhSort.Parse(o.Id);
            await FilterChangedAsync();
        };
        _new = new Button { Classes = { "accent" }, VerticalAlignment = VerticalAlignment.Center };
        _new.Click += async (_, _) => await CreateAsync();
        DockPanel.SetDock(_new, Dock.Right);
        var filters = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _mineSeg, _stateSeg, _sortBox } };
        var bar = new Border { Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 6), Child = new DockPanel { Children = { _new, filters } } };
        SetColumnSpan(bar, 3);
        Children.Add(bar);

        // ---- 一覧
        _search.TextChanged += async (_, _) => await OnSearchChangedAsync();
        _search.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(_search.Text)) { e.Handled = true; _search.Text = ""; }
            else if (e.Key == Key.Enter) { e.Handled = true; await RunSearchAsync(); }   // 待たずにすぐ検索
        }, RoutingStrategies.Tunnel);
        var searchBar = new Border { BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(10, 7), Child = _search };
        _more = Palette.LinkButton("", async () => { _moreError = null; await LoadMoreAsync(); });
        DockPanel.SetDock(_more, Dock.Right);
        _footerBar = new Border { BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 3, 8, 3), IsVisible = false, Child = new DockPanel { Children = { _more, _footer } } };
        _list.ItemTemplate = new FuncDataTemplate<GhItem>((i, _) => i == null ? new Panel() : ItemRow(i), supportsRecycling: false);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.SelectionChanged += async (_, _) => { if (_list.SelectedItem is GhItem i && !IsShown(i)) await LoadDetailAsync(i.Number, i.IsPull); };
        _list.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => { if (_moreError == null) CheckNeedMore(); });
        _login = new Button { Content = L("GitHub にログイン…"), HorizontalAlignment = HorizontalAlignment.Center };
        _login.Click += async (_, _) => await Window.LoginInBrowserAsync(_svc?.Repo.Host ?? "github.com");
        _emptyNew = new Button { Classes = { "accent" }, HorizontalAlignment = HorizontalAlignment.Center };
        _emptyNew.Click += async (_, _) => await CreateAsync();
        _messagePanel = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24), Children = { _message, _login, _emptyNew } };
        DockPanel.SetDock(searchBar, Dock.Top);
        DockPanel.SetDock(_footerBar, Dock.Bottom);
        var left = new DockPanel { Background = Palette.Bg1, Children = { searchBar, _footerBar, new Panel { Children = { _list, _messagePanel } } } };
        SetRow(left, 1);
        Children.Add(left);
        var split = new GridSplitter { Background = Palette.Bg1, ResizeDirection = GridResizeDirection.Columns };
        SetRow(split, 1);
        SetColumn(split, 1);
        Children.Add(split);

        var detail = BuildDetail();
        SetRow(detail, 1);
        SetColumn(detail, 2);
        Children.Add(detail);

        _autoTimer.Tick += async (_, _) => { if (IsVisible && Window.IsActive) await RefreshAsync(quiet: true); };
        _checksTimer.Tick += async (_, _) => await PollChecksAsync();
        _searchTimer.Tick += async (_, _) => await RunSearchAsync();
    }

    /// <summary>横に並んだ、1 つを選ぶボタン。</summary>
    private sealed class Segment : Border
    {
        private readonly Dictionary<string, ToggleButton> _buttons = new();
        private readonly Dictionary<string, IBrush> _tints = new();
        public event Action<string>? Changed;
        public string Value { get; private set; } = "";

        public Segment(params (string Key, string Text, string? Tip)[] options)
        {
            (CornerRadius, BorderBrush, BorderThickness, Background) = (new CornerRadius(4), Palette.BorderBrush, new Thickness(1), Palette.Bg0);
            (Padding, Margin, VerticalAlignment) = (new Thickness(1), new Thickness(0, 0, 10, 0), VerticalAlignment.Center);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (key, text, tip) in options)
            {
                var b = IntegrateDialog.SegButton(text, tip);
                b.Padding = new Thickness(10, 2);
                b.Click += (_, _) => { if (key == Value) Select(key); else { Select(key); Changed?.Invoke(key); } };
                _buttons[key] = b;
                row.Children.Add(b);
            }
            Child = row;
            Select(options[0].Key);
        }

        public ToggleButton Button(string key) => _buttons[key];
        public TextBlock TextOf(string key) => (TextBlock)_buttons[key].Content!;

        /// <summary>選んでいないときの文字の色 (選ぶとアクセントの色の背景になるので、白にする)。</summary>
        public void Tint(string key, IBrush color)
        {
            _tints[key] = color;
            Select(Value);
        }

        /// <summary>選ぶ (Changed は呼ばない)。</summary>
        public void Select(string key)
        {
            Value = key;
            foreach (var (k, b) in _buttons) b.IsChecked = k == key;
            foreach (var (k, color) in _tints) TextOf(k).Foreground = k == key ? Brushes.White : color;
        }
    }

    public void Configure(GitHubService svc)
    {
        _svc = svc;
        _loaded = false;
        _filterKind = null;   // 次の ShowKindAsync で、その種類の絞り込みを読み直す
        ClearDetail();
    }

    internal bool ShowingPulls => _pulls;

    private Task CreateAsync() => _pulls ? _view.CreatePullRequestAsync(null) : _view.CreateIssueAsync();

    /// <summary>プルリクエスト / Issue の一覧を出す (初回・種類が変わったときに読み込む)。</summary>
    public async Task ShowKindAsync(bool pulls, bool reload = false)
    {
        bool changed = pulls != _pulls;
        _pulls = pulls;
        if (_filterKind != pulls) ApplyFilter(pulls);
        _new.Content = Terms.T(pulls ? L("＋ プルリクエストを作成") : L("＋ Issue を作成"));
        _emptyNew.Content = Terms.T(pulls ? L("プルリクエストを作成") : L("Issue を作成"));
        _mineSeg.Button("review-requested:@me").IsVisible = pulls;
        if (changed && _current != null && _current.IsPull != pulls) ClearDetail();   // 前の種類で開いていたものを残さない
        if (changed || reload || !_loaded) await LoadListAsync();
        else if (DateTime.Now - _lastLoad > TimeSpan.FromSeconds(60)) await RefreshAsync(quiet: true);   // しばらくぶりに開いた
    }

    // ---- 絞り込み (プルリクエストと Issue で別々に覚える)

    private static GhListFilter FilterOf(bool pulls)
    {
        var s = Program.AppSettings;
        return pulls ? s.GitHubPullsFilter ??= new GhListFilter { Sort = s.GitHubSort } : s.GitHubIssuesFilter ??= new GhListFilter { Sort = s.GitHubSort };
    }

    private void ApplyFilter(bool pulls)
    {
        var f = FilterOf(pulls);
        _filterKind = pulls;
        _state = f.State is "open" or "closed" or "all" ? f.State : "open";
        _mine = f.Mine is "author:@me" or "assignee:@me" || pulls && f.Mine == "review-requested:@me" ? f.Mine : "";
        _sort = GhSort.Parse(f.Sort);
        _applyingFilter = true;
        _stateSeg.Select(_state);
        _mineSeg.Select(_mine);
        _sortBox.SelectedItem = GhSort.Options.First(o => o.Id == _sort.Id);
        _applyingFilter = false;
    }

    private async Task FilterChangedAsync()
    {
        if (_svc == null) return;
        var f = FilterOf(_pulls);
        (f.State, f.Mine, f.Sort) = (_state, _mine, _sort.Id);
        Program.AppSettings.Save();
        await LoadListAsync();
    }

    // ---- 更新 (F5・自動)

    private readonly DispatcherTimer _autoTimer = new();
    private DateTime _lastLoad = DateTime.MinValue;
    private Task _refreshing = Task.CompletedTask;

    /// <summary>自動更新の間隔 (分)。0 = オフ。自動フェッチと同じ設定を使う。</summary>
    public void SetAutoRefresh(int minutes)
    {
        _autoTimer.Stop();
        if (minutes <= 0 || AppEnv.TestMode) return;
        _autoTimer.Interval = TimeSpan.FromMinutes(minutes);
        _autoTimer.Start();
    }

    /// <summary>
    /// 一覧と、表示中のものを読み直す。quiet = 自動更新: 読み込み中の表示を出さず、変わっていなければ何もしない。
    /// 読み直しの途中に手で更新したときは、終わってからもう一度読み直す (押した更新が消えないように)。
    /// </summary>
    public async Task RefreshAsync(bool quiet = false)
    {
        if (_svc == null || !_loaded) return;
        while (!_refreshing.IsCompleted)
        {
            if (quiet) return;
            await _refreshing;
        }
        await (_refreshing = RefreshCoreAsync(quiet));
    }

    private async Task RefreshCoreAsync(bool quiet)
    {
        var cur = _current;
        await LoadListAsync(keepView: true);
        if (cur == null || _current?.Number != cur.Number) return;
        var fresh = _items.FirstOrDefault(i => i.Number == cur.Number && i.IsPull == cur.IsPull);
        if (!quiet || fresh == null || fresh.UpdatedAt != cur.UpdatedAt) await LoadDetailAsync(cur.Number, cur.IsPull, keepView: true);
        else if (_checksRunning) await PollChecksAsync();   // CI の実行中は結果だけ見に行く
    }

    /// <summary>ウィンドウに戻ってきた: 自動更新がオンで、前回から 30 秒以上たっていれば読み直す。</summary>
    public Task OnActivatedAsync() =>
        _autoTimer.IsEnabled && IsVisible && DateTime.Now - _lastLoad >= TimeSpan.FromSeconds(30) ? RefreshAsync(quiet: true) : Task.CompletedTask;

    /// <summary>使うアカウントが変わった: 新しいアカウントで読み直す。</summary>
    public async Task OnAccountChangedAsync()
    {
        _me = null;
        if (_loaded) await RefreshAsync();
    }

    public void StopTimers()
    {
        foreach (var t in new[] { _autoTimer, _checksTimer, _searchTimer }) t.Stop();
    }

    // ---- 読み込み (スクロールで続きを読む・GitHub 全体を検索)

    private int _listReq, _countReq, _page, _total = -1;
    private bool _hasMore, _loadingMore, _previewing;
    private string? _moreError;
    /// <summary>GitHub で検索中の文字 (空 = ふつうの一覧)。_previewing: 入力直後で、読み込み済みの中から絞り込んで見せている。</summary>
    private string _query = "", _listKey = "";
    private List<GhItem> _items = new(), _listItems = new();
    private ObservableCollection<GhItem> _shown = new();
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };

    private string FilterKey => $"{_pulls}|{_state}|{_mine}|{_sort.Id}";

    private Task<GhPage> FetchPageAsync(GitHubClient client, int page)
    {
        var q = (_mine + " " + GhItemSearch.Terms(_query)).Trim();
        return q.Length > 0 ? client.SearchPageAsync(_pulls, q, _state, _sort, page)
            : _pulls ? client.ListPullsPageAsync(_state, _sort, page) : client.ListIssuesPageAsync(_state, _sort, page);
    }

    /// <param name="keepView">更新: 読み込み中の表示を出さず、読み込み済みのページ数分を読み直して、スクロールの位置を保つ。</param>
    private async Task LoadListAsync(int? select = null, bool keepView = false)
    {
        if (_svc == null) return;
        var req = ++_listReq;
        _loaded = true;
        _previewing = false;
        _moreError = null;
        if (!keepView || _items.Count == 0) ShowMessage(_query.Length > 0 ? L("GitHub で検索しています…") : L("読み込んでいます…"));
        try
        {
            var client = await _svc.GetClientAsync();
            // 多すぎるときは先頭 6 ページだけ読み直し、残りは手元のものを残す
            int pages = keepView ? Math.Clamp(_page, 1, 6) : 1, got = 0;
            var all = new List<GhItem>();
            GhPage page;
            do
            {
                page = await FetchPageAsync(client, ++got);
                all.AddRange(page.Items);
            } while (page.HasMore && got < pages);
            bool more = page.HasMore;
            // 番号で検索したとき (#123 / 123): 条件に合えば、その番号のものも出す
            if (_query.Length > 0 && _mine.Length == 0 && int.TryParse(GhItemSearch.Terms(_query), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                try
                {
                    var hit = _pulls ? await client.GetPullAsync(number) : await client.GetIssueAsync(number);
                    if ((_pulls ? hit.IsPull : hit.PullRequestLink == null) && (_state == "all" || hit.State == _state)) all.Insert(0, hit);
                }
                catch (GitHubException) { /* その番号はない */ }
            }
            if (req != _listReq) return;
            if (keepView && _page > got && more)
            {
                all.AddRange(_items);
                (got, more) = (_page, _hasMore);
            }
            // GitHub の検索はタイトル・本文・コメントが対象なので、作成者・ラベル・ブランチ名での一致を読み込み済みの一覧から補う
            if (_query.Length > 0 && _listKey == FilterKey) all.AddRange(_listItems.Where(i => GhItemSearch.Matches(i, _query)));
            var items = all.DistinctBy(i => i.Number).ToList();
            if (_query.Length > 0 || keepView) items = _sort.Apply(items);
            (_lastLoad, _page, _hasMore, _total) = (DateTime.Now, got, more, page.Total);
            if (_query.Length == 0) (_listItems, _listKey) = (items, FilterKey);
            if (!keepView || Signature(items) != Signature(_items))
            {
                var offset = keepView ? _list.Scroll?.Offset : null;
                _items = items;
                ShowItems();
                if (offset is { } o) Dispatcher.UIThread.Post(() => { if (_list.Scroll is { } sc) sc.Offset = o; }, DispatcherPriority.Loaded);
            }
            else UpdateFooter();
            _ = LoadMineCountsAsync();
            if (select is { } n) await LoadDetailAsync(n, _pulls);
            else if (!keepView && _current is { } c && !_items.Any(i => i.Number == c.Number && i.IsPull == c.IsPull)) ClearDetail();   // 一覧から消えたものを残さない
            CheckNeedMore();
        }
        catch (GitHubException ex)
        {
            if (req != _listReq) return;
            if (keepView && _items.Count > 0) { _view.ReportGitHubError(L("更新"), ex); return; }   // 更新の失敗では一覧を消さない
            _items = new();
            _hasMore = false;
            _list.ItemsSource = _shown = new();
            ClearDetail();
            UpdateFooter();
            bool login = ex.Status == System.Net.HttpStatusCode.Unauthorized;
            ShowMessage(ex.Message, login: login);
            if (login) _svc.Reset();
        }
    }

    private static string Signature(IEnumerable<GhItem> items) => string.Join("|", items.Select(i => $"{i.Number}:{i.UpdatedAt.UtcTicks}:{i.State}:{i.Comments}"));

    private async Task LoadMoreAsync()
    {
        if (_svc == null || _loadingMore || !_hasMore || _previewing) return;
        var req = _listReq;
        _loadingMore = true;
        UpdateFooter();
        try
        {
            var page = await FetchPageAsync(await _svc.GetClientAsync(), _page + 1);
            if (req == _listReq)
            {
                _page++;
                _hasMore = page.HasMore;
                if (page.Total >= 0) _total = page.Total;
                var have = _items.Select(i => i.Number).ToHashSet();
                foreach (var i in page.Items.Where(i => have.Add(i.Number)))
                {
                    SetDrafts(i);
                    _items.Add(i);
                    _shown.Add(i);   // 後ろに足すだけ (スクロールの位置と選択はそのまま)
                }
            }
        }
        catch (GitHubException ex) { if (req == _listReq) _moreError = ex.Message; }
        finally { _loadingMore = false; }
        if (req != _listReq) return;
        UpdateFooter();
        if (_moreError == null) CheckNeedMore();
    }

    /// <summary>一覧が画面を埋めていない、または下端に近ければ、続きを読む。</summary>
    private void CheckNeedMore() => Dispatcher.UIThread.Post(() =>
    {
        if (!_hasMore || _loadingMore || _previewing || !IsVisible || _list.Scroll is not { Viewport.Height: > 0 } sc) return;
        if (sc.Extent.Height - sc.Viewport.Height - sc.Offset.Y <= sc.Viewport.Height * 0.5) _ = LoadMoreAsync();
    }, DispatcherPriority.Background);

    /// <summary>「自分の作業」のボタンに、オープンなものの数を出す。</summary>
    private async Task LoadMineCountsAsync()
    {
        if (_svc == null) return;
        var req = ++_countReq;
        bool pulls = _pulls;
        try
        {
            var queries = new[] { (pulls, "author:@me"), (pulls, "assignee:@me"), (true, "review-requested:@me") };
            var c = await (await _svc.GetClientAsync()).OpenCountsAsync(pulls ? queries : queries[..2]);
            if (req != _countReq) return;
            _mineSeg.TextOf("author:@me").Text = L($"自分が作成 ({c[0]})");
            _mineSeg.TextOf("assignee:@me").Text = L($"担当 ({c[1]})");
            if (!pulls) return;
            _mineSeg.TextOf("review-requested:@me").Text = L($"レビュー依頼 ({c[2]})");
            _mineSeg.TextOf("review-requested:@me").FontWeight = c[2] > 0 ? FontWeight.SemiBold : FontWeight.Normal;
        }
        catch (GitHubException) { /* 件数は出せなくても一覧は使える */ }
    }

    // ---- 検索

    /// <summary>入力するとすぐに読み込み済みの中から絞り込み、少し待って GitHub 全体を検索する。空にするとふつうの一覧に戻る。</summary>
    private async Task OnSearchChangedAsync()
    {
        if (_svc == null) return;
        var q = _search.Text?.Trim() ?? "";
        _searchTimer.Stop();
        if (q == _query && !_previewing) return;
        if (q.Length == 0)
        {
            _query = "";
            await LoadListAsync();
            return;
        }
        _previewing = true;
        ShowItems();
        _searchTimer.Start();
    }

    private async Task RunSearchAsync()
    {
        _searchTimer.Stop();
        if (_search.Text?.Trim() is not { Length: > 0 } q) return;
        _query = q;
        await LoadListAsync();
    }

    private async Task SearchForAsync(string query)
    {
        _search.Text = query;
        await RunSearchAsync();
    }

    private Task SearchByAuthorAsync(string login) => SearchForAsync($"author:{login}");
    private Task FilterByLabelAsync(string name) => SearchForAsync(name.Contains(' ') ? $"label:\"{name}\"" : $"label:{name}");

    // ---- 表示

    private void ShowMessage(string? text, bool login = false, bool create = false)
    {
        _messagePanel.IsVisible = text != null;
        _message.Text = text == null ? "" : Terms.T(text);
        (_login.IsVisible, _emptyNew.IsVisible) = (login, create);
    }

    private void ShowItems()
    {
        var q = _search.Text?.Trim() ?? "";
        var list = _previewing ? _items.Where(i => GhItemSearch.Matches(i, q)).ToList() : _items;
        foreach (var i in list) SetDrafts(i);
        _list.ItemsSource = _shown = new ObservableCollection<GhItem>(list);
        SyncListSelection();
        var what = _pulls ? L("プルリクエスト") : "Issue";
        ShowMessage(list.Count > 0 || _previewing ? null
            : _query.Length > 0 ? L($"「{_query}」に一致する{what}はありません")
            : _mine.StartsWith("review", StringComparison.Ordinal) ? L("レビューを依頼されているものはありません")
            : _mine.StartsWith("author", StringComparison.Ordinal) ? L($"自分が作成した{what}はありません")
            : _mine.StartsWith("assignee", StringComparison.Ordinal) ? L($"自分が担当の{what}はありません")
            : _state == "open" ? L($"オープンな{what}はありません") : L("ありません"),
            create: q.Length == 0 && (_mine.Length == 0 || _mine.StartsWith("author", StringComparison.Ordinal)));
        _placeholder.Text = list.Count == 0 ? "" : L("左の一覧から選んでください");
        UpdateFooter();
    }

    /// <summary>一覧の下の 1 行: 何件表示しているか・続きを読み込み中か・検索の範囲。</summary>
    private void UpdateFooter()
    {
        var what = _pulls ? L("プルリクエスト") : " Issue ";
        int n = _shown.Count;
        var text = _previewing ? L($"読み込み済みの {_items.Count} 件から絞り込み中 … GitHub 全体を検索しています")
            : _loadingMore ? L($"{n} 件を表示中 … 続きを読み込んでいます")
            : _moreError != null ? L("続きを読み込めませんでした: ") + _moreError
            : _query.Length > 0 ? L("GitHub 全体から検索: ") + (_total >= 0 ? L($"{Math.Max(_total, n)} 件中 {n} 件を表示") : L($"{n} 件")) + (_hasMore ? L(" ・ スクロールで続きを表示") : "")
            : n == 0 ? "" : _hasMore ? L($"{n} 件を表示中 ・ スクロールで続きを読み込みます") : L($"全 {n} 件の{what}を表示しています");
        _footer.Text = Terms.T(text);
        ToolTip.SetTip(_footer, _query.Length == 0 ? null
            : L("検索欄の文字は GitHub の検索 (タイトル・本文・コメント) で探し、作成者・ラベル・ブランチ名は読み込み済みの一覧から探します。\nlabel:bug や author:taro などの GitHub の検索条件も使えます"));
        _more.IsVisible = !_previewing && !_loadingMore && _hasMore;
        ((TextBlock)_more.Content!).Text = _moreError != null ? L("もう一度読み込む") : L("さらに読み込む");
        _footerBar.IsVisible = text.Length > 0;
    }

    private void SetDrafts(GhItem i)
    {
        if (_svc != null && i.IsPull) i.Drafts = Store.Count(PendingReviewStore.Key(_svc.Repo, i.Number));
    }

    private Control ItemRow(GhItem i)
    {
        var chip = new Border
        {
            Background = Palette.GhState(i), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = i.StateText, FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
        };
        DockPanel.SetDock(chip, Dock.Left);
        var title = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Palette.Text };
        title.Inlines!.Add(new Avalonia.Controls.Documents.Run(i.NumberText + " ") { Foreground = Palette.TextDim });
        title.Inlines.Add(new Avalonia.Controls.Documents.Run(i.Title) { FontWeight = FontWeight.SemiBold });
        var body = new StackPanel { Children = { title, new TextBlock { Text = i.Meta, FontSize = 11, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) } } };
        if (i.HasBranchText) body.Children.Add(new TextBlock { Text = i.BranchText, FontSize = 11, FontFamily = Palette.MonoFont, Foreground = Palette.TextDim, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        if (i.HasLabels)
        {
            var labels = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
            foreach (var l in i.Labels) labels.Children.Add(TimelineView.LabelPill(l, x => _ = FilterByLabelAsync(x.Name)));
            body.Children.Add(labels);
        }
        var row = new DockPanel { Margin = new Thickness(12, 8), Background = Brushes.Transparent, Children = { chip, body } };
        ToolTip.SetTip(row, i.DatesTip);
        return row;
    }
}
