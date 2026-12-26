using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.Git;
using Edamichi.GitHub;
using Edamichi.Linux.Views;
using Edamichi.Views;

namespace Edamichi.Linux;

/// <summary>
/// 通知センター (タブバーのベル)。ログインしているすべての GitHub のアカウントについて、PR / Issue への返信・メンション・レビュー依頼などを集める。
/// 未読の数をベルに出し、開くと GitHub 側でも既読になる。そのリポジトリを開いていればそのタブで、なければブラウザで開く。
/// </summary>
public sealed partial class MainWindow
{
    private readonly NotificationStore _notifications = new();
    private readonly Dictionary<string, GitHubNotificationClient> _notifyClients = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _notifyTimer = new() { Interval = TimeSpan.FromSeconds(90) };
    private Flyout? _notifyFlyout;
    private string _notifyFilter = "all";
    private bool _unreadOnly, _notifyBusy;

    private static bool NotificationsEnabled => Settings.GitHubNotifications && (!AppEnv.TestMode || AppEnv.GitHubApiOverride != null);
    internal static Control? LastNotifications { get; private set; }   // テスト用: 最後に出した通知の一覧

    /// <summary>起動したとき・設定を変えたとき: 通知の取得を始める (または止める)。</summary>
    internal async Task StartNotificationsAsync()
    {
        _notifyTimer.Stop();
        UpdateBell();
        if (!NotificationsEnabled) return;
        if (!AppEnv.TestMode) _notifyTimer.Start();   // テストでは定期的な取得はしない
        await RefreshNotificationsAsync();
    }

    /// <summary>確認するアカウント (使えるもの) のクライアント。トークンは gh から取得し、メモリにだけ置く。</summary>
    private async Task<List<GitHubNotificationClient>> NotificationClientsAsync()
    {
        var list = new List<GitHubNotificationClient>();
        foreach (var a in _accounts.Where(a => a.Ok))
        {
            var key = $"{a.Host}/{a.User}";
            if (!_notifyClients.TryGetValue(key, out var c))
            {
                if (AppEnv.GitHubApiOverride is { } api) c = new GitHubNotificationClient(a.Host, a.User, "test-" + a.User, api);
                else
                {
                    var r = await GhCli.RunAsync(HomeDir, new[] { "auth", "token", "--hostname", a.Host, "--user", a.User });
                    if (!r.Ok || r.Stdout.Trim() is not { Length: > 0 } token) continue;
                    c = new GitHubNotificationClient(a.Host, a.User, token);
                }
                _notifyClients[key] = c;
            }
            list.Add(c);
        }
        // ログアウトしたアカウントのトークンは捨てる
        foreach (var k in _notifyClients.Where(kv => !list.Contains(kv.Value)).Select(kv => kv.Key).ToList()) _notifyClients.Remove(k);
        return list;
    }

    internal async Task RefreshNotificationsAsync()
    {
        if (!NotificationsEnabled || _notifyBusy) return;
        _notifyBusy = true;
        try
        {
            await _accountsTask;
            var fresh = await _notifications.RefreshAsync(await NotificationClientsAsync());
            _notifyTimer.Interval = TimeSpan.FromSeconds(Math.Max(60, _notifications.PollSeconds));
            UpdateBell();
            RenderNotifications();
            if (fresh.Count == 0 || _active?.View is not { } v) return;   // 「新しいタブ」ではベルの数だけ
            var n = fresh[0];
            var what = n.Reason is "mention" or "team_mention" ? L("でメンションされました")
                : n.Reason == "review_requested" ? L("でレビューを依頼されました")
                : n.LatestAuthor != null ? L($"に {n.LatestAuthor} さんが返信しました") : L("に新しい動きがあります");
            v.Notify(L($"🔔 {n.Repository.FullName} {n.NumberText} 「{Cut(n.Subject.Title, 40)}」{what}") + (fresh.Count > 1 ? L($" (ほか {fresh.Count - 1} 件)") : "") + L(" — タイトルバーのベルから確認できます"));
        }
        finally { _notifyBusy = false; }
    }

