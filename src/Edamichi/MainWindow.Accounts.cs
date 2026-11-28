using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;
using Edamichi.Views;

namespace Edamichi;

/// <summary>
/// タイトルバーのアカウントのアイコン (設定の左)。開いているリポジトリで使う GitHub のアカウントを表示し、
/// クリックでそのリポジトリ用のアカウントの選択・ブラウザでのログイン・管理を開く。
/// 使うアカウント: リポジトリ用のアカウント → なければ「既定のアカウント」(ホストごとに 1 つ。Edamichi の設定)。
/// 既定は常にどれか 1 つに決まっている (未設定なら gh で使用中のアカウントを既定にしておく)。
/// </summary>
public partial class MainWindow
{
    private List<GhAccount> _ghAccounts = new();
    private Task? _accountsTask;

    /// <summary>gh のアカウントを読み直す (トークンの確認があるので裏で)。</summary>
    private Task LoadAccountsAsync() => _accountsTask = LoadAccountsCoreAsync();

    private async Task LoadAccountsCoreAsync()
    {
        var dir = _active?.View?.Repo.Root ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var (list, error) = await GhAuth.StatusAsync(dir);
        _ghAccounts = list;
        if (error == null || list.Count > 0) await NormalizeDefaultsAsync();
        UpdateAccountButton();
        await RefreshIdentitiesAsync();   // コミットの名前とメール (アカウントが分かってから決まる)
        if (_notif.HasLoaded) _ = RefreshNotificationsAsync();   // ログイン・ログアウトしたアカウントの通知を反映
    }

    /// <summary>
    /// ホストごとの既定のアカウントを必ず 1 つに決めておく: 未設定、またはログアウトして使えなくなったときは、
    /// gh で使用中のアカウント (なければ最初のアカウント) を既定にする。表示と実際の動きを一致させるため。
    /// </summary>
    private async Task NormalizeDefaultsAsync()
    {
        if (!_settings.NormalizeDefaultAccounts(_ghAccounts)) return;
        _settings.Save();
        // 未設定のときは gh の使用中のアカウントで動いていたので、同じアカウントなら読み直しは不要
        foreach (var t in _tabs.ToList())
            if (t.View != null) await t.View.ApplyDefaultAccountAsync(reload: false);
    }

    /// <summary>すべてのタブのコミットの名前とメール (git に渡す -c) と、コミット欄の「作成者」を更新する。</summary>
    private async Task RefreshIdentitiesAsync()
    {
        foreach (var t in _tabs.ToList())
            if (t.View != null) await t.View.UpdateGitCredentialArgsAsync();
    }

    /// <summary>ホストの既定のアカウント。</summary>
    private string? DefaultUser(string host) => _settings.DefaultAccountFor(host);

    /// <summary>開いているリポジトリ (なければ github.com) で使うアカウントと、それがリポジトリ用の設定か (false = 既定)。</summary>
    private (string Host, string? User, bool PerRepo) CurrentAccount()
    {
        var v = _active?.View;
        var host = v?.RepoAccountHost ?? "github.com";
        if (v?.RepoAccountUser is { } repoUser) return (host, repoUser, true);
        return (host, DefaultUser(host), false);
    }

    private void UpdateAccountButton()
    {
        if (AccountButton == null) return;
        var (host, user, perRepo) = CurrentAccount();
        AccountButton.Content = Avatar.Create(user, host, 22, perRepo ? (Brush)FindResource("Accent") : null);
        var repoName = _active?.View?.Repo.Name;
        var how = perRepo ? L($"{repoName} 用に設定したアカウント")
            : repoName != null ? L($"{repoName} 用には未設定 — 既定のアカウントを使用") : L("既定のアカウント");
        AccountButton.ToolTip = user == null
            ? L("GitHub にログインしていません — クリックでブラウザでログイン")
            : L($"GitHub ({host}): {user}\n{how}\nクリックで切り替え・追加");
    }

    private async void OnAccountButton(object sender, RoutedEventArgs e)
    {
        if (_accountsTask is { IsCompleted: false }) await _accountsTask;
        BuildAccountMenu().IsOpen = true;
        _ = LoadAccountsAsync();   // 開いたついでに最新にしておく (次に開いたとき用)
    }

