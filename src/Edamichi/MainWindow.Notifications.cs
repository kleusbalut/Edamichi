using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Edamichi.Git;
using Edamichi.GitHub;
using Edamichi.Views;

namespace Edamichi;

/// <summary>
/// 通知センター (タイトルバーのベル)。ログインしているすべての GitHub のアカウントについて、
/// 自分が作成した・コメントした PR / Issue への返信、メンション、レビュー依頼などを GitHub の通知 (Notifications API) から集める。
/// 未読の数をベルのバッジに出し、新しく届いたものはリポジトリの画面の上部にも知らせる (Windows の通知は出さない)。
/// 開くと GitHub 側でも既読になる。そのリポジトリを Edamichi で開いていれば Edamichi の PR / Issue の画面で、なければブラウザで開く。
/// </summary>
public partial class MainWindow
{
    private readonly NotificationStore _notif = new();
    private readonly Dictionary<string, GitHubNotificationClient> _notifClients = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherTimer? _notifTimer;
    private Popup? _notifPopup;
    private string _notifFilter = "all";
    private bool _notifUnreadOnly;
    private bool _notifBusy;

    private bool NotificationsEnabled => _settings.GitHubNotifications && (!App.TestMode || App.GitHubApiOverride != null);

    /// <summary>起動時・アカウントが変わったとき: 通知の取得を始める (または止める)。</summary>
    private async Task StartNotificationsAsync()
    {
        if (!NotificationsEnabled)
        {
            _notifTimer?.Stop();
            UpdateNotifButton();
            return;
        }
        if (_notifTimer == null)
        {
            _notifTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
            _notifTimer.Tick += async (_, _) => await RefreshNotificationsAsync();
            ActivationSettled += async () =>
            {
                // Edamichi に戻ってきたとき、少し時間が経っていれば確認する
                if (NotificationsEnabled && _notif.LastChecked is { } t && DateTimeOffset.Now - t > TimeSpan.FromSeconds(60))
                    await RefreshNotificationsAsync();
            };
        }
        if (!App.TestMode) _notifTimer.Start();   // テストでは定期的な取得はしない (撮影・テストの結果がぶれないように)
        await RefreshNotificationsAsync();
    }