    private void UpdateBell()
    {
        int unread = _notifications.UnreadCount;
        var bell = _tabBar.BellButton;
        bell.IsVisible = Settings.GitHubNotifications;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Icons.Create("bell", 14, unread > 0 ? Palette.Text : Palette.TextDim) } };
        if (unread > 0)
            row.Children.Add(new Border
            {
                Background = Palette.GhClosed, CornerRadius = new CornerRadius(7), Padding = new Thickness(5, 0), Height = 14, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = unread > 99 ? "99+" : unread.ToString(CultureInfo.InvariantCulture), FontSize = 9.5, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
            });
        bell.Content = row;
        ToolTip.SetTip(bell, !_notifications.HasLoaded ? L("通知 (GitHub)")
            : unread > 0 ? L($"通知: 未読 {unread} 件 (自分が作成・コメントした PR / Issue への返信、メンション、レビュー依頼)") : L("通知: 未読はありません"));
    }

    private async Task ShowNotificationsAsync()
    {
        _notifyFlyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight, Content = new Border { Width = 430 } };
        _notifyFlyout.Closed += (_, _) => _notifyFlyout = null;
        RenderNotifications();
        _notifyFlyout.ShowAt(_tabBar.BellButton);
        await RefreshNotificationsAsync();
        await _notifications.LoadLatestCommentsAsync();
        RenderNotifications();
    }

    private void RenderNotifications()
    {
        if (_notifyFlyout?.Content is Border host) LastNotifications = host.Child = NotificationList();
    }

    private Control NotificationList()
    {
        // ---- 見出し
        var refresh = Palette.LinkButton("", async () =>
        {
            await RefreshNotificationsAsync();
            await _notifications.LoadLatestCommentsAsync();
            RenderNotifications();
        }, L("今すぐ確認"));
        refresh.Content = Icons.Create("refresh", 12, Palette.TextDim);
        var markAll = Palette.LinkButton(L("すべて既読にする"), async () => await RunNotificationAsync(_notifications.MarkAllReadAsync), L("確認しているアカウントの通知をすべて既読にします (GitHub 側も既読になります)"));
        markAll.IsEnabled = _notifications.UnreadCount > 0;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Children = { markAll, refresh } };
        DockPanel.SetDock(buttons, Dock.Right);
        var title = new StackPanel
        {
            Children =
            {
                Palette.Label(L("通知"), 15, Palette.Text, FontWeight.SemiBold),
                new TextBlock { Text = L("自分が作成・コメントした PR / Issue への返信、メンション、レビュー依頼"), FontSize = 11, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap },
            },
        };

        // ---- 絞り込み
        var filters = new WrapPanel { Margin = new Thickness(0, 8) };
        foreach (var (key, label) in new[] { ("all", L("すべて")), ("mention", L("メンション")), ("author", L("作成した")), ("comment", L("コメントした")), ("review", L("レビュー依頼")) })
        {
            int count = key == "all" ? 0 : _notifications.Items.Count(n => n.Unread && GhNotification.MatchesFilter(n, key));
            var b = IntegrateDialog.SegButton(count > 0 ? $"{label} {count}" : label, null);
            b.Padding = new Thickness(8, 2);
            b.IsChecked = _notifyFilter == key;
            b.Click += (_, _) => { _notifyFilter = key; RenderNotifications(); };
            filters.Children.Add(b);
        }
        var unreadOnly = new CheckBox { Content = new TextBlock { Text = L("未読だけ"), FontSize = 11.5 }, IsChecked = _unreadOnly, MinHeight = 0, Margin = new Thickness(8, 0, 0, 0) };
        unreadOnly.Click += (_, _) => { _unreadOnly = unreadOnly.IsChecked == true; RenderNotifications(); };
        filters.Children.Add(unreadOnly);

        // ---- 一覧 (未読 → 既読)
        var list = new StackPanel();
        var items = _notifications.Items.Where(n => GhNotification.MatchesFilter(n, _notifyFilter) && (!_unreadOnly || n.Unread)).ToList();
        foreach (var (unread, group) in new[] { (true, items.Where(n => n.Unread).ToList()), (false, items.Where(n => !n.Unread).ToList()) })
        {
            if (group.Count == 0) continue;
            list.Children.Add(new TextBlock { Text = unread ? L($"未読 {group.Count}") : L("既読"), FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Palette.TextDim, Margin = new Thickness(0, 8, 0, 2) });
            foreach (var n in group) list.Children.Add(NotificationRow(n));
        }
        if (items.Count == 0)
            list.Children.Add(new TextBlock
            {
                Text = !_accounts.Any(a => a.Ok) ? L("GitHub にログインしていません。タイトルバーのアカウントのアイコンからログインすると、通知を確認できます。")
                    : !_notifications.HasLoaded ? L("確認しています…")
                    : _notifyFilter != "all" || _unreadOnly ? L("条件に合う通知はありません。")
                    : L("通知はありません。自分が作成・コメントした PR / Issue に返信があったときや、メンションされたときにここに出ます。"),
                Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 18, 4, 22),
            });

        // ---- 下: エラー・最終確認・GitHub で開く
        var user = _accounts.FirstOrDefault(a => a.Ok);
        var all = Palette.LinkButton(L("GitHub で通知をすべて見る"), async () => await OpenUrlAsync($"https://{user?.Host ?? "github.com"}/notifications"));
        DockPanel.SetDock(all, Dock.Right);
        var root = new StackPanel { Children = { new DockPanel { Children = { buttons, title } }, filters, new ScrollViewer { MaxHeight = 440, Content = list } } };
        foreach (var err in _notifications.Errors) root.Children.Add(new TextBlock { Text = "⚠ " + err, FontSize = 11, Foreground = Palette.StDeleted, TextWrapping = TextWrapping.Wrap });
        root.Children.Add(new Border
        {
            BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(0, 6, 0, 0),
            Child = new DockPanel
            {
                Children =
                {
                    all,
                    Palette.Label(_notifications.LastChecked is { } at ? L($"{RelativeTime.Format(at)}に確認 ・ {(_notifications.AccountCount > 1 ? L($"{_notifications.AccountCount} アカウント") : user?.User ?? "")}") : L("確認中…"), 11, Palette.TextDim),
                },
            },
        });
        return root;
    }

    /// <summary>通知 1 件の行。押すと開く (既読になる)。</summary>
    private Border NotificationRow(GhNotification n)
    {
        var open = TabFor(n);
        var icon = new Border { Width = 24, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 4, 0), Child = Icons.Create(n.IsPull ? "pr" : "issue", 13, n.Unread ? Palette.GhOpenFg : Palette.TextDim) };
        var right = new StackPanel { Margin = new Thickness(8, 0, 0, 0), Children = { Palette.Label(RelativeTime.Format(n.UpdatedAt.ToLocalTime()), 11, Palette.TextDim) } };
        if (n.Unread)
        {
            var mark = Palette.LinkButton("", async () => await RunNotificationAsync(() => _notifications.MarkReadAsync(n)), L("既読にする (開かずに)"));
            mark.Content = Icons.Create("check", 11, Palette.TextDim, 1.6);
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(mark);
        }
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        var body = new StackPanel
        {
            Children =
            {
                Palette.Label($"{n.Repository.FullName} {n.NumberText}", 11, Palette.TextDim),
                Palette.Label(n.Subject.Title, 13, n.Unread ? Palette.Text : Palette.TextDim, n.Unread ? FontWeight.SemiBold : FontWeight.Normal),
            },
        };
        if (n.LatestAuthor != null && !string.IsNullOrWhiteSpace(n.LatestBody))
        {
            var latest = new TextBlock { FontSize = 11.5, Foreground = Palette.TextDim, TextTrimming = TextTrimming.CharacterEllipsis };
            latest.Inlines!.Add(new Run(n.LatestAuthor + ": ") { FontWeight = FontWeight.SemiBold });
            latest.Inlines.Add(new Run(Cut(string.Join(" ", n.LatestBody!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)), 120)));
            body.Children.Add(latest);
        }
        Border Chip(string text, bool strong) => new()
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(0, 0, 6, 0), Background = strong ? Palette.Accent : Palette.Bg3,
            Child = new TextBlock { Text = text, FontSize = 10.5, Foreground = strong ? Brushes.White : Palette.Text },
        };
        var tags = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Children = { Chip(n.ReasonText, n.Reason is "mention" or "team_mention" or "review_requested") } };
        if (_notifications.AccountCount > 1) tags.Children.Add(Chip("@" + n.Account, false));
        tags.Children.Add(Palette.Label(open != null ? L($"Edamichi で開く ({open.Name})") : L("ブラウザで開く"), 10.5, Palette.TextDim));
        body.Children.Add(tags);
        var row = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 7), Cursor = new Cursor(StandardCursorType.Hand), Tag = n, Child = new DockPanel { Children = { icon, right, body } } };
        row.PointerEntered += (_, _) => row.Background = Palette.Bg3;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.PointerReleased += async (_, e) => { if (!e.Handled && e.InitialPressMouseButton == MouseButton.Left) await OpenNotificationAsync(n); };
        return row;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private async Task RunNotificationAsync(Func<Task> action)
    {
        try { await action(); }
        catch (GitHubException ex) { _active?.View?.Notify("⚠ " + ex.Message); }
        UpdateBell();
        RenderNotifications();
    }

    /// <summary>通知の PR / Issue を開いているタブ (同じホスト・同じリポジトリ)。</summary>
    private RepoTab? TabFor(GhNotification n) => n.Number == null ? null
        : _tabs.FirstOrDefault(t => t.View?.GitHubRepo is { } r && SameHost(r.Host, n.Host) && string.Equals(r.FullName, n.Repository.FullName, StringComparison.OrdinalIgnoreCase));

    /// <summary>通知を開く: 既読にして、開いているリポジトリならその PR / Issue の画面へ、なければブラウザで。</summary>
    internal async Task OpenNotificationAsync(GhNotification n)
    {
        _notifyFlyout?.Hide();
        _ = RunNotificationAsync(() => _notifications.MarkReadAsync(n));
        if (TabFor(n) is { View: { } v } tab && n.Number is { } number)
        {
            if (tab != _active) Activate(tab);
            await v.EnsureInitializedAsync();
            await v.OpenGitHubItemAsync(number, n.IsPull);
        }
        else await OpenUrlAsync(n.HtmlUrl);
    }
}