    /// <summary>
    /// リポジトリを開いているときは「そのリポジトリで使うアカウント」を選ぶメニュー (選ぶとそのリポジトリ用の設定になる。全体の既定は変えない)。
    /// リポジトリを開いていないとき (スタートページ) だけ、Edamichi の既定のアカウントのメニュー。
    /// </summary>
    private ContextMenu BuildAccountMenu()
    {
        var v = _active?.View;
        if (v == null) return BuildDefaultMenu();

        var menu = NewMenu();
        var (host, current, perRepo) = CurrentAccount();
        var def = DefaultUser(host);
        menu.Items.Add(new MenuItem { Header = L($"{v.Repo.Name} で使う GitHub のアカウント") + (host != "github.com" ? $" ({host})" : ""), IsEnabled = false });
        // いまの状態: このリポジトリ用に決めてあるか、決めていないので既定を使っているか
        menu.Items.Add(new MenuItem
        {
            Header = new TextBlock
            {
                Text = perRepo ? L("このリポジトリ用に設定しています")
                    : current != null ? L($"このリポジトリ用には未設定 — 既定のアカウント ({current}) を使用中")
                    : L("このリポジトリ用には未設定"),
                FontSize = 11,
            },
            IsEnabled = false,
        });

        var accounts = _ghAccounts.Where(a => string.Equals(a.Host, host, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var a in accounts)
        {
            var mi = new MenuItem
            {
                Header = AccountRow(a, null, selected: a.User == current, note: perRepo && a.User == current ? L("このリポジトリ用") : null),
                ToolTip = L($"{v.Repo.Name} で使うアカウントを {a.User} にします (このリポジトリだけ。既定は変わりません)"),
            };
            var acc = a;
            mi.Click += async (_, _) => await SetRepoAccountAsync(v, acc.User);
            menu.Items.Add(mi);
        }
        if (accounts.Count == 0)
            menu.Items.Add(new MenuItem { Header = L($"{host} にログインしているアカウントはありません"), IsEnabled = false });

        if (perRepo)
        {
            // このリポジトリ用の設定をやめる (既定に戻す)
            var reset = new MenuItem
            {
                Header = L("このリポジトリ用の設定を解除") + (def != null ? L($" (既定の {def} を使う)") : ""),
                ToolTip = L("このリポジトリだけの設定をやめ、既定のアカウントを使います"),
            };
            reset.Click += async (_, _) => await SetRepoAccountAsync(v, null);
            menu.Items.Add(reset);
        }

        AddCommonItems(menu, host);
        return menu;
    }

    /// <summary>既定のアカウントのメニュー (リポジトリを開いていないとき)。</summary>
    private ContextMenu BuildDefaultMenu()
    {
        var menu = NewMenu();
        menu.Items.Add(new MenuItem { Header = L("既定の GitHub のアカウント"), IsEnabled = false });
        menu.Items.Add(new MenuItem
        {
            Header = new TextBlock { Text = L("リポジトリ用に決めていないリポジトリで使います (選ぶと既定が変わります)"), FontSize = 11 },
            IsEnabled = false,
        });
        var hosts = _ghAccounts.Select(a => a.Host).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var a in _ghAccounts)
        {
            var mi = new MenuItem { Header = AccountRow(a, hosts.Count > 1 ? a.Host : null, selected: a.User == DefaultUser(a.Host)) };
            var acc = a;
            mi.Click += async (_, _) => await SetDefaultAccountAsync(acc.Host, acc.User);
            menu.Items.Add(mi);
        }
        if (_ghAccounts.Count == 0)
            menu.Items.Add(new MenuItem { Header = L("ログインしているアカウントはありません"), IsEnabled = false });
        AddCommonItems(menu, "github.com");
        return menu;
    }

    private ContextMenu NewMenu() => new() { PlacementTarget = AccountButton, Placement = PlacementMode.Bottom, MinWidth = 320 };

    private void AddCommonItems(ContextMenu menu, string host)
    {
        menu.Items.Add(new Separator());
        var add = new MenuItem { Header = L("＋ アカウントを追加 (ブラウザでログイン)…") };
        add.Click += async (_, _) => await LoginInBrowserAsync(host);
        menu.Items.Add(add);
        var manage = new MenuItem { Header = L("アカウントの管理 (既定の変更・ログアウト)…") };
        manage.Click += async (_, _) => await ManageGitHubAccountsAsync();
        menu.Items.Add(manage);
    }

    /// <summary>選んでいる項目に ✓ を付ける (左に揃えた列)。</summary>
    private FrameworkElement WithCheck(FrameworkElement content, bool selected)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = selected ? char.ConvertFromUtf32(0xE73E) : "",
            FontFamily = (FontFamily)FindResource("IconFont"),
            FontSize = 12,
            Width = 22,
            Foreground = (Brush)FindResource("Accent"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(content);
        return row;
    }

