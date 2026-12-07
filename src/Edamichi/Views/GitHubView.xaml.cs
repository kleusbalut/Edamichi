using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;
using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>PR の変更ファイル 1 行。</summary>
public sealed class GhFileRow : System.ComponentModel.INotifyPropertyChanged
{
    private int _comments;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public required GhFile File { get; init; }
    public string Name => File.Filename;
    public string StatusLabel => File.Status switch { "added" => "A", "removed" => "D", "renamed" => "R", _ => "M" };
    public string PlusText => $"+{File.Additions}";
    public string MinusText => $"−{File.Deletions}";
    /// <summary>このファイルへの行コメント数 (送信済み + 未送信)。</summary>
    public int Comments
    {
        get => _comments;
        set
        {
            if (_comments == value) return;
            _comments = value;
            PropertyChanged?.Invoke(this, new(nameof(CommentText)));
        }
    }
    public string CommentText => Comments > 0 ? $"💬{Comments} " : "";
}

/// <summary>
/// GitHub のプルリクエスト / Issue の一覧・詳細・作成・編集・コメント。
/// 本文とコメントは GitHub の Markdown API で変換し、GitHub と同じ見た目で表示する。
/// </summary>
public partial class GitHubView : UserControl
{
    private RepoView? _host;
    private GitHubService? _svc;
    private bool _pulls = true;
    private string _state = "open";
    private string _mine = "";              // "" / author:@me / review-requested:@me / assignee:@me
    private List<GhItem> _items = new();
    private GhItem? _current;
    private List<GhComment> _comments = new();
    /// <summary>出来事 (ラベル・担当・クローズ・マージ・参照・コミットなど)。会話にコメントと一緒に並べる。</summary>
    private List<GhTimelineEvent> _events = new();

    /// <summary>出来事を読む。取れなくても (古い GitHub Enterprise など) 会話は出す。</summary>
    private static async Task<List<GhTimelineEvent>> LoadEventsAsync(GitHubClient client, int number)
    {
        try { return await client.ListTimelineAsync(number); }
        catch (GitHubException) { return new(); }
    }
    private int _listReq, _detailReq, _countReq;
    private bool _loaded;
    private bool _filesLoaded;
    private MarkdownBox? _commentBox;
    private string? _me;
    // レビュー (G2)
    private List<GhReview> _reviews = new();
    private List<GhReviewComment> _reviewComments = new();
    /// <summary>まだ送信していない行コメント (設定フォルダに保存し、Edamichi を閉じても残る)。</summary>
    private static PendingReviewStore Store => PendingReviewStore.Shared;
    /// <summary>変更ファイルを読み込んだあとに選ぶファイルと行 (会話タブの「変更ファイルで開く」から)。</summary>
    private (string Path, string? Side, int? Line)? _goto;

