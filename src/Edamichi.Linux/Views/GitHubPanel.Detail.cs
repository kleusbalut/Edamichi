using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.GitHub;
using Edamichi.Views;

namespace Edamichi.Linux.Views;

/// <summary>プルリクエスト / Issue の詳細: 見出し・会話・チェック・コメント・編集・クローズ。</summary>
public sealed partial class GitHubPanel
{
    private GhItem? _current;
    private List<GhComment> _comments = new();
    private List<GhReview> _reviews = new();
    private List<GhReviewComment> _reviewComments = new();
    private int _detailReq;
    private string? _me;

    private readonly TextBlock _placeholder = new() { Text = L("左の一覧から選んでください"), Foreground = Palette.TextDim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly DockPanel _detail = new() { IsVisible = false };
    private readonly Border _titleHost = new(), _metaHost = new() { VerticalAlignment = VerticalAlignment.Center }, _branchHost = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly WrapPanel _labels = new() { Margin = new Thickness(0, 5, 0, 0) };
    private readonly Border _stateChip = new() { CornerRadius = new CornerRadius(13), Padding = new Thickness(10, 4, 12, 4), Margin = new Thickness(0, 0, 10, 0) };
    private readonly Border _checksChip = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 2, 9, 3), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
    private readonly Button _checkout = new() { Content = Terms.T(L("ブランチをチェックアウト")), VerticalAlignment = VerticalAlignment.Top };
    private readonly Segment _tabs = new(("conversation", L("会話"), null), ("checks", L("チェック"), null), ("files", L("変更ファイル"), null)) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 10) };
    private readonly Border _noTabs = new() { Height = 10 };
    private readonly TimelineView _timeline = new();
    private readonly DockPanel _conversation = new();
    private readonly StackPanel _checkList = new();
    private readonly ScrollViewer _checksPanel = new() { IsVisible = false };

    // コメント欄: ふだんは 1 行。押すか C キーで開く
    private MarkdownBox _comment = null!;
    private readonly Dictionary<string, string> _drafts = new();
    private readonly Border _commentHost = new();
    private readonly DockPanel _commentBar = new();
    private readonly StackPanel _commentOpen = new();
    private readonly TextBlock _commentBarText = Palette.Label("", 12.5, Palette.TextDim);
    private Button _closeLink = null!;
    private readonly Button _closeButton = new(), _send = new() { Content = L("コメントする"), Classes = { "accent" } };

    private Control BuildDetail()
    {
        // ---- 見出し
        var edit = Palette.SmallButton(L("編集"), async () => await EditAsync(), L("タイトル・説明・ラベルを編集"));
        _checkout.Click += async (_, _) => { if (_current is { IsPull: true } pr) await _view.CheckoutPullRequestAsync(pr); };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 2, 0, 0), Children = { edit, _checkout } };
        DockPanel.SetDock(actions, Dock.Right);
        _checksChip.PointerPressed += (_, _) => ShowTab("checks");
        _tabs.Changed += ShowTab;
        var state = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { _stateChip, _checksChip, _metaHost } };
        DockPanel.SetDock(_stateChip, Dock.Left);
        DockPanel.SetDock(_checksChip, Dock.Left);
        var header = new Border
        {
            Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 12, 16, 0), MinHeight = 80,
            Child = new StackPanel { Children = { new DockPanel { Children = { actions, _titleHost } }, state, _branchHost, _labels, _tabs, _noTabs } },
        };
        DockPanel.SetDock(header, Dock.Top);
        _detail.Children.Add(header);

        // ---- コメント欄
        _commentBarText.Margin = new Thickness(10, 0);
        var open = new Border { Background = Palette.Bg0, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Height = 32, Cursor = new Cursor(StandardCursorType.Ibeam), Child = _commentBarText };
        ToolTip.SetTip(open, L("C キーでも開けます"));
        open.PointerPressed += (_, _) => OpenComment(true, focus: true);
        _closeLink = Palette.LinkButton("", async () => await CloseOrReopenAsync());
        _closeButton.Click += async (_, _) => await CloseOrReopenAsync();
        _send.Click += async (_, _) => await PostCommentAsync();
        DockPanel.SetDock(_closeLink, Dock.Right);
        _commentBar.Children.Add(_closeLink);
        _commentBar.Children.Add(open);
        var fold = Palette.LinkButton(L("閉じる"), () => OpenComment(false));
        DockPanel.SetDock(fold, Dock.Left);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { _closeButton, _send } };
        _commentOpen.Children.Add(_commentHost);
        _commentOpen.Children.Add(new DockPanel { Children = { fold, buttons } });
        var commentArea = new Border { Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 8), Child = new Panel { Children = { _commentBar, _commentOpen } } };
        DockPanel.SetDock(commentArea, Dock.Bottom);
        BuildMergeBox();
        DockPanel.SetDock(_mergeBox, Dock.Bottom);
        _conversation.Children.Add(commentArea);
        _conversation.Children.Add(_mergeBox);
        _conversation.Children.Add(_timeline);
        _timeline.Command += OnCommand;
        _timeline.AddressResolver = AddressOf;
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.C || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox || _current == null || !_commentBar.IsEffectivelyVisible) return;
            e.Handled = true;
            OpenComment(true, focus: true);
        };
        _checksPanel.Content = _checkList;
        _detail.Children.Add(new Panel { Children = { _conversation, _checksPanel, BuildFiles() } });
        return new Panel { Children = { _placeholder, _detail } };
    }

    private bool IsShown(GhItem i) => _current is { } c && c.Number == i.Number && c.IsPull == i.IsPull;
    internal GhItem? Current => _current;
    private string DraftKey(GhItem i) => $"{_svc?.Repo.FullName}#{i.Number}";

    /// <summary>詳細を閉じて「選んでください」に戻す。</summary>
    private void ClearDetail()
    {
        _detailReq++;
        KeepDraft();
        _current = null;
        (_comments, _reviews, _reviewComments, _goto) = (new(), new(), new(), null);
        SetChecksRunning(false);
        _detail.IsVisible = false;
        _placeholder.IsVisible = true;
        _list.SelectedItem = null;
    }

    private void KeepDraft()
    {
        if (_current != null && _comment != null) _drafts[DraftKey(_current)] = _comment.Text;
    }

    /// <summary>一覧の選択を、表示中のものに合わせる (戻る / 進む・通知などから開いたときも)。</summary>
    private void SyncListSelection()
    {
        var row = _shown.FirstOrDefault(IsShown);
        if (ReferenceEquals(_list.SelectedItem, row)) return;
        _list.SelectedItem = row;
        if (row != null) _list.ScrollIntoView(row);
    }

    /// <param name="keepView">読み直し: 見ているタブ・スクロールの位置・選んだファイルを保つ。</param>
    public async Task LoadDetailAsync(int number, bool isPull, bool keepView = false)
    {
        if (_svc is not { } svc) return;
        var req = ++_detailReq;
        try
        {
            var client = await svc.GetClientAsync();
            var item = isPull ? await client.GetPullAsync(number) : await client.GetIssueAsync(number);
            var comments = client.ListCommentsAsync(number);
            var reviews = item.IsPull ? client.ListReviewsAsync(number) : Task.FromResult(new List<GhReview>());
            var lines = item.IsPull ? client.ListReviewCommentsAsync(number) : Task.FromResult(new List<GhReviewComment>());
            var events = LoadEventsAsync(client, number);
            var me = svc.GetMeAsync();
            await Task.WhenAll(comments, reviews, lines, events, me);
            if (req != _detailReq) return;
            keepView &= IsShown(item);
            if (!IsShown(item)) KeepDraft();
            (_current, _comments, _reviews, _reviewComments, _me) = (item, comments.Result, reviews.Result, lines.Result, me.Result);
            _view.VisitGitHub(item);
            SyncListSelection();
            RenderHeader(item, keepView);
            // 本文は手元で Markdown から組み立てるので、GitHub での変換は頼まない
            _timeline.Show(svc.Repo, TimelineBuilder.Build(item, _comments, _reviews, _reviewComments, events.Result, _me, _ => null, !Palette.Light), keepView);
            if (item.IsPull) await LoadChecksAsync(item, req);
        }
        catch (GitHubException ex) { if (req == _detailReq) _view.ReportGitHubError(L("読み込み"), ex); }
    }

    /// <summary>出来事を読む。取れなくても (古い GitHub Enterprise など) 会話は出す。</summary>
    private static async Task<List<GhTimelineEvent>> LoadEventsAsync(GitHubClient client, int number)
    {
        try { return await client.ListTimelineAsync(number); }
        catch (GitHubException) { return new(); }
    }

    private Task ReloadAsync() => _current is { } c ? LoadDetailAsync(c.Number, c.IsPull, keepView: true) : Task.CompletedTask;

    private LinkText NewText(double size, IBrush color)
    {
        var t = new LinkText { FontSize = size, Foreground = color, AddressResolver = u => AddressOf(u) };
        t.LinkClicked += OnCommand;
        return t;
    }

    private void RenderHeader(GhItem item, bool keepTab)
    {
        _placeholder.IsVisible = false;
        _detail.IsVisible = true;
        var title = NewText(19, Palette.Text);
        title.Append(item.Title, item.HtmlUrl, L("GitHub のページをブラウザで開く") + "\n" + item.HtmlUrl).Foreground = Palette.Text;
        title.Append(" " + item.NumberText).Foreground = Palette.TextDim;
        _titleHost.Child = title;
        _stateChip.Background = Palette.GhState(item);
        _stateChip.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Icons.Create(Icons.For(item), 13, Brushes.White, 1.5), Palette.Label(item.StateText, 12.5, Brushes.White, FontWeight.SemiBold) } };

        var meta = NewText(12.5, Palette.TextDim);
        void Users(IEnumerable<GhUser> users)
        {
            bool first = true;
            foreach (var u in users)
            {
                if (!first) meta.Append(", ");
                meta.Append(u.Login, "author:" + Uri.EscapeDataString(u.Login), L($"{u.Login} が作成したものを検索")).Foreground = Palette.Text;
                first = false;
            }
        }
        string At(DateTimeOffset t) => t.LocalDateTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
        if (item.User != null) Users(new[] { item.User });
        meta.Append(L($" が {At(item.CreatedAt)} に作成") + (item.IsMerged ? L($" ・ {At(item.MergedAt!.Value)} にマージ") : item.State == "closed" && item.ClosedAt is { } closed ? L($" ・ {At(closed)} にクローズ") : ""));
        if (item.Assignees.Count > 0) { meta.Append(L(" ・ 担当: ")); Users(item.Assignees); }
        if (item.RequestedReviewers.Count > 0) { meta.Append(L(" ・ レビュー依頼: ")); Users(item.RequestedReviewers); }
        _metaHost.Child = meta;

        _branchHost.IsVisible = item is { IsPull: true, Head: not null, Base: not null };
        if (_branchHost.IsVisible)
        {
            var t = NewText(12, Palette.TextDim);
            t.FontFamily = Palette.MonoFont;
            void Branch(string name) => t.Append(name, "branch:" + Uri.EscapeDataString(name), Terms.T(L($"クリックで履歴の {name} を表示")));
            Branch(item.Head!.Ref);
            t.Append("  →  ");
            Branch(item.Base!.Ref);
            if (item.ChangedFiles is { } files) t.Append(L($"   (+{item.Additions} −{item.Deletions}, {files} ファイル)"));
            _branchHost.Child = t;
        }
        _labels.Children.Clear();
        foreach (var l in item.Labels) _labels.Children.Add(TimelineView.LabelPill(l, x => _ = FilterByLabelAsync(x.Name)));
        _labels.IsVisible = item.Labels.Count > 0;

        bool open = item.State == "open";
        var close = Terms.T(open ? (item.IsPull ? L("プルリクエストをクローズ") : L("Issue をクローズ")) : L("再オープン"));
        ((TextBlock)_closeLink.Content!).Text = close;
        _closeButton.Content = close;
        _closeLink.IsVisible = _closeButton.IsVisible = !item.IsMerged;
        _checkout.IsVisible = _tabs.IsVisible = item.IsPull;
        _noTabs.IsVisible = !item.IsPull;
        _tabs.TextOf("files").Text = item.ChangedFiles is { } n ? L($"変更ファイル ({n})") : L("変更ファイル");

        if (!keepTab)
        {
            _comment = new MarkdownBox(_svc!.Repo, _drafts.GetValueOrDefault(DraftKey(item), ""), 96, L("コメントを書く (Markdown が使えます)"));
            _comment.Submitted += async () => await PostCommentAsync();
            _commentHost.Child = _comment;
            OpenComment(_comment.Text.Length > 0);   // 書きかけがあれば開いておく
            _checks = null;
            ShowChecks(item);
            _fileRows = null;
            _fileList.ItemsSource = null;
        }
        UpdateMergeBox(item);
        var selected = (_fileList.SelectedItem as FileRowItem)?.File.Filename;
        if (keepTab && _tabs.Value == "files") _goto ??= selected != null ? (selected, null, null) : null;
        _fileRows = null;   // 読み直したら、変更ファイルも次に見たときに読み直す
        UpdatePending();
        ShowTab(keepTab && item.IsPull ? _tabs.Value : "conversation");
    }

    private void ShowTab(string tab)
    {
        _tabs.Select(tab);
        (_conversation.IsVisible, _checksPanel.IsVisible, _filesPanel.IsVisible) = (tab == "conversation", tab == "checks", tab == "files");
        if (tab == "files") _ = LoadFilesAsync();
    }

    // ---- リンク

    /// <summary>画面の中の操作に対応する GitHub のページ。</summary>
    private string? AddressOf(string command)
    {
        if (_svc is not { } svc || command.Split(':', 2) is not [var kind, var arg]) return null;
        long id = long.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
        return kind switch
        {
            "author" => svc.Repo.UserUrl(Uri.UnescapeDataString(arg)),
            "label" => svc.Repo.LabelUrl(Uri.UnescapeDataString(arg)),
            "branch" => svc.Repo.BranchUrl(Uri.UnescapeDataString(arg), Uri.UnescapeDataString(arg) == _current?.Head?.Ref ? _current.Head.Repo?.FullName : null),
            "reply" or "goto" => _reviewComments.FirstOrDefault(c => c.Id == id)?.HtmlUrl,
            _ => null,
        };
    }

    private async void OnCommand(string command)
    {
        if (command.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { await Window.OpenUrlAsync(command); return; }
        if (command == "edit:body") { await EditAsync(); return; }
        var at = command.LastIndexOf(':');
        var (kind, arg) = (command[..at], Uri.UnescapeDataString(command[(at + 1)..]));
        long id = long.TryParse(arg, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
        switch (kind)
        {
            case "edit:comment" when _comments.FirstOrDefault(c => c.Id == id) is { } c: await EditCommentAsync(c); break;
            case "reply" when _reviewComments.FirstOrDefault(c => c.Id == id) is { } root: await ReplyAsync(root); break;
            case "goto" when _reviewComments.FirstOrDefault(c => c.Id == id) is { } target: _goto = (target.Path, target.Side, target.Line); ShowTab("files"); break;
            case "author": await SearchByAuthorAsync(arg); break;
            case "label": await FilterByLabelAsync(arg); break;
            case "branch" when _current is { } pr: _view.JumpToBranch(arg, arg == pr.Head?.Ref && _view.IsSameRepo(pr) ? pr.Head.Sha : null); break;
        }
    }

    // ---- チェック (CI)

    private GhCheckSummary? _checks;
    private bool _checksRunning;
    /// <summary>実行中のチェックがあるあいだ、結果を確かめる間隔 (表示していて、ウィンドウが前にあるときだけ)。</summary>
    private readonly DispatcherTimer _checksTimer = new() { Interval = TimeSpan.FromSeconds(15) };

    private void SetChecksRunning(bool running)
    {
        _checksRunning = running;
        if (running && !AppEnv.TestMode) _checksTimer.Start();
        else _checksTimer.Stop();
    }

    private async Task PollChecksAsync()
    {
        if (IsVisible && Window.IsActive && _current is { IsPull: true } pr) await LoadChecksAsync(pr, _detailReq);
    }

    private async Task LoadChecksAsync(GhItem pr, int req)
    {
        if (_svc == null || pr.Head?.Sha is not { Length: > 0 } sha) return;
        try
        {
            var summary = await (await _svc.GetClientAsync()).GetChecksAsync(sha);
            if (req != _detailReq) return;
            bool finished = _checksRunning && summary.Running == 0;
            SetChecksRunning(summary.Running > 0);
            _checks = summary;
            ShowChecks(pr);
            UpdateMergeBox(pr);
            if (finished) await ReloadAsync();   // 終わると、マージできるか (mergeable_state) も変わる
        }
        catch (GitHubException ex)
        {
            if (req != _detailReq) return;
            _checkList.Children.Clear();
            _checkList.Children.Add(new TextBlock { Text = L("チェックを取得できませんでした: ") + ex.Message, Margin = new Thickness(20), TextWrapping = TextWrapping.Wrap, Foreground = Palette.TextDim });
        }
    }

    private void ShowChecks(GhItem pr)
    {
        _checkList.Children.Clear();
        _checksChip.IsVisible = pr.IsPull && _checks is { Checks.Count: > 0 };
        _tabs.TextOf("checks").Text = _checks is { Checks.Count: > 0 } s ? L($"チェック ({s.Done} / {s.Checks.Count})") : L("チェック");
        if (_checks is not { Checks.Count: > 0 } sum)
        {
            _checkList.Children.Add(new TextBlock { Text = L("このプルリクエストには CI のチェックがありません\n(GitHub Actions などが設定されていないか、まだ実行されていません)"), Margin = new Thickness(20), Foreground = Palette.TextDim });
            return;
        }
        _checksChip.Background = sum.Key switch { "fail" => Palette.GhClosed, "running" => Palette.BadgeTag, _ => Palette.GhOpen };
        _checksChip.Child = Palette.Label(PullMerge.ChecksLabel(sum.Key, sum.Done, sum.Checks.Count), 11.5, Brushes.White, FontWeight.SemiBold);
        ToolTip.SetTip(_checksChip, sum.Title + "\n" + sum.Progress + L(" (") + sum.Breakdown + L(")") + (_checksRunning ? L("\n実行中は 15 秒ごとに結果を確かめます") : ""));
        foreach (var c in sum.Checks)
        {
            var color = c.Kind switch { "ok" => Palette.StAdded, "fail" => Palette.StDeleted, "running" => Palette.StModified, _ => Palette.TextDim };
            var icon = Palette.Label(c.Icon, 14, color, FontWeight.Bold);
            icon.Width = 22;
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Palette.Label(c.Duration, 11.5, Palette.TextDim) } };
            if (c.Url.Length > 0) right.Children.Add(Palette.LinkButton(L("詳細を開く"), () => _ = Window.OpenUrlAsync(c.Url), c.Url));
            DockPanel.SetDock(icon, Dock.Left);
            DockPanel.SetDock(right, Dock.Right);
            var text = new StackPanel
            {
                Children =
                {
                    Palette.Label(c.Name, 13, Palette.Text, FontWeight.SemiBold),
                    Palette.Label(string.Join("  ", new[] { c.ResultText, c.Source, c.Description }.Where(x => !string.IsNullOrEmpty(x))), 11.5, c.Kind == "fail" ? Palette.StDeleted : Palette.TextDim),
                },
            };
            _checkList.Children.Add(new Border { BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 8), Child = new DockPanel { Children = { icon, right, text } } });
        }
    }

    // ---- コメント・編集・クローズ

    private void OpenComment(bool open, bool focus = false)
    {
        (_commentBar.IsVisible, _commentOpen.IsVisible) = (!open, open);
        var draft = _comment.Text.Trim();
        _commentBarText.Text = draft.Length > 0 ? L("書きかけのコメント: ") + draft.ReplaceLineEndings(" ") : L("コメントを書く…");
        if (focus) Dispatcher.UIThread.Post(() => _comment.Editor.Focus());
    }

    /// <summary>GitHub に書き込む操作を実行する。失敗したら理由を出して false。</summary>
    private async Task<bool> SendAsync(string what, Func<GitHubClient, Task> send)
    {
        if (_svc == null) return false;
        try
        {
            await send(await _svc.GetClientAsync());
            return true;
        }
        catch (GitHubException ex)
        {
            _view.ReportGitHubError(what, ex);
            return false;
        }
    }

    private async Task PostCommentAsync()
    {
        var (box, body) = (_comment, _comment.Text.Trim());
        if (_current is not { } item || body.Length == 0 || !_send.IsEnabled) return;
        _send.IsEnabled = false;
        bool ok = await SendAsync(L("コメント"), c => c.AddCommentAsync(item.Number, body));
        _send.IsEnabled = true;
        if (!ok) return;
        box.Text = "";
        _drafts.Remove(DraftKey(item));
        if (box == _comment) { box.ShowPreview(false); OpenComment(false); }
        _view.Notify(L($"✓ {item.NumberText} にコメントしました"));
        if (IsShown(item)) await ReloadAsync();
    }

    private async Task EditCommentAsync(GhComment comment)
    {
        var d = new Dialog(L("コメントを編集"), L("保存"), 720);
        var box = d.AddMarkdown(_svc!.Repo, comment.Body ?? "", 260);
        if (await d.ShowAsync(Window) && await SendAsync(L("コメントの編集"), c => c.EditCommentAsync(comment.Id, box.Text))) await ReloadAsync();
    }

    private async Task EditAsync()
    {
        if (_current is not { } item) return;
        var d = new Dialog(Terms.T((item.IsPull ? L("プルリクエスト") : "Issue") + L($" {item.NumberText} を編集")), L("保存"), 760);
        var title = d.AddTextBox(L("タイトル"), item.Title, null, s => string.IsNullOrWhiteSpace(s) ? L("タイトルを入力してください。") : null);
        d.AddLabel(L("説明"));
        var body = d.AddMarkdown(_svc!.Repo, item.Body ?? "", 300, document: true);
        var labels = d.AddTextBox(L("ラベル (カンマ区切り)"), string.Join(", ", item.Labels.Select(l => l.Name)), L("例: bug, enhancement"));
        if (!await d.ShowAsync(Window)) return;
        var names = (labels.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        bool changed = !names.SequenceEqual(item.Labels.Select(l => l.Name));
        if (!await SendAsync(L("編集"), c => c.UpdateAsync(item, title.Text!.Trim(), body.Text, labels: changed ? names : null))) return;
        _view.Notify(L($"✓ {item.NumberText} を更新しました"));
        await RefreshAsync();
    }

    private async Task CloseOrReopenAsync()
    {
        if (_current is not { } item) return;
        bool close = item.State == "open";
        var what = item.IsPull ? L("プルリクエスト") : "Issue";
        if (close && !await Dialog.ConfirmAsync(Window, L("クローズする"),
                L($"{what} {item.NumberText} 「{item.Title}」をクローズします。") + (item.IsPull ? L("\nマージはされません (あとで再オープンできます)。") : ""), L("クローズする"))) return;
        if (!await SendAsync(close ? L("クローズ") : L("再オープン"), c => c.UpdateAsync(item, state: close ? "closed" : "open"))) return;
        _view.Notify(close ? L($"✓ {item.NumberText} をクローズしました") : L($"✓ {item.NumberText} を再オープンしました"));
        await RefreshAsync();
        _view.ReloadPullBadges();
    }

    /// <summary>作ったばかりのものを、一覧で選んで開く。</summary>
    public async Task ShowCreatedAsync(GhItem created)
    {
        var f = FilterOf(created.IsPull);
        (f.State, f.Mine) = ("open", "");
        ApplyFilter(created.IsPull);
        _query = "";
        _search.Text = "";
        await ShowKindAsync(created.IsPull, reload: true);
        await LoadDetailAsync(created.Number, created.IsPull);
    }

    /// <summary>番号を指定して開く (ブランチのバッジ・通知から)。</summary>
    public async Task OpenNumberAsync(int number, bool pull)
    {
        await ShowKindAsync(pull);
        await LoadDetailAsync(number, pull);
    }
}