    /// <summary>確認するアカウント (ログインしていて使えるもの) のクライアント。トークンは gh から取得し、メモリにだけ置く。</summary>
    private async Task<List<GitHubNotificationClient>> NotificationClientsAsync()
    {
        var list = new List<GitHubNotificationClient>();
        foreach (var a in _ghAccounts.Where(a => a.Ok))
        {
            var key = $"{a.Host}/{a.User}";
            if (!_notifClients.TryGetValue(key, out var c))
            {
                if (App.GitHubApiOverride is { } api) c = new GitHubNotificationClient(a.Host, a.User, "test-" + a.User, api);
                else
                {
                    var r = await GhCli.RunAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        new[] { "auth", "token", "--hostname", a.Host, "--user", a.User });
                    var token = r.Ok ? r.Stdout.Trim() : "";
                    if (token.Length == 0) continue;
                    c = new GitHubNotificationClient(a.Host, a.User, token);
                }
                _notifClients[key] = c;
            }
            list.Add(c);
        }
        // ログアウトしたアカウントのトークンは捨てる
        foreach (var k in _notifClients.Keys.Where(k => !list.Any(c => $"{c.Host}/{c.User}".Equals(k, StringComparison.OrdinalIgnoreCase))).ToList())
            _notifClients.Remove(k);
        return list;
    }

    /// <summary>通知を取得してバッジを更新する。新着があればリポジトリの画面に知らせる。</summary>
    public async Task RefreshNotificationsAsync()
    {
        if (!NotificationsEnabled || _notifBusy) return;
        _notifBusy = true;
        try
        {
            if (_accountsTask is { IsCompleted: false }) await _accountsTask;
            var fresh = await _notif.RefreshAsync(await NotificationClientsAsync());
            if (_notifTimer != null) _notifTimer.Interval = TimeSpan.FromSeconds(Math.Max(60, _notif.PollSeconds));
            UpdateNotifButton();
            if (_notifPopup?.IsOpen == true) RenderNotifPanel();
            if (fresh.Count > 0) AnnounceNotifications(fresh);
        }
        finally { _notifBusy = false; }
    }

    private void AnnounceNotifications(List<GhNotification> fresh)
    {
        var v = _active?.View;
        if (v == null) return;   // スタートページではベルのバッジだけ
        var n = fresh[0];
        var what = n.Reason is "mention" or "team_mention" ? L("でメンションされました")
            : n.Reason == "review_requested" ? L("でレビューを依頼されました")
            : n.LatestAuthor != null ? L($"に {n.LatestAuthor} さんが返信しました") : L("に新しい動きがあります");
        v.Notify(L($"🔔 {n.Repository.FullName} {n.NumberText} 「{Trim(n.Subject.Title, 40)}」{what}")
                 + (fresh.Count > 1 ? L($" (ほか {fresh.Count - 1} 件)") : "") + L(" — タイトルバーのベルから確認できます"));
    }

    private void UpdateNotifButton()
    {
        if (NotifButton == null) return;
        NotifButton.Visibility = _settings.GitHubNotifications ? Visibility.Visible : Visibility.Collapsed;
        int unread = _notif.UnreadCount;
        NotifBadge.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotifCount.Text = unread > 99 ? "99+" : unread.ToString(CultureInfo.InvariantCulture);
        NotifGlyph.Foreground = (Brush)FindResource(unread > 0 ? "Text" : "TextDim");
        NotifButton.ToolTip = !_notif.HasLoaded ? L("通知 (GitHub)")
            : unread > 0 ? L($"通知: 未読 {unread} 件 (自分が作成・コメントした PR / Issue への返信、メンション、レビュー依頼)")
            : L("通知: 未読はありません");
    }

    private async void OnNotifButton(object sender, RoutedEventArgs e)
    {
        if (_notifPopup?.IsOpen == true) { _notifPopup.IsOpen = false; return; }
        ShowNotifPanel();
        await RefreshNotificationsAsync();
        await LoadNotifCommentsAsync();
    }

    private void ShowNotifPanel()
    {
        _notifPopup ??= new Popup
        {
            PlacementTarget = NotifButton,
            Placement = PlacementMode.Bottom,
            HorizontalOffset = -380,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
        };
        _notifPopup.Closed -= OnNotifPopupClosed;
        _notifPopup.Closed += OnNotifPopupClosed;
        RenderNotifPanel();
        _webHider.Hide(_active?.View);   // WebView2 はポップアップより手前に描かれるので隠す
        _notifPopup.IsOpen = true;
    }

    private void OnNotifPopupClosed(object? sender, EventArgs e) => _webHider.RestoreAll();

    private async Task LoadNotifCommentsAsync()
    {
        await _notif.LoadLatestCommentsAsync();
        if (_notifPopup?.IsOpen == true) RenderNotifPanel();
    }

    private void RenderNotifPanel()
    {
        if (_notifPopup == null) return;
        var panel = BuildNotifPanel();
        panel.Margin = new Thickness(8, 2, 8, 10);   // 影の分
        _notifPopup.Child = panel;
    }

    /// <summary>通知センターの中身 (ポップアップ。テストではこれだけを描画して撮る)。</summary>
    private Border BuildNotifPanel()
    {
        var root = new DockPanel { Width = 470 };

        // ---- 見出し
        var head = new DockPanel { Margin = new Thickness(14, 12, 10, 4) };
        var refresh = IconButton("", L("今すぐ確認"), async () => { await RefreshNotificationsAsync(); await LoadNotifCommentsAsync(); });
        DockPanel.SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        var markAll = new Button
        {
            Style = (Style)FindResource("LinkButton"),
            Content = new TextBlock { Text = L("すべて既読にする"), FontSize = 11.5 },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            IsEnabled = _notif.UnreadCount > 0,
            ToolTip = L("確認しているアカウントの通知をすべて既読にします (GitHub 側も既読になります)"),
        };
        markAll.Click += async (_, _) => await RunNotifAsync(_notif.MarkAllReadAsync);
        DockPanel.SetDock(markAll, Dock.Right);
        head.Children.Add(markAll);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = L("通知"), FontSize = 15, FontWeight = FontWeights.SemiBold });
        titles.Children.Add(new TextBlock
        {
            Text = L("自分が作成・コメントした PR / Issue への返信、メンション、レビュー依頼"),
            FontSize = 11, Foreground = Dim, TextWrapping = TextWrapping.Wrap,
        });
        head.Children.Add(titles);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        // ---- 絞り込み
        var filters = new DockPanel { Margin = new Thickness(14, 6, 14, 8) };
        var unreadOnly = new CheckBox { Content = L("未読だけ"), IsChecked = _notifUnreadOnly, VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5 };
        unreadOnly.Click += (_, _) => { _notifUnreadOnly = unreadOnly.IsChecked == true; RenderNotifPanel(); };
        DockPanel.SetDock(unreadOnly, Dock.Right);
        filters.Children.Add(unreadOnly);
        var seg = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, label) in new[] { ("all", L("すべて")), ("mention", L("メンション")), ("author", L("作成した")), ("comment", L("コメントした")), ("review", L("レビュー依頼")) })
        {
            int count = _notif.Items.Count(n => n.Unread && GhNotification.MatchesFilter(n, key));
            var rb = new RadioButton
            {
                Style = (Style)FindResource("SegItem"),
                IsChecked = _notifFilter == key,
                GroupName = "notif-filter",
                Content = new TextBlock { Text = count > 0 && key != "all" ? $"{label} {count}" : label, FontSize = 11.5 },
            };
            var k = key;
            rb.Checked += (_, _) => { if (_notifFilter == k) return; _notifFilter = k; RenderNotifPanel(); };
            seg.Children.Add(rb);
        }
        filters.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(4), BorderBrush = Res("BorderBrush"), BorderThickness = new Thickness(1),
            Background = Res("Bg0"), Padding = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, Child = seg,
        });
        DockPanel.SetDock(filters, Dock.Top);
        root.Children.Add(filters);

        // ---- 下: エラー・最終確認・GitHub で開く
        var foot = new DockPanel { Margin = new Thickness(14, 6, 14, 10) };
        var all = new Button { Style = (Style)FindResource("LinkButton"), Content = new TextBlock { Text = L("GitHub で通知をすべて見る"), FontSize = 11.5 } };
        all.Click += (_, _) =>
        {
            var host = _ghAccounts.FirstOrDefault(a => a.Ok)?.Host ?? "github.com";
            GitHubView.OpenUrl($"https://{host}/notifications");
        };
        DockPanel.SetDock(all, Dock.Right);
        foot.Children.Add(all);
        foot.Children.Add(new TextBlock
        {
            Text = _notif.LastChecked is { } lc
                ? L($"{RelativeTime.Format(lc)}に確認 ・ {(_notif.AccountCount > 1 ? L($"{_notif.AccountCount} アカウント") : _ghAccounts.FirstOrDefault(a => a.Ok)?.User ?? "")}")
                : L("確認中…"),
            FontSize = 11, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center,
        });
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(foot);
        foreach (var err in _notif.Errors)
        {
            var e = new TextBlock { Text = "⚠ " + err, FontSize = 11, Foreground = Res("St.Deleted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 2, 14, 2) };
            DockPanel.SetDock(e, Dock.Bottom);
            root.Children.Add(e);
        }
        var sep = new Border { Height = 1, Background = Res("BorderBrush") };
        DockPanel.SetDock(sep, Dock.Bottom);
        root.Children.Add(sep);

        // ---- 一覧 (未読 → 既読)
        var list = new StackPanel();
        var items = _notif.Items.Where(n => GhNotification.MatchesFilter(n, _notifFilter) && (!_notifUnreadOnly || n.Unread)).ToList();
        bool multi = _notif.AccountCount > 1;
        var unread = items.Where(n => n.Unread).ToList();
        var read = items.Where(n => !n.Unread).ToList();
        if (unread.Count > 0)
        {
            list.Children.Add(SectionLabel(L($"未読 {unread.Count}")));
            foreach (var n in unread) list.Children.Add(NotifRow(n, multi));
        }
        if (read.Count > 0)
        {
            list.Children.Add(SectionLabel(L("既読")));
            foreach (var n in read) list.Children.Add(NotifRow(n, multi));
        }
        if (items.Count == 0)
        {
            var msg = !_ghAccounts.Any(a => a.Ok) ? L("GitHub にログインしていません。タイトルバーのアカウントのアイコンからログインすると、通知を確認できます。")
                : !_notif.HasLoaded ? L("確認しています…")
                : _notifFilter != "all" || _notifUnreadOnly ? L("条件に合う通知はありません。")
                : L("通知はありません。自分が作成・コメントした PR / Issue に返信があったときや、メンションされたときにここに出ます。");
            list.Children.Add(new TextBlock { Text = msg, Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 18, 16, 22) });
        }
        var top = new Border { Height = 1, Background = Res("BorderBrush") };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new ScrollViewer { Content = list, MaxHeight = 470, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        return new Border
        {
            Background = Res("Bg1"),
            BorderBrush = Res("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = root,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black },
        };
    }

    private Brush Dim => Res("TextDim");
    private Brush Res(string key) => (Brush)FindResource(key);

    private TextBlock SectionLabel(string text) => new()
    {
        Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Dim, Margin = new Thickness(14, 8, 14, 2),
    };

    private Button IconButton(string glyph, string tip, Func<Task> run)
    {
        var b = new Button
        {
            Style = (Style)FindResource("LinkButton"),
            ToolTip = tip,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, Foreground = Dim, Margin = new Thickness(4) },
        };
        b.Click += async (_, _) => await run();
        return b;
    }

    /// <summary>通知 1 件の行。クリックで開く (既読になる)。</summary>
    private FrameworkElement NotifRow(GhNotification n, bool showAccount)
    {
        var open = OpenTabFor(n);
        var g = new Grid { Margin = new Thickness(0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 未読の点
        var dot = new Border
        {
            Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Res("Accent"),
            VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 7, 2, 0),
            Visibility = n.Unread ? Visibility.Visible : Visibility.Hidden,
        };
        g.Children.Add(dot);

        // 種類 (PR / Issue)
        var icon = n.IsPull
            ? (FrameworkElement)new System.Windows.Shapes.Path
            {
                Data = (Geometry)FindResource("Icon.Merge"), Stroke = Res(n.Unread ? "St.Added" : "TextDim"), StrokeThickness = 1.6,
                Width = 13, Height = 13, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0),
            }
            : IssueIcon(Res(n.Unread ? "St.Added" : "TextDim"));
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(icon, 1);
        g.Children.Add(icon);

        var body = new StackPanel { Margin = new Thickness(4, 0, 8, 0) };
        body.Children.Add(new TextBlock
        {
            Text = $"{n.Repository.FullName} {n.NumberText}", FontSize = 11, Foreground = Dim, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(new TextBlock
        {
            Text = n.Subject.Title, FontWeight = n.Unread ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Res(n.Unread ? "Text" : "TextDim"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0),
        });
        if (n.LatestAuthor != null && !string.IsNullOrWhiteSpace(n.LatestBody))
        {
            var latest = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), Foreground = Dim };
            latest.Inlines.Add(new System.Windows.Documents.Run(n.LatestAuthor + ": ") { FontWeight = FontWeights.SemiBold });
            latest.Inlines.Add(new System.Windows.Documents.Run(OneLine(n.LatestBody!)));
            body.Children.Add(latest);
        }
        var tags = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        bool strong = n.Reason is "mention" or "team_mention" or "review_requested";
        tags.Children.Add(Chip(n.ReasonText, strong));
        if (showAccount) tags.Children.Add(Chip("@" + n.Account, false));
        tags.Children.Add(new TextBlock
        {
            Text = open != null ? L($"Edamichi で開く ({open.Name})") : L("ブラウザで開く"),
            FontSize = 10.5, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0),
        });
        body.Children.Add(tags);
        Grid.SetColumn(body, 2);
        g.Children.Add(body);

        // 右: 時刻と「既読にする」
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(new TextBlock { Text = RelativeTime.Format(n.UpdatedAt.ToLocalTime()), FontSize = 11, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Right });
        if (n.Unread)
        {
            var mark = IconButton("", L("既読にする (開かずに)"), () => RunNotifAsync(() => _notif.MarkReadAsync(n)));
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            mark.Margin = new Thickness(0, 4, -4, 0);
            right.Children.Add(mark);
        }
        Grid.SetColumn(right, 3);
        g.Children.Add(right);

        var row = new Border
        {
            Child = g, Padding = new Thickness(4, 8, 12, 8), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            ToolTip = L($"{n.Subject.Title}\n{n.Repository.FullName} {n.NumberText} ・ {n.ReasonText} ・ {n.Account}\nクリックで{(open != null ? L($"Edamichi の {open.Name} で") : L("ブラウザで"))}開きます (既読になります)"),
        };
        row.MouseEnter += (_, _) => row.Background = Res("Hover");
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return;   // 「既読にする」ボタン
            await OpenNotificationAsync(n);
        };
        return row;
    }

    /// <summary>Issue の印 (GitHub と同じ、点の入った円)。</summary>
    private static FrameworkElement IssueIcon(Brush brush)
    {
        var g = new Grid { Width = 13, Height = 13, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
        g.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = brush, StrokeThickness = 1.5 });
        g.Children.Add(new System.Windows.Shapes.Ellipse { Fill = brush, Width = 3.5, Height = 3.5 });
        return g;
    }

    private Border Chip(string text, bool strong) => new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(7, 0, 7, 1),
        Margin = new Thickness(0, 0, 6, 0),
        Background = strong ? Res("Accent") : Res("Bg3"),
        Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = strong ? Brushes.White : Res("Text") },
    };

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        // Run などの TextElement は Visual ではなく VisualTreeHelper.GetParent が例外を投げるので、論理ツリーをたどる
        for (var p = d; p != null; p = (p is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(p) : null) ?? LogicalTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    private static string OneLine(string s)
    {
        var t = string.Join(" ", s.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return Trim(t, 120);
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private async Task RunNotifAsync(Func<Task> action)
    {
        try { await action(); }
        catch (GitHubException ex) { _active?.View?.Notify("⚠ " + ex.Message); }
        UpdateNotifButton();
        if (_notifPopup?.IsOpen == true) RenderNotifPanel();
    }

    /// <summary>通知の PR / Issue を開いているタブ (同じホスト・同じリポジトリ)。</summary>
    private RepoTab? OpenTabFor(GhNotification n) =>
        n.Number == null ? null :
        _tabs.FirstOrDefault(t => t.View?.GitHubRepo is { } r
                                  && string.Equals(r.Host, n.Host, StringComparison.OrdinalIgnoreCase)
                                  && string.Equals(r.FullName, n.Repository.FullName, StringComparison.OrdinalIgnoreCase));

    /// <summary>通知を開く: 既読にして、Edamichi で開いているリポジトリならその PR / Issue の画面へ、なければブラウザで。</summary>
    public async Task OpenNotificationAsync(GhNotification n)
    {
        if (_notifPopup != null) _notifPopup.IsOpen = false;
        _ = RunNotifAsync(() => _notif.MarkReadAsync(n));
        if (OpenTabFor(n) is { View: { } v } tab && n.Number is { } num)
        {
            ActivateExisting(tab);
            await v.EnsureInitializedAsync();
            await v.OpenGitHubItemAsync(num, n.IsPull);
        }
        else GitHubView.OpenUrl(n.HtmlUrl);
    }

    /// <summary>設定の「GitHub の通知を確認する」を反映する。</summary>
    private async Task ApplyNotificationSettingAsync()
    {
        UpdateNotifButton();
        await StartNotificationsAsync();
    }

    // ---- テスト用
    /// <summary>通知センターを開いた状態を描画する (ポップアップは画面の画像に入らないので、中身だけを描画する)。</summary>
    private async Task<Border> BuildNotifPanelForTestAsync(string? filter)
    {
        await StartNotificationsAsync();
        await _notif.LoadLatestCommentsAsync();
        if (filter != null) _notifFilter = filter;
        var p = BuildNotifPanel();
        p.Effect = null;
        p.Background = Res("Bg1");
        return p;
    }

    /// <summary>テスト用: 通知を 1 件開く (既読になること・Edamichi のタブで開くことの確認)。</summary>
    private async Task OpenFirstNotificationForTestAsync()
    {
        await StartNotificationsAsync();
        if (_notif.Items.FirstOrDefault(n => n.Unread && OpenTabFor(n) != null) is { } n) await OpenNotificationAsync(n);
    }
}