    /// <param name="note">補足 (例: このリポジトリ用)。既定のアカウントには「既定」を付ける</param>
    private FrameworkElement AccountRow(GhAccount a, string? showHost, bool selected, string? note = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var av = Avatar.Create(a.User, a.Host, 22);
        av.Margin = new Thickness(0, 0, 10, 0);
        row.Children.Add(av);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = a.User, FontWeight = FontWeights.SemiBold });
        var sub = string.Join(L(" ・ "), new[]
        {
            showHost,
            note,
            a.User == DefaultUser(a.Host) ? L("既定") : null,
            a.Ok ? null : L("使えません (ログインし直してください)"),
        }.Where(s => s != null));
        if (sub.Length > 0)
            texts.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = (Brush)FindResource(a.Ok ? "TextDim" : "St.Deleted") });
        row.Children.Add(texts);
        return WithCheck(row, selected);
    }

    /// <summary>リポジトリで使うアカウントを決める (null = このリポジトリ用の設定を解除して既定を使う)。git の認証のユーザー名も合わせる。</summary>
    private async Task SetRepoAccountAsync(RepoView v, string? user)
    {
        var key = v.Repo.Root.ToLowerInvariant();
        if (user == null) _settings.RepoAccounts.Remove(key);
        else _settings.RepoAccounts[key] = $"{v.RepoAccountHost}/{user}";
        _settings.Save();
        await v.ApplyRepoAccountAsync();
        UpdateAccountButton();
    }

    /// <summary>既定のアカウントを決める。リポジトリ用の設定がないタブに反映する。</summary>
    public async Task SetDefaultAccountAsync(string host, string user)
    {
        _settings.SetDefaultAccount(host, user);
        _settings.Save();
        UpdateAccountButton();
        foreach (var t in _tabs.ToList())
            if (t.View != null) await t.View.ApplyDefaultAccountAsync();
        _active?.View?.Notify(L($"✓ 既定の GitHub のアカウントを {user} にしました ({host}。リポジトリ用に決めていないリポジトリで使います)"));
    }

    /// <summary>設定画面の「既定のアカウント」(ホストごとのコンボボックス)。戻り値は「保存」で反映する処理。</summary>
    private Action AddDefaultAccountCombos(PromptDialog d)
    {
        var groups = _ghAccounts.GroupBy(a => a.Host, StringComparer.OrdinalIgnoreCase).ToList();
        var applies = new List<Func<Task>>();
        if (groups.Count == 0) d.AddText(L("ログインしているアカウントはありません。下の「アカウントの管理」から追加してください。"), dim: true);
        foreach (var g in groups)
        {
            var host = g.Key;
            var users = g.Select(a => a.User).ToList();
            var combo = d.AddCombo(groups.Count > 1 ? L($"既定のアカウント ({host})") : L("既定のアカウント"), users, DefaultUser(host));
            combo.Margin = new Thickness(0, 0, 0, 6);
            applies.Add(async () =>
            {
                if (combo.SelectedItem is string chosen && chosen != DefaultUser(host)) await SetDefaultAccountAsync(host, chosen);
            });
        }
        d.AddText(L("リポジトリ用のアカウントを決めていないリポジトリと、クローンで使います (PR / Issue、gh でのリポジトリの作成、git の認証)。")
                  + L("リポジトリ用のアカウントは、そのリポジトリを開いてタイトルバーのアカウントのアイコンから選びます。"), dim: true);
        return () => { foreach (var a in applies) _ = a(); };
    }

    /// <summary>ブラウザでログインして、アカウントの一覧とアイコンを更新する (既定のアカウントは変えない)。</summary>
    public async Task<string?> LoginInBrowserAsync(string host)
    {
        // gh はログインしたアカウントを「使用中」にするが、Edamichi の既定はそのまま (先に既定を確定しておく)
        await NormalizeDefaultsAsync();
        var dir = _active?.View?.Repo.Root ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var user = await BrowserLoginDialog.ShowAsync(this, dir, host);
        await LoadAccountsAsync();
        foreach (var t in _tabs.ToList())
            if (t.View != null) await t.View.OnGitHubAccountChangedAsync();
        return user;
    }

    // ---- テスト用
    public async Task OpenAccountMenuForTestAsync()
    {
        await LoadAccountsAsync();
        BuildAccountMenu().IsOpen = true;
    }
}