    public GitHubView()
    {
        InitializeComponent();
        // 状態の名前は Git 用語の設定に合わせる (一覧のチップと同じ Open / オープン)
        StateOpenText.Text = Terms.State("open");
        StateClosedText.Text = Terms.State("closed");
        Timeline.CommandRequested += OnTimelineCommand;
        // 右クリックの「リンクのアドレスをコピー」「ブラウザで開く」: アカウント名・ラベルなどは GitHub のページのアドレスにする
        Timeline.LinkUrlResolver = TimelineLinkUrl;
        CopyMenu.AttachLink(DetailTitleLink, () => _current?.HtmlUrl);
        // 戻る/進む: プレビュー (WebView2) の中の操作と、一覧など WPF 側の操作の両方を同じ履歴で扱う
        // 戻る / 進むはリポジトリの画面全体 (RepoView) で扱う。本文 (WebView2) の中で押されたものもそちらへ
        Timeline.HistoryRequested += d => _ = _host?.GoNavAsync(d);
        AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnHistoryKeyDown));
        FileDiff.ExtraLineMenu = BuildLineMenu;
        _autoTimer = new System.Windows.Threading.DispatcherTimer();
        _autoTimer.Tick += async (_, _) => await AutoRefreshAsync();
        _searchTimer.Tick += async (_, _) => await RunSearchAsync();
        CopyMenu.AttachText(ListMessage);
        CopyMenu.AttachText(ChecksMessage);
        CopyMenu.AttachText(ListFooter);
        ItemsList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnListScroll));
    }

    private List<PendingReviewComment> Pending =>
        _current is not { IsPull: true } || _svc == null ? new() : Store.Get(PendingReviewStore.Key(_svc.Repo, _current.Number));

    /// <summary>未送信コメントを変えたら保存して、一覧の「未送信」表示も直す。</summary>
    private void SavePending()
    {
        Store.Save();
        if (_current != null && ItemsList.ItemsSource is IEnumerable<GhItem> list &&
            list.FirstOrDefault(i => i.IsPull && i.Number == _current.Number) is { } row)
        {
            row.Drafts = Pending.Count;
            ItemsList.Items.Refresh();
        }
    }

    /// <summary>ダイアログを開く (テスト時は表示せずにフックへ渡す)。</summary>
    private async Task<bool> ShowDialogAsync(Window d, Action? onShown = null) => _host != null ? await _host.ShowDialogAsync(d, onShown) : d.ShowDialog() == true;

    private GhSort _sort = GhSort.Default;
    private bool _settingSort;

    public void Configure(RepoView host, GitHubService svc)
    {
        _host = host;
        _svc = svc;
        _loaded = false;
        _settingSort = true;
        SortBox.ItemsSource = GhSort.Options;
        _settingSort = false;
        _filterKind = null;   // 次の ShowKindAsync で、その種類の絞り込みを読み直す
        _commentBox = new MarkdownBox(RenderAsync, height: 90, placeholder: L("コメントを書く (Markdown が使えます)"));
        ApplySubmitKey();
        _commentBox.SubmitRequested += async () => await PostCommentAsync();
        CommentHost.Content = _commentBox;
    }

    private Window? Owner => Window.GetWindow(this);
    public bool IsPulls => _pulls;

    public void ApplySubmitKey() => CommentButton.ToolTip = L($"コメントを送信 ({SubmitKey.Gesture})");

    private async Task<string> RenderAsync(string markdown) => await (await _svc!.GetClientAsync()).RenderMarkdownAsync(markdown);

    /// <summary>プルリクエスト / Issue の一覧を表示する (初回・種類が変わったときに読み込む)。</summary>
    public async Task ShowKindAsync(bool pulls, bool reload = false)
    {
        bool changed = pulls != _pulls;
        _pulls = pulls;
        if (_filterKind != pulls) ApplyFilter(pulls);
        NewButton.Content = Terms.T(pulls ? L("＋ プルリクエストを作成") : L("＋ Issue を作成"));
        EmptyNewButton.Content = Terms.T(pulls ? L("プルリクエストを作成") : L("Issue を作成"));
        MineReview.Visibility = pulls ? Visibility.Visible : Visibility.Collapsed;
        // 種類が変わったら、前の種類で開いていたものは消す (Issue が 0 件なのに PR が残る、などを防ぐ)
        if (changed && _current != null && _current.IsPull != pulls) ClearDetail();
        if (changed || reload || !_loaded) await LoadListAsync();
        else if (DateTime.Now - _lastLoad > TimeSpan.FromSeconds(60)) _ = RefreshAsync(quiet: true);   // しばらくぶりに開いたら裏で更新
    }

    /// <summary>詳細を閉じて「選んでください」に戻す。</summary>
    private void ClearDetail()
    {
        _detailReq++;
        _current = null;
        _comments = new();
        _events = new();
        _reviews = new();
        _reviewComments = new();
        _goto = null;
        _checksRunning = false;
        DetailPanel.Visibility = Visibility.Collapsed;
        DetailPlaceholder.Visibility = Visibility.Visible;
        FilesList.ItemsSource = null;
        ChecksList.ItemsSource = null;
        if (ItemsList.SelectedItem != null) ItemsList.SelectedItem = null;
    }

    // ================================================================== 更新 (F5・自動)

    private readonly System.Windows.Threading.DispatcherTimer _autoTimer;
    private DateTime _lastLoad = DateTime.MinValue;
    private bool _checksRunning;
    private bool _refreshingAll;
    /// <summary>読み直しの途中に、手で更新が押された (終わってから読み直す)。</summary>
    private bool _refreshAgain;
    private bool _autoEnabled;

    /// <summary>自動更新の間隔 (分)。0 = オフ。自動フェッチと同じ設定を使う。</summary>
    public void SetAutoRefresh(int minutes)
    {
        _autoTimer.Stop();
        _autoEnabled = minutes > 0 && !(App.TestMode && !App.TestAutoFetch);
        if (!_autoEnabled) return;
        _autoTimer.Interval = TimeSpan.FromMinutes(minutes);
        _autoTimer.Start();
    }

    /// <summary>
    /// 一覧と、表示中の PR / Issue を読み直す。
    /// quiet = 自動更新: 読み込み中の表示を出さず、変わっていなければ何もしない (スクロール位置・タブ・入力中のコメントはそのまま)。
    /// </summary>
    public async Task RefreshAsync(bool quiet = false)
    {
        if (_svc == null || !_loaded) return;
        if (_refreshingAll)
        {
            // 読み直しの途中 (自動更新・ウィンドウに戻ったときの更新など)。
            // 自動更新は重ねない。手で押した更新は、いまのものが終わってから必ず読み直す
            // (自動更新は「変わっていなければ詳細を読み直さない」ので、押した更新が消えないように)
            if (quiet) return;
            _refreshAgain = true;
            while (_refreshingAll) await Task.Delay(100);
            if (!_refreshAgain) return;   // ほかの押した更新が済ませた
        }
        _refreshAgain = false;
        _refreshingAll = true;
        try
        {
            var cur = _current;
            await LoadListAsync(keepView: true);
            if (cur == null || _current?.Number != cur.Number) return;
            var fresh = _items.FirstOrDefault(i => i.Number == cur.Number && i.IsPull == cur.IsPull);
            bool changed = fresh == null || fresh.UpdatedAt != cur.UpdatedAt;
            if (!quiet || changed) await ReloadKeepingTabAsync(keepScroll: true);
            else if (_checksRunning && cur.IsPull && cur.Head?.Sha is { Length: > 0 } sha) await LoadChecksAsync(cur, sha, _detailReq);   // CI の実行中は結果だけ見に行く
        }
        finally { _refreshingAll = false; }
    }

    private async Task AutoRefreshAsync()
    {
        // 見ていないとき (ほかの画面・ダイアログ表示中・ウィンドウが裏) は読みに行かない。戻ってきたときに更新する
        if (!IsVisible || Owner is not { IsActive: true }) return;
        await RefreshAsync(quiet: true);
    }

    /// <summary>ウィンドウに戻ってきたとき: 自動更新がオンで、前回から 30 秒以上たっていれば裏で更新する。</summary>
    public async Task OnActivatedAsync()
    {
        if (!_autoEnabled || !IsVisible || !_loaded) return;
        if (DateTime.Now - _lastLoad < TimeSpan.FromSeconds(30)) return;
        await RefreshAsync(quiet: true);
    }

    // ================================================================== 一覧 (スクロールで続きを読み込む・GitHub 全体を検索)

    private int _page;                 // 読み込んだページ数
    private bool _hasMore;             // 続きのページがある
    private int _total = -1;           // 検索の総件数 (一覧の API では不明 = -1)
    private bool _loadingMore;
    private string? _moreError;
    /// <summary>GitHub で検索中の文字 (空 = ふつうの一覧)。</summary>
    private string _query = "";
    /// <summary>入力直後: 読み込み済みの中から絞り込んで見せている (GitHub の検索の結果待ち)。</summary>
    private bool _previewing;
    private readonly System.Windows.Threading.DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    /// <summary>ふつうの一覧で最後に読み込んだもの (検索のとき、作成者・ラベル・ブランチ名での一致を補うのに使う)。</summary>
    private List<GhItem> _listItems = new();
    private string _listKey = "";
    private System.Collections.ObjectModel.ObservableCollection<GhItem> _shown = new();

    private string FilterKey => $"{_pulls}|{_state}|{_mine}|{_sort.Id}";

    /// <summary>今の条件で 1 ページ分を取得する (検索欄に文字があれば GitHub の検索、なければ一覧の API)。</summary>
    private Task<GhPage> FetchPageAsync(GitHubClient client, int page)
    {
        var q = (_mine + " " + SearchTerms(_query)).Trim();
        return q.Length > 0 ? client.SearchPageAsync(_pulls, q, _state, _sort, page)
             : _pulls ? client.ListPullsPageAsync(_state, _sort, page) : client.ListIssuesPageAsync(_state, _sort, page);
    }

    /// <summary>検索欄の文字 → GitHub の検索語 (#123 の # は外す。label:bug などの条件はそのまま使える)。</summary>
    private static string SearchTerms(string q) => q.Length > 1 && q[0] == '#' && q[1..].All(char.IsDigit) ? q[1..] : q;

    /// <param name="keepView">更新 (F5・自動): 読み込み中の表示を出さず、スクロール位置を保つ。読み込み済みのページ数分を読み直す。</param>
    private async Task LoadListAsync(int? selectNumber = null, bool keepView = false)
    {
        if (_svc == null) return;
        var req = ++_listReq;
        _loaded = true;
        _previewing = false;
        _moreError = null;
        if (!keepView || _items.Count == 0) ShowListMessage(_query.Length > 0 ? L("GitHub で検索しています…") : L("読み込んでいます…"));
        try
        {
            var client = await _svc.GetClientAsync();
            // 更新のときは読み込み済みのページまで読み直す (多すぎる場合は先頭 6 ページだけ読み直し、残りは手元のものを残す)
            int pages = keepView ? Math.Clamp(_page, 1, 6) : 1;
            var all = new List<GhItem>();
            bool more = false;
            int total = -1, got = 0;
            for (int p = 1; p <= pages; p++)
            {
                var pg = await FetchPageAsync(client, p);
                all.AddRange(pg.Items);
                more = pg.HasMore;
                total = pg.Total;
                got = p;
                if (!more) break;
            }
            // 番号で検索したとき (#123 / 123): 一覧の条件に合えばその番号のものも出す
            if (_query.Length > 0 && SearchTerms(_query) is var t && t.All(char.IsDigit) && int.TryParse(t, out var num))
            {
                try
                {
                    var hit = _pulls ? await client.GetPullAsync(num) : await client.GetIssueAsync(num);
                    bool kindOk = _pulls ? hit.IsPull : hit.PullRequestLink == null;
                    if (kindOk && (_state == "all" || hit.State == _state) && _mine.Length == 0) all.Insert(0, hit);
                }
                catch (GitHubException) { /* その番号はない */ }
            }
            if (req != _listReq) return;
            if (keepView && _page > got && more)
            {
                // 読み直さなかった後ろのページは、手元のものを残す
                var have = all.Select(i => i.Number).ToHashSet();
                all.AddRange(_items.Where(i => !have.Contains(i.Number)));
                got = _page;
                more = _hasMore;
            }
            // 検索: GitHub の検索は本文・タイトル・コメントが対象なので、作成者・ラベル・ブランチ名での一致を読み込み済みの一覧から補う
            if (_query.Length > 0 && _listKey == FilterKey)
                all.AddRange(_listItems.Where(i => LocalMatch(i, _query)));
            var items = Dedupe(all);
            items = _query.Length > 0 || keepView ? _sort.Apply(items) : items;
            _lastLoad = DateTime.Now;
            _page = got;
            _hasMore = more;
            _total = total;
            if (_query.Length == 0) { _listItems = items; _listKey = FilterKey; }

            bool same = keepView && Signature(items) == Signature(_items) && ItemsList.ItemsSource != null;
            if (!same)
            {
                var sv = keepView ? FindScroll(ItemsList) : null;
                var offset = sv?.VerticalOffset ?? 0;
                _items = items;
                ShowItems();
                if (sv != null && offset > 0)
                {
                    ItemsList.UpdateLayout();
                    sv.ScrollToVerticalOffset(offset);
                }
            }
            else UpdateFooter();
            _ = LoadMineCountsAsync();
            if (selectNumber is { } n)
            {
                var it = _items.FirstOrDefault(i => i.Number == n);
                if (it != null) { ItemsList.SelectedItem = it; ItemsList.ScrollIntoView(it); }
                else await LoadDetailAsync(n);
            }
            else if (!keepView && _current != null && !_items.Any(i => i.Number == _current.Number && i.IsPull == _current.IsPull))
                ClearDetail();   // 絞り込みを変えて一覧から消えたものは表示し続けない
            CheckNeedMore();
        }
        catch (GitHubException ex)
        {
            if (req != _listReq) return;
            if (keepView && _items.Count > 0) { _host?.ReportGitHubError(L("更新"), ex); return; }   // 更新の失敗では一覧を消さない
            _items = new();
            _hasMore = false;
            _shown = new();
            ItemsList.ItemsSource = _shown;
            ClearDetail();
            UpdateFooter();
            bool login = ex.Status == System.Net.HttpStatusCode.Unauthorized;
            ShowListMessage(ex.Message, showLogin: login);
            if (login) _svc.Reset();
        }
    }

    private static List<GhItem> Dedupe(IEnumerable<GhItem> items)
    {
        var seen = new HashSet<int>();
        return items.Where(i => seen.Add(i.Number)).ToList();
    }

    /// <summary>次のページを読み込んで一覧の後ろに足す (スクロールが下端に近づいたとき)。</summary>
    private async Task LoadMoreAsync()
    {
        if (_svc == null || _loadingMore || !_hasMore || _previewing) return;
        var req = _listReq;
        _loadingMore = true;
        _moreError = null;
        UpdateFooter();
        try
        {
            var pg = await FetchPageAsync(await _svc.GetClientAsync(), _page + 1);
            if (req != _listReq) return;
            var have = _items.Select(i => i.Number).ToHashSet();
            var add = pg.Items.Where(i => have.Add(i.Number)).ToList();
            _page++;
            _hasMore = pg.HasMore;
            if (pg.Total >= 0) _total = pg.Total;
            _items.AddRange(add);
            if (_query.Length == 0 && _listKey == FilterKey) _listItems = _items;
            foreach (var i in add)
            {
                SetDrafts(i);
                _shown.Add(i);   // 後ろに足すだけ (スクロール位置と選択はそのまま)
            }
        }
        catch (GitHubException ex)
        {
            if (req == _listReq) _moreError = ex.Message;
        }
        finally
        {
            _loadingMore = false;
            if (req == _listReq) UpdateFooter();
        }
        if (req == _listReq && _moreError == null) CheckNeedMore();
    }

    /// <summary>一覧が画面を埋めていない (またはスクロールが下端近く) なら、続きを読む。</summary>
    private void CheckNeedMore()
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
        {
            if (!_hasMore || _loadingMore || _previewing || FindScroll(ItemsList) is not { } sv) return;
            if (sv.ScrollableHeight - sv.VerticalOffset <= Math.Max(sv.ViewportHeight * 0.5, 1)) _ = LoadMoreAsync();
        });
    }

    private void OnListScroll(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer sv || !_hasMore || _loadingMore || _previewing || _moreError != null) return;
        if (sv.ScrollableHeight - sv.VerticalOffset <= Math.Max(sv.ViewportHeight * 0.5, 1)) _ = LoadMoreAsync();
    }

    private async void OnLoadMore(object sender, RoutedEventArgs e)
    {
        _moreError = null;
        await LoadMoreAsync();
    }

    /// <summary>一覧の下の 1 行: 何件表示しているか・続きを読み込み中か・検索の範囲。</summary>
    private void UpdateFooter()
    {
        var what = _pulls ? L("プルリクエスト") : " Issue ";
        int n = _shown.Count;
        string text;
        if (_previewing) text = L($"読み込み済みの {_items.Count} 件から絞り込み中 … GitHub 全体を検索しています");
        else if (_loadingMore) text = L($"{n} 件を表示中 … 続きを読み込んでいます");
        else if (_moreError != null) text = L("続きを読み込めませんでした: ") + _moreError;
        else if (_query.Length > 0)
            text = L("GitHub 全体から検索: ") + (_total >= 0 ? L($"{Math.Max(_total, n)} 件中 {n} 件を表示") : L($"{n} 件")) + (_hasMore ? L(" ・ スクロールで続きを表示") : "");
        else text = n == 0 ? "" : _hasMore ? L($"{n} 件を表示中 ・ スクロールで続きを読み込みます") : L($"全 {n} 件の{what}を表示しています");
        ListFooter.Text = Terms.T(text);
        ListFooter.ToolTip = _query.Length > 0
            ? L("検索欄の文字は GitHub の検索 (タイトル・本文・コメント) で探し、作成者・ラベル・ブランチ名は読み込み済みの一覧から探します。\nlabel:bug や author:taro などの GitHub の検索条件も使えます")
            : null;
        MoreButton.Visibility = !_previewing && !_loadingMore && _hasMore ? Visibility.Visible : Visibility.Collapsed;
        MoreButton.Content = _moreError != null ? L("もう一度読み込む") : L("さらに読み込む");
        ListFooterBar.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Signature(IEnumerable<GhItem> items) =>
        string.Join("|", items.Select(i => $"{i.Number}:{i.UpdatedAt.UtcTicks}:{i.State}:{i.Comments}"));

    private static ScrollViewer? FindScroll(DependencyObject d)
    {
        if (d is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindScroll(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    /// <summary>「自分の作業」の各ボタンに件数を出す (オープンなもの)。</summary>
    private async Task LoadMineCountsAsync()
    {
        if (_svc == null) return;
        var req = ++_countReq;
        bool pulls = _pulls;
        try
        {
            var client = await _svc.GetClientAsync();
            var c = pulls
                ? await client.OpenCountsAsync((true, "author:@me"), (true, "assignee:@me"), (true, "review-requested:@me"))
                : await client.OpenCountsAsync((false, "author:@me"), (false, "assignee:@me"));
            int review = pulls ? c[2] : 0;
            if (req != _countReq) return;
            MineAuthorText.Text = L($"自分が作成 ({c[0]})");
            MineAssigneeText.Text = L($"担当 ({c[1]})");
            MineReviewText.Text = L($"レビュー依頼 ({review})");
            MineReviewText.FontWeight = review > 0 ? FontWeights.SemiBold : FontWeights.Normal;
        }
        catch (GitHubException) { /* 件数は出せなくても一覧は使える */ }
    }

    private void ShowListMessage(string? text, bool showLogin = false, bool showCreate = false)
    {
        ListMessagePanel.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
        ListMessage.Text = text == null ? "" : Terms.T(text);
        LoginButton.Visibility = showLogin ? Visibility.Visible : Visibility.Collapsed;
        EmptyNewButton.Visibility = showCreate ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>アカウント名のリンク (詳細の見出し)。</summary>
    private System.Windows.Documents.Hyperlink AuthorLink(string login)
    {
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(login))
        {
            Foreground = (Brush)FindResource("Text"),
            TextDecorations = null,
            Cursor = Cursors.Hand,
            ToolTip = L($"{login} が作成したものを検索"),
        };
        link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
        link.MouseLeave += (_, _) => link.TextDecorations = null;
        link.Click += async (_, _) => await SearchByAuthorAsync(login);
        CopyMenu.AttachLink(link, () => UserUrl(login));
        return link;
    }

    /// <summary>その人が作成したものを検索する (検索欄に author:名前 を入れて GitHub で検索)。</summary>
    public async Task SearchByAuthorAsync(string login)
    {
        if (login.Length == 0 || _svc == null) return;
        SearchBox.Text = $"author:{login}";
        await RunSearchAsync();
    }

    /// <summary>読み込み済みの項目が検索欄の文字に合うか (番号・タイトル・作成者・ラベル・ブランチ名。author:名前 は作成者)。</summary>
    private static bool LocalMatch(GhItem i, string q) =>
        q.StartsWith("label:", StringComparison.OrdinalIgnoreCase)
            ? i.Labels.Any(l => string.Equals(l.Name, q[6..].Trim('"'), StringComparison.OrdinalIgnoreCase))
        : q.StartsWith("author:", StringComparison.OrdinalIgnoreCase) && !q.Contains(' ')
            ? string.Equals(i.User?.Login, q[7..], StringComparison.OrdinalIgnoreCase)
            : i.NumberText.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Number.ToString(CultureInfo.InvariantCulture) == q.TrimStart('#') ||
        i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        (i.User?.Login ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
        i.LabelText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        i.BranchText.Contains(q, StringComparison.OrdinalIgnoreCase);

    private void SetDrafts(GhItem i)
    {
        if (_svc != null && i.IsPull) i.Drafts = Store.Count(PendingReviewStore.Key(_svc.Repo, i.Number));
    }

    /// <summary>一覧を表示し直す (入力直後の絞り込み中は、読み込み済みの中から合うものだけ)。</summary>
    private void ShowItems()
    {
        var q = SearchBox.Text.Trim();
        var list = _previewing ? _items.Where(i => LocalMatch(i, q)).ToList() : _items;
        var keep = _current?.Number;
        foreach (var i in list) SetDrafts(i);
        _shown = new System.Collections.ObjectModel.ObservableCollection<GhItem>(list);
        ItemsList.ItemsSource = _shown;
        if (keep != null && list.FirstOrDefault(i => i.Number == keep) is { } sel) ItemsList.SelectedItem = sel;
        var what = _pulls ? L("プルリクエスト") : "Issue";
        ShowListMessage(list.Count == 0 && !(_previewing && q.Length > 0)
            ? (_query.Length > 0 ? L($"「{_query}」に一致する{what}はありません")
               : _mine.StartsWith("review", StringComparison.Ordinal) ? L("レビューを依頼されているものはありません")
               : _mine.StartsWith("author", StringComparison.Ordinal) ? L($"自分が作成した{what}はありません")
               : _mine.StartsWith("assignee", StringComparison.Ordinal) ? L($"自分が担当の{what}はありません")
               : _state == "open" ? L($"オープンな{what}はありません") : L("ありません"))
            : null,
            // 「すべて」「自分が作成」が空なら、その下に作成のボタン (検索の結果が空のときは出さない)
            showCreate: list.Count == 0 && q.Length == 0 && _query.Length == 0 && (_mine.Length == 0 || _mine.StartsWith("author", StringComparison.Ordinal)));
        DetailPlaceholder.Text = list.Count == 0 ? "" : L("左の一覧から選んでください");
        UpdateFooter();
    }

    private async void OnStateChanged(object sender, RoutedEventArgs e)
    {
        if (_applyingFilter || sender is not RadioButton { Tag: string s } || _svc == null) return;
        _state = s;
        SaveFilter();
        await LoadListAsync();
    }

    private async void OnMineChanged(object sender, RoutedEventArgs e)
    {
        if (_applyingFilter || sender is not RadioButton { Tag: string m } || _svc == null) return;
        _mine = m;
        SaveFilter();
        await LoadListAsync();
    }

    // ---- 絞り込み (状態・自分の作業・並び順) はプルリクエストと Issue で別々に覚える

    /// <summary>セレクターに表示している絞り込みの種類 (true = プルリクエスト。null = まだ読み込んでいない)。</summary>
    private bool? _filterKind;
    private bool _applyingFilter;

    private GhListFilter FilterOf(bool pulls)
    {
        var s = _host!.AppSettings;
        var f = pulls ? s.GitHubPullsFilter : s.GitHubIssuesFilter;
        if (f != null) return f;
        f = new GhListFilter { Sort = s.GitHubSort };   // 種類ごとの設定がまだない: 前の共通の並び順から始める
        if (pulls) s.GitHubPullsFilter = f; else s.GitHubIssuesFilter = f;
        return f;
    }

    /// <summary>種類 (プルリクエスト / Issue) の絞り込みをセレクターに出す (読み込みはしない)。</summary>
    private void ApplyFilter(bool pulls)
    {
        if (_host == null) return;
        var f = FilterOf(pulls);
        _filterKind = pulls;
        _state = f.State is "open" or "closed" or "all" ? f.State : "open";
        _mine = f.Mine;
        if (!pulls && _mine.StartsWith("review-requested", StringComparison.Ordinal)) _mine = "";   // レビュー依頼はプルリクエストだけ
        _sort = GhSort.Parse(f.Sort);
        _applyingFilter = true;
        try
        {
            (_state switch { "closed" => StateClosed, "all" => StateAll, _ => StateOpen }).IsChecked = true;
            (_mine switch { "author:@me" => MineAuthor, "review-requested:@me" => MineReview, "assignee:@me" => MineAssignee, _ => MineAll }).IsChecked = true;
            _settingSort = true;
            SortBox.SelectedValue = _sort.Id;
        }
        finally
        {
            _settingSort = false;
            _applyingFilter = false;
        }
    }

    private void SaveFilter()
    {
        if (_host == null || _filterKind is not { } pulls) return;
        var f = FilterOf(pulls);
        f.State = _state;
        f.Mine = _mine;
        f.Sort = _sort.Id;
        _host.AppSettings.Save();
    }

    /// <summary>
    /// 検索欄: 入力するとすぐに読み込み済みの中から絞り込み、少し待って GitHub 全体を検索する
    /// (まだ読み込んでいない古いものも見つかる)。空にするとふつうの一覧に戻る。
    /// </summary>
    private void OnSearchClear(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { e.Handled = true; SearchBox.Text = ""; }
        else if (e.Key == Key.Enter) { e.Handled = true; _ = RunSearchAsync(); }   // 待たずにすぐ検索
    }

    private async void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchClear.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_svc == null) return;
        var q = SearchBox.Text.Trim();
        _searchTimer.Stop();
        if (q == _query && !_previewing) return;
        if (q.Length == 0)
        {
            _previewing = false;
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
        var q = SearchBox.Text.Trim();
        if (q.Length == 0) return;
        _query = q;
        await LoadListAsync();
    }

    /// <summary>並び順の変更: API で並べ直して取得する (50 件を超える場合も正しい順になるように)。選択は保存する。</summary>
    private async void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingSort || SortBox.SelectedValue is not string id || _host == null) return;
        _sort = GhSort.Parse(id);
        SaveFilter();
        if (_svc != null && _loaded) await LoadListAsync();
    }

    // ---- テスト用
    public void SetSortForTest(string id) => SortBox.SelectedValue = id;

    private async void OnItemSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ItemsList.SelectedItem is GhItem it && it.Number != _current?.Number) await LoadDetailAsync(it.Number, it.IsPull);
    }

    // ================================================================== 詳細

    public async Task LoadDetailAsync(int number, bool? isPull = null, bool keepScroll = false)
    {
        if (_svc == null) return;
        var req = ++_detailReq;
        try
        {
            var client = await _svc.GetClientAsync();
            bool pull = isPull ?? _pulls;
            var item = pull ? await client.GetPullAsync(number) : await client.GetIssueAsync(number);
            var commentsTask = client.ListCommentsAsync(number);
            var reviewsTask = item.IsPull ? client.ListReviewsAsync(number) : Task.FromResult(new List<GhReview>());
            var reviewCommentsTask = item.IsPull ? client.ListReviewCommentsAsync(number) : Task.FromResult(new List<GhReviewComment>());
            var eventsTask = LoadEventsAsync(client, number);
            var meTask = _svc.GetMeAsync();
            await Task.WhenAll(commentsTask, reviewsTask, reviewCommentsTask, eventsTask, meTask);
            if (req != _detailReq) return;
            var comments = commentsTask.Result;
            var me = meTask.Result;
            _current = item;
            _host?.NavVisitGitHub(item.Number, item.IsPull);
            SyncListSelection();
            _comments = comments;
            _reviews = reviewsTask.Result;
            _reviewComments = reviewCommentsTask.Result;
            _events = eventsTask.Result;
            _me = me;
            RenderHeader(item);
            await RenderTimelineAsync(item, comments, me, req, keepScroll);
            if (item.IsPull && item.Head?.Sha is { Length: > 0 } sha) _ = LoadChecksAsync(item, sha, req);
        }
        catch (GitHubException ex)
        {
            if (req == _detailReq) _host?.ReportGitHubError(L("読み込み"), ex);
        }
    }

    // ---- 戻る / 進む: 履歴はリポジトリの画面全体 (RepoView.GoNavAsync) で持つ。開いた項目は LoadDetailAsync で知らせる

    /// <summary>
    /// 一覧の選択を、表示中の項目に合わせる (一覧にないときは選択を外す)。
    /// 詳細を表示するときに必ず呼ぶので、クリック・戻る/進む・通知などどこから開いても一覧とプレビューが食い違わない。
    /// </summary>
    private void SyncListSelection()
    {
        var row = _current == null ? null : _shown.FirstOrDefault(i => i.Number == _current.Number && i.IsPull == _current.IsPull);
        if (ReferenceEquals(ItemsList.SelectedItem, row)) return;
        ItemsList.SelectedItem = row;   // _current は設定済みなので OnItemSelected では読み直さない
        if (row != null) ItemsList.ScrollIntoView(row);
    }

    /// <summary>C キーでコメント欄を開く。</summary>
    private void OnHistoryKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // C キー: コメント欄を開く (入力欄にいないとき)
        if (key == Key.C && Keyboard.Modifiers == ModifierKeys.None && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase
            && CommentCollapsed.IsVisible)
        {
            e.Handled = true;
            SetCommentExpanded(true, focus: true);
        }
    }

    /// <summary>表示中の項目 (戻る / 進むの履歴に使う)。</summary>
    public (int Number, bool IsPull)? CurrentItem => _current is { } c ? (c.Number, c.IsPull) : null;

    private void RenderHeader(GhItem item)
    {
        DetailPlaceholder.Visibility = Visibility.Collapsed;
        DetailPanel.Visibility = Visibility.Visible;
        DetailTitle.Text = item.Title;
        DetailTitleLink.ToolTip = L("GitHub のページをブラウザで開く") + "\n" + item.HtmlUrl;
        DetailNumber.Text = " " + item.NumberText;
        DetailState.Text = item.StateText;
        DetailChip.Background = StateBrush(item);
        DetailStateIcon.Data = StateIcon(item);
        // アカウント名はリンク: クリックでその人が作成したものを検索
        DetailMeta.Inlines.Clear();
        void Users(IEnumerable<GhUser> users)
        {
            bool first = true;
            foreach (var u in users)
            {
                if (!first) DetailMeta.Inlines.Add(", ");
                DetailMeta.Inlines.Add(AuthorLink(u.Login));
                first = false;
            }
        }
        if (item.User != null) Users(new[] { item.User });
        DetailMeta.Inlines.Add(L($" が {item.CreatedAt.LocalDateTime:yyyy/MM/dd HH:mm} に作成") +
                               (item.IsMerged ? L($" ・ {item.MergedAt!.Value.LocalDateTime:yyyy/MM/dd HH:mm} にマージ") :
                                item.State == "closed" && item.ClosedAt != null ? L($" ・ {item.ClosedAt.Value.LocalDateTime:yyyy/MM/dd HH:mm} にクローズ") : ""));
        if (item.Assignees.Count > 0) { DetailMeta.Inlines.Add(L(" ・ 担当: ")); Users(item.Assignees); }
        if (item.RequestedReviewers.Count > 0) { DetailMeta.Inlines.Add(L(" ・ レビュー依頼: ")); Users(item.RequestedReviewers); }
        DetailBranch.Inlines.Clear();
        if (item.IsPull && item.Head != null && item.Base != null)
        {
            var text = Terms.T(L($"{item.Head.Ref}  →  {item.Base.Ref} にマージ") + (item.ChangedFiles is { } cf ? L($"   (+{item.Additions} −{item.Deletions}, {cf} ファイル)") : ""));
            // マージ元・マージ先のブランチ名はリンク: クリックで履歴のそのブランチへ
            bool sameRepo = string.Equals(item.Head.Repo?.FullName, _svc?.Repo.FullName, StringComparison.OrdinalIgnoreCase);
            var links = new List<(string Name, string? Sha, string? Repo)>
            {
                (item.Head.Ref, sameRepo ? item.Head.Sha : null, sameRepo ? null : item.Head.Repo?.FullName),
                (item.Base.Ref, null, null),
            };
            int at = 0;
            foreach (var (name, sha, repo) in links)
            {
                int i = text.IndexOf(name, at, StringComparison.Ordinal);
                if (i < 0) continue;
                if (i > at) DetailBranch.Inlines.Add(new System.Windows.Documents.Run(text[at..i]));
                var bl = BranchLink(name, sha);
                if (sameRepo || repo != null || name == item.Base.Ref) CopyMenu.AttachLink(bl, () => BranchUrl(name, repo));
                DetailBranch.Inlines.Add(bl);
                at = i + name.Length;
            }
            if (at < text.Length) DetailBranch.Inlines.Add(new System.Windows.Documents.Run(text[at..]));
        }
        DetailBranch.Visibility = item.IsPull ? Visibility.Visible : Visibility.Collapsed;
        DetailLabels.Children.Clear();
        foreach (var label in item.Labels)
        {
            var pill = GhLabelColors.Pill(label, l => _ = FilterByLabelAsync(l.Name), 12);
            CopyMenu.AttachLink(pill, () => LabelUrl(label.Name));
            DetailLabels.Children.Add(pill);
        }
        DetailLabels.Visibility = item.Labels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // GitHub と同じく、コメント欄の横に「クローズ」(マージ済みなら出さない)
        bool open = item.State == "open";
        CloseButtonText.Text = Terms.T(open ? (item.IsPull ? L("プルリクエストをクローズ") : L("Issue をクローズ")) : L("再オープン"));
        CloseButtonIcon.Data = (Geometry)FindResource(open ? (item.IsPull ? "Icon.PrClosed" : "Icon.IssueClosed") : (item.IsPull ? "Icon.PrOpen" : "Icon.IssueOpen"));
        CloseButtonIcon.Stroke = (Brush)FindResource(open ? (item.IsPull ? "Gh.ClosedFg" : "Gh.DoneFg") : "Gh.OpenFg");
        CloseButton.ToolTip = open && item.IsPull ? L("マージせずにプルリクエストを閉じます") : null;
        CloseButton.Visibility = item.IsMerged ? Visibility.Collapsed : Visibility.Visible;
        // 閉じた状態のコメント欄の横の、控えめなクローズ / 再オープンのリンク
        CloseLinkText.Text = CloseButtonText.Text;
        CloseLink.ToolTip = CloseButton.ToolTip;
        CloseLink.Visibility = CloseButton.Visibility;
        SetCommentExpanded(_commentBox is { Text.Length: > 0 });   // 書きかけがあれば開いたまま
        CheckoutButton.Visibility = item.IsPull ? Visibility.Visible : Visibility.Collapsed;
        ReviewButton.Visibility = item.IsPull && open ? Visibility.Visible : Visibility.Collapsed;
        _checkSummary = null;
        UpdateMergeBox(item);
        UpdatePendingUi();
        TabsBox.Visibility = item.IsPull ? Visibility.Visible : Visibility.Collapsed;
        NoTabsSpacer.Visibility = item.IsPull ? Visibility.Collapsed : Visibility.Visible;
        TabFilesText.Text = item.ChangedFiles is { } n ? L($"変更ファイル ({n})") : L("変更ファイル");
        TabChecksText.Text = L("チェック");
        ChecksChip.Visibility = Visibility.Collapsed;
        ChecksList.ItemsSource = null;
        _filesLoaded = false;
        TabConversation.IsChecked = true;
        ShowTab("conversation");
    }

    /// <summary>本文とコメントを GitHub の Markdown API で変換し、GitHub の会話タブと同じ並びで表示する。</summary>
    private async Task RenderTimelineAsync(GhItem item, List<GhComment> comments, string? me, int req, bool keepScroll = false)
    {
        var client = await _svc!.GetClientAsync();
        async Task<string?> Html(string? md)
        {
            if (string.IsNullOrWhiteSpace(md)) return null;
            try { return await client.RenderMarkdownAsync(md); } catch (GitHubException) { return null; }
        }
        var bodyTask = Html(item.Body);
        var commentTasks = comments.Select(c => Html(c.Body)).ToList();
        var reviews = _reviews.Where(r => r.State != "PENDING").ToList();
        var reviewTasks = reviews.Select(r => Html(r.Body)).ToList();
        var rcTasks = _reviewComments.ToDictionary(c => c.Id, c => Html(c.Body));
        await Task.WhenAll(commentTasks.Concat(reviewTasks).Concat(rcTasks.Values).Append(bodyTask));
        if (req != _detailReq) return;

        var others = new List<TimelineEntry>();
        for (int i = 0; i < comments.Count; i++)
        {
            var c = comments[i];
            bool mine = me != null && c.User?.Login == me;
            others.Add(new(c.User?.Login ?? "", c.CreatedAt, commentTasks[i].Result, c.Body, IsBody: false,
                IsItemAuthor: c.User?.Login == item.User?.Login, EditCommand: mine ? $"edit:comment:{c.Id}" : null));
        }

        // レビュー: 行コメントはスレッド (最初のコメント + 返信) にまとめ、最初のコメントのレビューの下に出す
        var replies = _reviewComments.Where(c => c.InReplyToId != null).GroupBy(c => c.InReplyToId!.Value).ToDictionary(g => g.Key, g => g.OrderBy(c => c.CreatedAt).ToList());
        var roots = _reviewComments.Where(c => c.InReplyToId == null).OrderBy(c => c.CreatedAt).ToList();
        ReviewThreadView Thread(GhReviewComment root) => new(root.Id, root.Path, root.LineText, root.IsOutdated, root.DiffHunk,
            new[] { root }.Concat(replies.GetValueOrDefault(root.Id) ?? new())
                .Select(c => new ReviewThreadComment(c.User?.Login ?? "", c.CreatedAt, rcTasks[c.Id].Result, c.Body)).ToList());
        for (int i = 0; i < reviews.Count; i++)
        {
            var r = reviews[i];
            var threads = roots.Where(c => c.PullRequestReviewId == r.Id).Select(Thread).ToList();
            // 返信だけのレビュー (本文なし・新しいスレッドなし) は GitHub と同じく出さない
            if (string.IsNullOrWhiteSpace(r.Body) && threads.Count == 0 && r.State == "COMMENTED") continue;
            others.Add(new(r.User?.Login ?? "", r.SubmittedAt ?? item.CreatedAt, reviewTasks[i].Result, r.Body, IsBody: false,
                IsItemAuthor: r.User?.Login == item.User?.Login, EditCommand: null)
            {
                Action = r.ActionText,
                ReviewKind = r.Kind,
                ReviewLabel = r.State is "APPROVED" or "CHANGES_REQUESTED" ? r.StateText : null,
                Threads = threads,
            });
        }
        // レビューが見つからない行コメント (古い API など) は単独で出す
        var reviewIds = reviews.Select(r => r.Id).ToHashSet();
        foreach (var c in roots.Where(c => c.PullRequestReviewId is not { } id || !reviewIds.Contains(id)))
            others.Add(new(c.User?.Login ?? "", c.CreatedAt, null, "", IsBody: false, IsItemAuthor: c.User?.Login == item.User?.Login, EditCommand: null)
            {
                Action = L("が行にコメントしました"), ReviewKind = "none", Threads = new[] { Thread(c) },
            });

        // 出来事 (ラベル・担当・クローズなど) もコメントと一緒に時刻の順に並べる (GitHub の会話タブと同じ)
        others.AddRange(TimelineEvents.Build(_events, item, App.IsDark));

        var entries = new List<TimelineEntry>
        {
            new(item.User?.Login ?? "", item.CreatedAt, bodyTask.Result, item.Body, IsBody: true, IsItemAuthor: true, EditCommand: "edit:body"),
        };
        entries.AddRange(others.OrderBy(e => e.At));
        await Timeline.ShowAsync(MarkdownHtml.Timeline(entries, App.IsDark, L("コメントはまだありません")), keepScroll);
    }

    // ---- GitHub のページのアドレス (右クリックの「リンクのアドレスをコピー」「ブラウザで開く」)

    /// <summary>アカウントのページ (https://github.com/名前)。</summary>
    private string? UserUrl(string login) => _svc == null || login.Length == 0 ? null : $"https://{_svc.Repo.Host}/{Uri.EscapeDataString(login)}";

    /// <summary>ラベルのページ (そのラベルの付いた Issue の一覧)。</summary>
    private string? LabelUrl(string name) => _svc == null || name.Length == 0 ? null : $"{_svc.Repo.WebUrl}/labels/{Uri.EscapeDataString(name)}";

    /// <summary>ブランチのページ。repoFullName はブランチのあるリポジトリ (fork からのプルリクエストのマージ元など。null ならこのリポジトリ)。</summary>
    private string? BranchUrl(string name, string? repoFullName) =>
        _svc == null ? null : $"https://{_svc.Repo.Host}/{repoFullName ?? _svc.Repo.FullName}/tree/{string.Join("/", name.Split('/').Select(Uri.EscapeDataString))}";

    /// <summary>会話タブ (WebView2) の edamichi:xxx リンクに対応する GitHub のページ。</summary>
    private string? TimelineLinkUrl(string cmd)
    {
        static long? Id(string s) => long.TryParse(s, out var v) ? v : null;
        if (cmd.StartsWith("author:", StringComparison.Ordinal)) return UserUrl(Uri.UnescapeDataString(cmd["author:".Length..]));
        if (cmd.StartsWith("label:", StringComparison.Ordinal)) return LabelUrl(Uri.UnescapeDataString(cmd["label:".Length..]));
        if (cmd == "edit:body") return _current?.HtmlUrl;
        if (cmd.StartsWith("edit:comment:", StringComparison.Ordinal) && Id(cmd["edit:comment:".Length..]) is { } cid)
            return _comments.FirstOrDefault(c => c.Id == cid)?.HtmlUrl;
        foreach (var p in new[] { "reply:", "goto:" })
            if (cmd.StartsWith(p, StringComparison.Ordinal) && Id(cmd[p.Length..]) is { } rid)
                return _reviewComments.FirstOrDefault(c => c.Id == rid)?.HtmlUrl;
        return null;
    }

    /// <summary>ページ内の「編集」リンク。</summary>
    private void OnTimelineCommand(string cmd)
    {
        if (cmd == "edit:body") OnEdit(this, new RoutedEventArgs());
        else if (cmd.StartsWith("edit:comment:", StringComparison.Ordinal) && long.TryParse(cmd["edit:comment:".Length..], out var id) &&
                 _comments.FirstOrDefault(c => c.Id == id) is { } c)
            _ = EditCommentAsync(c);
        else if (cmd.StartsWith("reply:", StringComparison.Ordinal) && long.TryParse(cmd["reply:".Length..], out var rid) &&
                 _reviewComments.FirstOrDefault(x => x.Id == rid) is { } root)
            _ = ReplyAsync(root);
        else if (cmd.StartsWith("author:", StringComparison.Ordinal))
            _ = SearchByAuthorAsync(Uri.UnescapeDataString(cmd["author:".Length..]));
        else if (cmd.StartsWith("label:", StringComparison.Ordinal))
            _ = FilterByLabelAsync(Uri.UnescapeDataString(cmd["label:".Length..]));
        else if (cmd.StartsWith("goto:", StringComparison.Ordinal) && long.TryParse(cmd["goto:".Length..], out var gid) &&
                 _reviewComments.FirstOrDefault(x => x.Id == gid) is { } target)
            GoToComment(target);
    }

    // ---- CI のチェック (G3)

    /// <summary>
    /// 実行中のチェックがあるあいだ、結果を短い間隔で確かめる (GitHub にはデスクトップのアプリへ結果を送る仕組みがないため)。
    /// PR を表示していて、ウィンドウが前にあるときだけ。終わったら止める。
    /// </summary>
    private readonly System.Windows.Threading.DispatcherTimer _checksTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool _checksTimerHooked;

    private void UpdateChecksPolling()
    {
        if (!_checksTimerHooked)
        {
            _checksTimerHooked = true;
            _checksTimer.Tick += async (_, _) =>
            {
                if (!IsVisible || Owner is not { IsActive: true }) return;
                if (_current is { IsPull: true, State: "open" } cur && cur.Head?.Sha is { Length: > 0 } sha) await LoadChecksAsync(cur, sha, _detailReq);
                else _checksTimer.Stop();
            };
        }
        bool on = _checksRunning && !(App.TestMode && !App.TestAutoFetch);
        if (on && !_checksTimer.IsEnabled) _checksTimer.Start();
        else if (!on) _checksTimer.Stop();
    }

    private async Task LoadChecksAsync(GhItem pr, string sha, int req)
    {
        try
        {
            var summary = await (await _svc!.GetClientAsync()).GetChecksAsync(sha);
            if (req != _detailReq) return;
            bool wasRunning = _checksRunning;
            _checksRunning = summary.Key == "running" || summary.Running > 0;
            UpdateChecksPolling();
            // 実行中だったチェックが終わった: マージできるか (mergeable_state) も変わるので PR を読み直す
            if (wasRunning && !_checksRunning && _checkSummary != null && _current?.Number == pr.Number)
                _ = ReloadKeepingTabAsync(keepScroll: true);
            _checkSummary = summary;
            ChecksList.ItemsSource = summary.Checks;
            ChecksMessage.Visibility = summary.Checks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ChecksMessage.Text = L("このプルリクエストには CI のチェックがありません\n(GitHub Actions などが設定されていないか、まだ実行されていません)");
            TabChecksText.Text = summary.Checks.Count == 0 ? L("チェック") : L($"チェック ({summary.Done} / {summary.Checks.Count})");
            if (summary.Checks.Count == 0) return;
            ChecksChip.Visibility = Visibility.Visible;
            ChecksChipText.Text = ChecksChipLabel(summary.Key, summary.Done, summary.Checks.Count);
            ChecksChip.ToolTip = summary.Title + "\n" + summary.Progress + L(" (") + summary.Breakdown + L(")")
                + (_checksRunning ? L("\n実行中は 15 秒ごとに結果を確かめます") : "");
            ChecksChip.Background = summary.Key switch
            {
                "fail" => (Brush)FindResource("Gh.Closed"),
                "running" => (Brush)FindResource("Badge.Tag"),
                _ => (Brush)FindResource("Gh.Open"),
            };
            if (_current != null) UpdateMergeBox(_current);   // マージの欄にもチェックの結果を出す
        }
        catch (GitHubException ex)
        {
            if (req != _detailReq) return;
            ChecksMessage.Visibility = Visibility.Visible;
            ChecksMessage.Text = L("チェックを取得できませんでした: ") + ex.Message;
        }
    }

    private void OnChecksChipClick(object sender, MouseButtonEventArgs e) => TabChecks.IsChecked = true;

    private void OnCheckDetails(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GhCheck c } && c.Url.Length > 0) OpenUrl(c.Url);
    }

    // ---- タブ

    private void OnTabChanged(object sender, RoutedEventArgs e)
    {
        if (FilesPanel == null) return;
        ShowTab(TabFiles.IsChecked == true ? "files" : TabChecks.IsChecked == true ? "checks" : "conversation");
    }

    private void ShowTab(string tab)
    {
        ConversationPanel.Visibility = tab == "conversation" ? Visibility.Visible : Visibility.Collapsed;
        ChecksPanel.Visibility = tab == "checks" ? Visibility.Visible : Visibility.Collapsed;
        FilesPanel.Visibility = tab == "files" ? Visibility.Visible : Visibility.Collapsed;
        if (tab == "files" && !_filesLoaded) _ = LoadFilesAsync();
        else if (tab == "files") ApplyGoto();
    }

    private async Task LoadFilesAsync()
    {
        if (_svc == null || _current is not { IsPull: true } pr) return;
        _filesLoaded = true;
        FileDiff.Clear(L("読み込んでいます…"));
        try
        {
            var files = await (await _svc.GetClientAsync()).ListPullFilesAsync(pr.Number);
            if (_current?.Number != pr.Number) return;
            var rows = files.Select(f => new GhFileRow { File = f }).ToList();
            FilesList.ItemsSource = rows;
            UpdateFileCounts();
            var target = _goto is { } g ? rows.FirstOrDefault(r => r.Name == g.Path) : null;
            if (target != null) FilesList.SelectedItem = target;
            else if (files.Count > 0) FilesList.SelectedIndex = 0;
            else FileDiff.Clear(L("変更されたファイルはありません"));
        }
        catch (GitHubException ex)
        {
            FileDiff.Clear(ex.Message);
        }
    }

    /// <summary>API の patch (@@ から始まる) に diff の見出しを付けて、差分ビューアで表示する。</summary>
    private void OnFileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (FilesList.SelectedItem is not GhFileRow row) return;
        var f = row.File;
        var item = new FileItem { Path = f.Filename, OrigPath = f.PreviousFilename, Status = row.StatusLabel[0] };
        if (string.IsNullOrEmpty(f.Patch))
        {
            FileDiff.Clear(L("差分を表示できません (バイナリ、または大きすぎるファイルです)"));
            return;
        }
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"diff --git a/{f.PreviousFilename ?? f.Filename} b/{f.Filename}\n");
        sb.Append(CultureInfo.InvariantCulture, $"--- a/{f.PreviousFilename ?? f.Filename}\n+++ b/{f.Filename}\n");
        sb.Append(f.Patch.Replace("\r\n", "\n"));
        if (!f.Patch.EndsWith('\n')) sb.Append('\n');
        FileDiff.Show(item, Encoding.UTF8.GetBytes(sb.ToString()), DiffMode.ReadOnly);
        ApplyNotes();
        if (_goto is { } g && g.Path == f.Filename)
        {
            _goto = null;
            if (g.Line is { } line && FindLine(g.Side, line) is { } dl) FileDiff.ScrollTo(dl);
        }
    }

    // ================================================================== レビュー (G2)

    /// <summary>差分の行 → API の位置 (LEFT = 変更前の行番号 / RIGHT = 変更後の行番号)。</summary>
    private static (string Side, int Line)? PositionOf(DiffLine l) => l.Kind switch
    {
        DiffLineKind.Delete when l.OldNo is { } o => ("LEFT", o),
        DiffLineKind.Add or DiffLineKind.Context when l.NewNo is { } n => ("RIGHT", n),
        _ => null,
    };

    private DiffLine? FindLine(string? side, int line) => side == "LEFT"
        ? FileDiff.CurrentLines.FirstOrDefault(l => l.Kind is DiffLineKind.Delete or DiffLineKind.Context && l.OldNo == line)
        : FileDiff.CurrentLines.FirstOrDefault(l => l.Kind is DiffLineKind.Add or DiffLineKind.Context && l.NewNo == line);

    /// <summary>表示中のファイルの行に、送信済みのスレッドと未送信のコメントを付ける。</summary>
    private void ApplyNotes()
    {
        if (FilesList.SelectedItem is not GhFileRow row) return;
        var path = row.Name;
        foreach (var l in FileDiff.CurrentLines) l.Notes = null;
        void Add(DiffLine? l, DiffNote n) { if (l != null) (l.Notes ??= new()).Add(n); }

        var replies = _reviewComments.Where(c => c.InReplyToId != null).ToLookup(c => c.InReplyToId!.Value);
        foreach (var root in _reviewComments.Where(c => c.InReplyToId == null && c.Path == path && c.Line != null).OrderBy(c => c.CreatedAt))
        {
            var line = FindLine(root.Side, root.Line!.Value);
            Add(line, new DiffNote { Author = root.User?.Login ?? "", At = root.CreatedAt, Body = root.Body, Tag = root });
            foreach (var r in replies[root.Id].OrderBy(c => c.CreatedAt))
                Add(line, new DiffNote { Author = r.User?.Login ?? "", At = r.CreatedAt, Body = r.Body, IsReply = true, Tag = root });
        }
        foreach (var p in Pending.Where(p => p.Path == path))
            Add(FindLine(p.Side, p.Line), new DiffNote { Author = _me ?? L("自分"), Body = p.Body, IsPending = true, Tag = p });
        FileDiff.RefreshNotes();
    }

    private void UpdateFileCounts()
    {
        if (FilesList.ItemsSource is not IEnumerable<GhFileRow> rows) return;
        foreach (var r in rows)
            r.Comments = _reviewComments.Count(c => c.Path == r.Name) + Pending.Count(p => p.Path == r.Name);
    }

    private void UpdatePendingUi()
    {
        int n = Pending.Count;
        PendingActions.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReviewBarText.Text = n > 0
            ? L($"未送信の行コメント {n} 件 (Edamichi を閉じても保存されます) — 「レビューを送信」で、コメント / 承認 / 変更を要求 としてまとめて送ります")
            : L("行を右クリック →「この行にコメント」でレビューのコメントを書けます (Shift / Ctrl + クリックで複数行を選ぶと範囲に)");
        ReviewBarText.Foreground = (Brush)FindResource(n > 0 ? "Text" : "TextDim");
        ReviewButton.Content = n > 0 ? L($"レビューを送信 ({n})") : L("レビュー");
        UpdateFileCounts();
    }

    /// <summary>差分の行の右クリックに出す項目。</summary>
    private IEnumerable<Control> BuildLineMenu(DiffLine line, IReadOnlyList<DiffLine> selected)
    {
        if (_current is not { IsPull: true } || FilesList.SelectedItem is not GhFileRow row) yield break;
        if (PositionOf(line) != null)
        {
            // 同じハンク内で複数行を選んでいれば範囲へのコメント
            var range = selected.Where(l => PositionOf(l) != null).ToList();
            if (range.Count < 2 || !range.Contains(line) || range.Any(l => l.HunkIndex != line.HunkIndex)) range = new() { line };
            var mi = new MenuItem { Header = range.Count > 1 ? L($"選択した {range.Count} 行にコメント") : L("この行にコメント") };
            mi.Click += async (_, _) => await AddLineCommentAsync(row.Name, range);
            yield return mi;
        }
        foreach (var n in line.Notes ?? new())
        {
            if (n.Tag is GhReviewComment root && !n.IsReply)
            {
                var mi = new MenuItem { Header = L($"{root.User?.Login} さんのコメントに返信") };
                mi.Click += async (_, _) => await ReplyAsync(root);
                yield return mi;
            }
            else if (n.Tag is PendingReviewComment p)
            {
                var edit = new MenuItem { Header = L("未送信のコメントを編集") };
                edit.Click += async (_, _) => await EditPendingAsync(p);
                yield return edit;
                var del = new MenuItem { Header = L("未送信のコメントを削除") };
                del.Click += (_, _) => { Pending.Remove(p); SavePending(); ApplyNotes(); UpdatePendingUi(); };
                yield return del;
            }
        }
    }

    /// <summary>行 (または範囲) へのコメントを書く。既定はレビューに追加 (まとめて送信)、すぐに送ることもできる。</summary>
    private async Task AddLineCommentAsync(string path, IReadOnlyList<DiffLine> range)
    {
        if (_current is not { IsPull: true } pr || _svc == null) return;
        var first = PositionOf(range[0])!.Value;
        var last = PositionOf(range[^1])!.Value;
        var p0 = new PendingReviewComment
        {
            Path = path, Line = last.Line, Side = last.Side,
            StartLine = range.Count > 1 ? first.Line : null, StartSide = range.Count > 1 ? first.Side : null,
        };
        var d = new PromptDialog(Owner, L("行にコメント"), L("レビューに追加"), width: 720);
        d.AddText($"{path}   {p0.LineText}", dim: true, mono: true);
        var quote = string.Join("\n", range.Select(l => l.Prefix + l.Text).Take(6)) + (range.Count > 6 ? "\n…" : "");
        d.AddElement(Plain(quote, mono: true));
        var box = new MarkdownBox(RenderAsync, height: 170, placeholder: L("コメントを書く (Markdown が使えます。```suggestion で修正案も書けます)"));
        d.AddElement(box);
        var now = d.AddCheckBox(L("すぐに送信する (レビューにまとめず、このコメントだけを送る)"));
        now.Margin = new Thickness(0, 10, 0, 0);
        now.Checked += (_, _) => d.OkButton.Content = L("コメントを送信");
        now.Unchecked += (_, _) => d.OkButton.Content = L("レビューに追加");
        d.AddValidator(() => string.IsNullOrWhiteSpace(box.Text) ? L("コメントを入力してください。") : null);
        if (!await ShowDialogAsync(d)) return;
        p0.Body = box.Text.Trim();

        if (now.IsChecked == true)
        {
            try
            {
                await (await _svc.GetClientAsync()).SubmitReviewAsync(pr.Number, pr.Head?.Sha ?? "", "COMMENT", "", new[] { p0 });
                _host?.Notify(L($"✓ {pr.NumberText} の {path} にコメントしました"));
                await ReloadKeepingTabAsync();
            }
            catch (GitHubException ex) { _host?.ReportGitHubError(L("行へのコメント"), ex); }
            return;
        }
        Pending.Add(p0);
        SavePending();
        ApplyNotes();
        UpdatePendingUi();
    }

    private async Task EditPendingAsync(PendingReviewComment p)
    {
        var d = new PromptDialog(Owner, L("未送信のコメントを編集"), L("保存"), width: 720);
        d.AddText($"{p.Path}   {p.LineText}", dim: true, mono: true);
        var box = new MarkdownBox(RenderAsync, p.Body, height: 170);
        d.AddElement(box);
        d.AddValidator(() => string.IsNullOrWhiteSpace(box.Text) ? L("コメントを入力してください。") : null);
        if (!await ShowDialogAsync(d)) return;
        p.Body = box.Text.Trim();
        SavePending();
        ApplyNotes();
    }

    private async Task ReplyAsync(GhReviewComment root)
    {
        if (_current is not { IsPull: true } pr || _svc == null) return;
        var d = new PromptDialog(Owner, L("コメントに返信"), L("返信する"), width: 720);
        d.AddText($"{root.Path}   {root.LineText}", dim: true, mono: true);
        var quoted = Plain($"{root.User?.Login}: {root.Body}");
        quoted.MaxHeight = 120;
        d.AddElement(quoted);
        var box = new MarkdownBox(RenderAsync, height: 150);
        d.AddElement(box);
        d.AddValidator(() => string.IsNullOrWhiteSpace(box.Text) ? L("返信を入力してください。") : null);
        if (!await ShowDialogAsync(d)) return;
        try
        {
            await (await _svc.GetClientAsync()).ReplyReviewCommentAsync(pr.Number, root.Id, box.Text.Trim());
            _host?.Notify(L($"✓ {root.User?.Login} さんのコメントに返信しました"));
            await ReloadKeepingTabAsync();
        }
        catch (GitHubException ex) { _host?.ReportGitHubError(L("返信"), ex); }
    }

    /// <summary>レビューを送信 (コメント / 承認 / 変更を要求)。未送信の行コメントもまとめて送る。</summary>
    private async void OnReview(object sender, RoutedEventArgs e) => await SubmitReviewAsync();

    private async Task SubmitReviewAsync()
    {
        if (_current is not { IsPull: true } pr || _svc == null) return;
        var pending = Pending.ToList();
        bool own = _me != null && pr.User?.Login == _me;
        var d = new PromptDialog(Owner, L($"レビューを送信 — {pr.NumberText}"), L("レビューを送信"), width: 720);
        if (pending.Count > 0)
        {
            d.AddText(L($"未送信の行コメント {pending.Count} 件も一緒に送ります:")).Margin = new Thickness(0, 0, 0, 4);
            d.AddElement(Plain(string.Join("\n", pending.Select(p => $"{p.Path}  {p.LineText}  {FirstLine(p.Body)}")), mono: true));
        }
        else d.AddText(L("行へのコメントはありません (「変更ファイル」で行を右クリック →「この行にコメント」で追加できます)"), dim: true);
        d.AddText(L("まとめのコメント"), dim: true).Margin = new Thickness(0, 0, 0, 4);
        var box = new MarkdownBox(RenderAsync, height: 130, placeholder: L("全体へのコメント (承認のときは省略できます)")) { IsDocument = true };
        d.AddElement(box);
        d.AddText("").Margin = new Thickness(0, 0, 0, 4);
        var choice = d.AddRadios(new (string, string)[]
        {
            (L("コメント"), L("承認や変更の要求はせずに、意見だけを伝えます")),
            (L("承認"), L("このまま取り込んでよいと伝えます (Approve)")),
            (L("変更を要求"), L("取り込む前に修正が必要だと伝えます (Request changes)。マージを止める設定のリポジトリもあります")),
        }, 0, translate: false);
        if (own)
        {
            d.LastRadios[1].IsEnabled = d.LastRadios[2].IsEnabled = false;
            d.AddText(L("自分のプルリクエストは、承認・変更の要求はできません (GitHub の仕様)。コメントとして送れます。"), dim: true);
        }
        d.AddValidator(() => choice() switch
        {
            0 when string.IsNullOrWhiteSpace(box.Text) && pending.Count == 0 => L("まとめのコメントを書くか、行にコメントを追加してください。"),
            2 when string.IsNullOrWhiteSpace(box.Text) => L("変更を要求するときは、まとめのコメントに理由を書いてください。"),
            _ => null,
        });
        if (!await ShowDialogAsync(d)) return;
        var ev = choice() switch { 1 => "APPROVE", 2 => "REQUEST_CHANGES", _ => "COMMENT" };
        try
        {
            var review = await (await _svc.GetClientAsync()).SubmitReviewAsync(pr.Number, pr.Head?.Sha ?? "", ev, box.Text.Trim(), pending);
            Store.Remove(PendingReviewStore.Key(_svc.Repo, pr.Number));
            _host?.Notify(L($"✓ {pr.NumberText} にレビューを送信しました ({review.StateText})"));
            await ReloadKeepingTabAsync();
        }
        catch (GitHubException ex) { _host?.ReportGitHubError(L("レビューの送信"), ex); }
    }

    /// <summary>そのまま表示する文字列 (コードやコメント本文。用語の置き換えをしない)。</summary>
    private static TextBlock Plain(string text, bool mono = false)
    {
        var tb = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
            Foreground = (Brush)Application.Current.FindResource("TextDim"),
        };
        if (mono) tb.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
        return tb;
    }

    private static string FirstLine(string s)
    {
        var l = s.Split('\n')[0].Trim();
        return l.Length > 40 ? l[..40] + "…" : l;
    }

    private void OnDiscardPending(object sender, RoutedEventArgs e)
    {
        if (_current == null || Pending.Count == 0) return;
        if (!PromptDialog.Confirm(Owner, L("未送信のコメントを破棄"), L($"まだ送信していない行コメント {Pending.Count} 件を破棄します。"), L("破棄"), danger: true)) return;
        Pending.Clear();
        SavePending();
        ApplyNotes();
        UpdatePendingUi();
    }

    /// <summary>読み直す (変更ファイルを見ていたら、同じファイルのまま)。</summary>
    private async Task ReloadKeepingTabAsync(bool keepScroll = false)
    {
        if (_current == null) return;
        var tab = TabFiles.IsChecked == true ? "files" : TabChecks.IsChecked == true ? "checks" : "conversation";
        var path = (FilesList.SelectedItem as GhFileRow)?.Name;
        await LoadDetailAsync(_current.Number, _current.IsPull, keepScroll);
        if (tab == "files")
        {
            if (path != null) _goto = (path, null, null);
            TabFiles.IsChecked = true;
        }
        else if (tab == "checks") TabChecks.IsChecked = true;
    }

    /// <summary>会話タブの行コメントから、変更ファイルの該当行へ。</summary>
    private void GoToComment(GhReviewComment c)
    {
        _goto = (c.Path, c.Side, c.Line);
        if (TabFiles.IsChecked == true) ApplyGoto();
        else TabFiles.IsChecked = true;   // ShowTab → 読み込み済みなら ApplyGoto
    }

    private void ApplyGoto()
    {
        if (_goto is not { } g || FilesList.ItemsSource is not IEnumerable<GhFileRow> rows) return;
        var row = rows.FirstOrDefault(r => r.Name == g.Path);
        if (row == null) { _goto = null; return; }
        if (FilesList.SelectedItem == row) OnFileSelected(this, null!);
        else FilesList.SelectedItem = row;
    }

    // ================================================================== 操作

    private async void OnComment(object sender, RoutedEventArgs e) => await PostCommentAsync();

    // ---- コメント欄: ふだんは 1 行のバー。クリック (または C キー) で開く

    private void SetCommentExpanded(bool expanded, bool focus = false)
    {
        CommentCollapsed.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        CommentExpanded.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        var draft = _commentBox?.Text.Trim() ?? "";
        CommentBarText.Text = draft.Length > 0 ? L("書きかけのコメント: ") + draft.ReplaceLineEndings(" ") : L("コメントを書く…");
        if (expanded && focus && _commentBox != null)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => _commentBox.Editor.Focus());
    }

    private void OnCommentBarClick(object sender, MouseButtonEventArgs e) => SetCommentExpanded(true, focus: true);

    private void OnCommentBarHover(object sender, MouseEventArgs e) =>
        CommentBar.BorderBrush = (Brush)FindResource(CommentBar.IsMouseOver ? "Accent" : "BorderBrush");

    private void OnCommentCollapse(object sender, RoutedEventArgs e) => SetCommentExpanded(false);

    private void OnCloseLinkClick(object sender, MouseButtonEventArgs e) => OnCloseReopen(sender, e);

    /// <summary>テスト用: 表示を変えずに、GitHub 側で表示中の項目にコメントを付ける (ブラウザなど、ほかから付けたことにする)。</summary>
    public async Task AddCommentElsewhereForTestAsync(string body)
    {
        if (_svc == null || _current == null) return;
        await (await _svc.GetClientAsync()).AddCommentAsync(_current.Number, body);
    }

    /// <summary>テスト用: 会話タブを一番下までスクロールする。</summary>
    public async Task ScrollTimelineToEndForTestAsync()
    {
        try { await Timeline.Web.ExecuteScriptAsync("window.scrollTo(0, document.body.scrollHeight)"); } catch { }
    }

    /// <summary>テスト用: コメント欄を開いた状態にする (スクリーンショット)。</summary>
    public void ExpandCommentForTest() => SetCommentExpanded(true);

    private async Task PostCommentAsync()
    {
        var body = _commentBox?.Text.Trim() ?? "";
        if (_svc == null || _current == null || body.Length == 0) return;
        CommentButton.IsEnabled = false;
        try
        {
            await (await _svc.GetClientAsync()).AddCommentAsync(_current.Number, body);
            _commentBox!.Text = "";
            _commentBox.ShowWrite();
            SetCommentExpanded(false);
            await LoadDetailAsync(_current.Number, _current.IsPull);
            _host?.Notify(L($"✓ {_current.NumberText} にコメントしました"));
        }
        catch (GitHubException ex) { _host?.ReportGitHubError(L("コメント"), ex); }
        finally { CommentButton.IsEnabled = true; }
    }

    private async Task EditCommentAsync(GhComment c)
    {
        if (_svc == null || _current == null) return;
        var d = new PromptDialog(Owner, L("コメントを編集"), L("保存"), width: 720);
        var box = new MarkdownBox(RenderAsync, c.Body ?? "", height: 260);
        d.AddElement(box);
        if (d.ShowDialog() != true) return;
        try
        {
            await (await _svc.GetClientAsync()).EditCommentAsync(c.Id, box.Text);
            await LoadDetailAsync(_current.Number, _current.IsPull);
        }
        catch (GitHubException ex) { _host?.ReportGitHubError(L("コメントの編集"), ex); }
    }

    private async void OnEdit(object sender, RoutedEventArgs e)
    {
        if (_svc == null || _current == null) return;
        var it = _current;
        var d = new PromptDialog(Owner, (it.IsPull ? L("プルリクエスト") : "Issue") + L($" {it.NumberText} を編集"), L("保存"), width: 760);
        var title = d.AddTextBox(L("タイトル"), it.Title, null, s => string.IsNullOrWhiteSpace(s) ? L("タイトルを入力してください。") : null);
        d.AddText(L("説明"), dim: true).Margin = new Thickness(0, 0, 0, 4);
        var body = new MarkdownBox(RenderAsync, it.Body ?? "", height: 300) { IsDocument = true };
        d.AddElement(body);
        var labels = d.AddTextBox(L("ラベル (カンマ区切り)"), string.Join(", ", it.Labels.Select(l => l.Name)), L("例: bug, enhancement"));
        if (d.ShowDialog() != true) return;
        try
        {
            var newLabels = labels.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            bool labelsChanged = !newLabels.SequenceEqual(it.Labels.Select(l => l.Name));
            await (await _svc.GetClientAsync()).UpdateAsync(it, title.Text.Trim(), body.Text, labels: labelsChanged ? newLabels : null);
            await LoadListAsync(it.Number);
            await LoadDetailAsync(it.Number, it.IsPull);
            _host?.Notify(L($"✓ {it.NumberText} を更新しました"));
        }
        catch (GitHubException ex) { _host?.ReportGitHubError(L("編集"), ex); }
    }

    private async void OnCloseReopen(object sender, RoutedEventArgs e)
    {
        if (_svc == null || _current == null) return;
        var it = _current;
        bool close = it.State == "open";
        var what = it.IsPull ? L("プルリクエスト") : "Issue";
        if (close && !PromptDialog.Confirm(Owner, L("クローズする"),
                L($"{what} {it.NumberText} 「{it.Title}」をクローズします。") + (it.IsPull ? L("\nマージはされません (あとで再オープンできます)。") : ""), L("クローズする")))
            return;
        try
        {
            await (await _svc.GetClientAsync()).UpdateAsync(it, state: close ? "closed" : "open");
            await LoadListAsync(it.Number);
            await LoadDetailAsync(it.Number, it.IsPull);
            _host?.Notify(close ? L($"✓ {it.NumberText} をクローズしました") : L($"✓ {it.NumberText} を再オープンしました"));
        }
        catch (GitHubException ex) { _host?.ReportGitHubError(close ? L("クローズ") : L("再オープン"), ex); }
    }

    private async void OnCheckout(object sender, RoutedEventArgs e)
    {
        if (_current is { IsPull: true } pr && _host != null) await _host.CheckoutPullRequestAsync(pr);
    }

    private async void OnNew(object sender, RoutedEventArgs e)
    {
        if (_host == null) return;
        if (_pulls) await _host.CreatePullRequestAsync(null);
        else await _host.CreateIssueAsync();
    }

    /// <summary>作成した項目を一覧で選ぶ。</summary>
    public async Task ShowCreatedAsync(GhItem created)
    {
        _pulls = created.IsPull;
        _state = "open";
        StateOpen.IsChecked = true;
        MineAll.IsChecked = true;
        await ShowKindAsync(created.IsPull, reload: true);
        await LoadListAsync(created.Number);
    }

    /// <summary>番号を指定して開く (ブランチの PR バッジから)。</summary>
    public async Task OpenNumberAsync(int number, bool pull)
    {
        await ShowKindAsync(pull);
        await LoadDetailAsync(number, pull);
    }

    private void OnOpenInBrowser(object sender, RoutedEventArgs e)
    {
        if (_current != null) OpenUrl(_current.HtmlUrl);
    }

    // タイトルのリンク: マウスを乗せたら下線 (GitHub と同じ)
    private void OnTitleLinkEnter(object sender, MouseEventArgs e) => DetailTitleLink.TextDecorations = TextDecorations.Underline;
    private void OnTitleLinkLeave(object sender, MouseEventArgs e) => DetailTitleLink.TextDecorations = null;

    /// <summary>状態の色 (GitHub と同じ)。</summary>
    private Brush StateBrush(GhItem item) => (Brush)FindResource(item.ChipKey switch
    {
        "merged" => "Gh.Merged",
        "closed" => "Gh.Closed",
        "done" => "Gh.Done",
        "draft" => "Gh.Draft",
        _ => "Gh.Open",
    });

    /// <summary>状態のアイコン (GitHub と同じ形)。</summary>
    private Geometry StateIcon(GhItem item) => (Geometry)FindResource(item.ChipKey switch
    {
        "merged" => "Icon.Merge",
        "closed" => "Icon.PrClosed",
        "done" => "Icon.IssueClosed",
        _ => item.IsPull ? "Icon.PrOpen" : "Icon.IssueOpen",
    });

    // ---- ラベルで絞り込む (一覧・見出しのラベルをクリック)

    private void OnLabelPillDown(object sender, MouseButtonEventArgs e) => e.Handled = true;   // 一覧の行を選ばない

    private async void OnLabelPillClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GhLabel label) return;
        e.Handled = true;
        await FilterByLabelAsync(label.Name);
    }

    /// <summary>そのラベルの付いたものを検索する (検索欄に label:"名前" を入れて GitHub で検索)。</summary>
    public async Task FilterByLabelAsync(string name)
    {
        if (name.Length == 0 || _svc == null) return;
        SearchBox.Text = name.Contains(' ') ? $"label:\"{name}\"" : $"label:{name}";
        await RunSearchAsync();
    }

    /// <summary>gh の使用中のアカウントが変わった: 一覧と表示中のものを、新しいアカウントで読み直す。</summary>
    public async Task OnAccountChangedAsync()
    {
        _me = null;
        if (_loaded) await RefreshAsync();
    }

    /// <summary>見出しのチェックのチップ: 「チェック完了・9/9」のように短く (詳しくはマウスを合わせると出る)。</summary>
    public static string ChecksChipLabel(string key, int done, int total) =>
        (key switch { "fail" => L("チェック失敗"), "running" => L("チェック実行中"), _ => L("チェック完了") }) + (Loc.English ? " · " : "・") + $"{done}/{total}";

    /// <summary>詳細の見出しのブランチ名のリンク。クリックで履歴のそのブランチの先頭のコミットへ。</summary>
    private System.Windows.Documents.Hyperlink BranchLink(string name, string? sha)
    {
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(name))
        {
            TextDecorations = null, Foreground = (Brush)FindResource("Accent"), Cursor = Cursors.Hand,
            ToolTip = Terms.T(L($"クリックで履歴の {name} を表示")),
        };
        link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
        link.MouseLeave += (_, _) => link.TextDecorations = null;
        link.Click += (_, _) => _host?.JumpToBranch(name, sha);
        return link;
    }

    private void OnOpenTerminal(object sender, RoutedEventArgs e) => _host?.OpenTerminal();

    public static void OpenUrl(string url)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal) && !url.StartsWith("http://", StringComparison.Ordinal)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    /// <summary>
    /// WebView2 は WPF の上に重なって描画されるため、クイック起動などを上に出すときは一時的に隠す。
    /// </summary>
    public void SetWebHidden(bool hidden)
    {
        var v = hidden ? Visibility.Hidden : Visibility.Visible;
        Timeline.Visibility = v;
        if (_commentBox != null) _commentBox.Preview.Web.Visibility = v;
    }

    // ---- テスト用
    /// <summary>テスト用: 変更ファイルを開き、未送信の行コメントを 1 件追加した状態にする。</summary>
    private async Task AddPendingForTestAsync()
    {
        TabFiles.IsChecked = true;
        for (int i = 0; i < 40 && FileDiff.CurrentLines.Count == 0; i++) await Task.Delay(100);
        if (FilesList.SelectedItem is not GhFileRow row) return;
        if (!Pending.Any())
            Pending.Add(new PendingReviewComment
            {
                Path = row.Name, Line = 13, Side = "RIGHT",
                Body = L("`Password.Length > 0` だと空白だけのパスワードも通るので、`!string.IsNullOrWhiteSpace(Password)` にしませんか？"),
            });
        SavePending();
        ApplyNotes();
        UpdatePendingUi();
        if (FindLine("RIGHT", 13) is { } l) FileDiff.ScrollTo(l);
        await Task.Delay(300);
    }

    public async Task SubmitReviewForTestAsync()
    {
        await AddPendingForTestAsync();
        await SubmitReviewAsync();
    }

    public async Task SelectTabForTest(string tab)
    {
        if (tab == "listend")
        {
            // 一覧を下までスクロールして、続きの読み込みを確認する
            for (int i = 0; i < 6; i++)
            {
                FindScroll(ItemsList)?.ScrollToEnd();
                await Task.Delay(500);
            }
        }
        else if (tab.StartsWith("author=", StringComparison.Ordinal))
        {
            await SearchByAuthorAsync(tab[7..]);
            await Task.Delay(800);
        }
        else if (tab.StartsWith("search=", StringComparison.Ordinal))
        {
            SearchBox.Text = tab[7..];
            await Task.Delay(1800);
        }
        else if (tab == "conflict")
        {
            // GitHub がコンフリクトありと判定したことにする (マージの欄の「コンフリクトを解決」を撮る)
            if (_current is { IsPull: true } pr) { pr.Mergeable = false; pr.MergeableState = "dirty"; UpdateMergeBox(pr); }
        }
        else if (tab == "closed")
        {
            // クローズ済みに切り替える (空の一覧の表示を撮る)
            StateClosed.IsChecked = true;
            await Task.Delay(1200);
        }
        else if (tab == "pending") await AddPendingForTestAsync();
        else if (tab == "files") TabFiles.IsChecked = true;
        else if (tab == "checks") TabChecks.IsChecked = true;
        else if (tab.StartsWith("scroll", StringComparison.Ordinal) && Timeline.Web.CoreWebView2 != null)
        {
            // 会話の途中 (表・コード・タスクリスト) を撮るためにスクロールする
            await Task.Delay(500);
            var y = tab.Length > 6 ? tab[6..] : "document.body.scrollHeight";
            await Timeline.Web.ExecuteScriptAsync($"window.scrollTo(0, {y})");
            await Task.Delay(300);
        }
    }

    public void SelectMineForTest(string mine)
    {
        if (mine == "review") MineReview.IsChecked = true;
        else if (mine == "author") MineAuthor.IsChecked = true;
        else if (mine == "assignee") MineAssignee.IsChecked = true;
    }
}
