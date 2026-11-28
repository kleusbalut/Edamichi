using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;
using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>
/// コミットの作成者 (コミット欄の「作成者」) と、リポジトリのページをブラウザで開く (ツールバーの「ブラウザ」)。
/// コミットなどの名前とメールは、このリポジトリで使う GitHub のアカウント (リポジトリ用 → 既定) のもの。
/// アカウントが複数あれば、コミット欄で「このコミットだけ」別のアカウントにできる (リポジトリ用の設定・既定は変えない)。
/// </summary>
public partial class RepoView
{
    /// <summary>ホストにログインしている (使える) アカウント。MainWindow が設定する。</summary>
    public static Func<string, IReadOnlyList<string>>? AccountsForHost { get; set; }
    /// <summary>アカウントの名前とメールを変えたとき (すべてのタブに反映する)。MainWindow が設定する。</summary>
    public static Func<Task>? IdentitiesChanged { get; set; }

    /// <summary>このコミットだけ使うアカウント (null = このリポジトリで使うアカウント)。コミットしたら元に戻す。</summary>
    private string? _commitAccount;

    /// <summary>次のコミットの作成者のアカウント。</summary>
    public string? CommitAccountUser => _commitAccount ?? AccountUser;

    private IReadOnlyList<string> HostAccounts() => AccountsForHost?.Invoke(RepoAccountHost) ?? Array.Empty<string>();

    /// <summary>コミット欄の「作成者」を表示し直す。</summary>
    public async Task UpdateCommitAuthorAsync()
    {
        var host = RepoAccountHost;
        var accounts = HostAccounts();
        if (_commitAccount != null && !accounts.Contains(_commitAccount)) _commitAccount = null;
        // ほかのアカウントの名前とメールも先に決めておく (作成者のメニューに出すため。一度決めたら設定に保存される)
        if (accounts.Count > 1)
            foreach (var other in accounts.Where(a => AppSettings.IdentityFor(host, a) == null))
                await AccountIdentities.ResolveAsync(AppSettings, host, other);

        var user = CommitAccountUser;
        CommitIdentity? shown;
        string source;
        if (_commitAccount != null)
        {
            shown = await AccountIdentities.ResolveAsync(AppSettings, host, _commitAccount);
            source = AccountUser != null ? L($"次からはまた {AccountUser}") : L("このコミットだけ");
        }
        else if (IdentityFromAccount)
        {
            shown = AccountIdentity;
            source = RepoAccountUser != null ? L("このリポジトリ用のアカウント") : L("既定のアカウント");
        }
        else
        {
            // アカウントがない・決められない、またはこのリポジトリの git の設定で名前とメールを決めている
            shown = new CommitIdentity
            {
                Name = await Repo.EffectiveConfigAsync("user.name") ?? "",
                Email = await Repo.EffectiveConfigAsync("user.email") ?? "",
            };
            source = await GitRepo.LocalConfigAsync(Repo.Root, "user.email") != null ? L("このリポジトリの git の設定") : L("git の設定");
            if (AccountUser != null && AccountIdentity == null) source += L(" (アカウントの名前とメールが未設定)");
            user = AccountUser != null && await GitRepo.LocalConfigAsync(Repo.Root, "user.email") == null ? AccountUser : null;
        }

        CommitAuthorRow.Visibility = Visibility.Visible;
        var row = new DockPanel();
        if (user != null)
        {
            var av = Avatar.Create(user, host, 24, _commitAccount != null ? (Brush)FindResource("Accent") : null);
            av.Margin = new Thickness(0, 0, 8, 0);
            av.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(av, Dock.Left);
            row.Children.Add(av);
        }
        bool complete = shown is { IsComplete: true };
        // 1 行目: 名前・「このコミットだけ」・▾ / 2 行目: どの設定か (メールアドレスは表示しない)
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var line1 = new StackPanel { Orientation = Orientation.Horizontal };
        line1.Children.Add(new TextBlock
        {
            Text = complete ? shown!.Name : L("名前とメールが未設定"),
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource(complete ? "Text" : "St.Modified"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (_commitAccount != null)
            line1.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(6, 0, 0, 0),
                Background = (Brush)FindResource("Accent"), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = L($"このコミットだけ {_commitAccount}"), FontSize = 10.5, Foreground = Brushes.White },
            });
        line1.Children.Add(new TextBlock
        {
            Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 9,
            Foreground = (Brush)FindResource("TextDim"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 1, 0, 0),
        });
        texts.Children.Add(line1);
        texts.Children.Add(new TextBlock
        {
            Text = source,
            FontSize = 11, Foreground = (Brush)FindResource("TextDim"), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        row.Children.Add(texts);
        CommitAuthorButton.Content = row;
        CommitAuthorButton.ToolTip = (complete ? $"{shown!.Name}\n" : "") + $"{source}{(user != null ? $" ({user})" : "")}\n"
            + (accounts.Count > 1 ? L("クリックで、このコミットだけ別のアカウントにできます (リポジトリ用の設定・既定は変わりません)") : L("クリックで名前とメールを変更"));
    }

    private void OnCommitAuthorClick(object sender, RoutedEventArgs e) => BuildCommitAuthorMenu().IsOpen = true;

    /// <summary>作成者のメニュー: アカウントを選ぶ (このコミットだけ) / 名前とメールを変更。</summary>
    public ContextMenu BuildCommitAuthorMenu()
    {
        var host = RepoAccountHost;
        var menu = new ContextMenu { PlacementTarget = CommitAuthorButton, Placement = PlacementMode.Top, MinWidth = 340 };
        menu.Items.Add(new MenuItem { Header = L("このコミットの作成者 (GitHub のアカウント)"), IsEnabled = false });
        menu.Items.Add(new MenuItem
        {
            Header = new TextBlock { Text = L("ここで選んだアカウントは、このコミットだけに使います (リポジトリ用の設定・既定は変わりません)"), FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 },
            IsEnabled = false,
        });
        var accounts = HostAccounts();
        foreach (var u in accounts)
        {
            var id = AppSettings.IdentityFor(host, u);
            var item = new StackPanel { Orientation = Orientation.Horizontal };
            item.Children.Add(new TextBlock
            {
                Text = u == CommitAccountUser ? "" : "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, Width = 22,
                Foreground = (Brush)FindResource("Accent"), VerticalAlignment = VerticalAlignment.Center,
            });
            var av = Avatar.Create(u, host, 22);
            av.Margin = new Thickness(0, 0, 10, 0);
            item.Children.Add(av);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock { Text = u, FontWeight = FontWeights.SemiBold });
            var sub = string.Join(L(" ・ "), new[]
            {
                u == AccountUser ? (RepoAccountUser != null ? L("このリポジトリ用") : L("このリポジトリで使用 (既定)")) : null,
                id is { IsComplete: true } ? id.Name : L("名前とメールは選んだときに GitHub から取得"),
            }.Where(s => s != null));
            texts.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = (Brush)FindResource("TextDim") });
            item.Children.Add(texts);
            var mi = new MenuItem { Header = item };
            var user = u;
            mi.Click += async (_, _) =>
            {
                _commitAccount = user == AccountUser ? null : user;
                await UpdateCommitAuthorAsync();
            };
            menu.Items.Add(mi);
        }
        if (accounts.Count == 0)
            menu.Items.Add(new MenuItem { Header = L($"{host} にログインしているアカウントはありません (git の設定の名前とメールを使います)"), IsEnabled = false });
        if (_commitAccount == null && !IdentityFromAccount && AccountUser != null && AccountIdentity != null)
            menu.Items.Add(new MenuItem
            {
                Header = new TextBlock
                {
                    Text = L("いまはこのリポジトリの git の設定 (user.name / user.email) を使っています。リポジトリ用のアカウントを決めるか、ここでアカウントを選ぶと、そのアカウントの名前とメールになります"),
                    FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxWidth = 340,
                },
                IsEnabled = false,
            });
        if (CommitAccountUser is { } target)
        {
            menu.Items.Add(new Separator());
            var edit = new MenuItem { Header = L($"{target} の名前とメールを変更…") };
            edit.Click += async (_, _) => await EditIdentityAsync(target);
            menu.Items.Add(edit);
        }
        return menu;
    }

    /// <summary>アカウントのコミットの名前とメールを変える (Edamichi の設定に保存。すべてのリポジトリに効く)。</summary>
    public async Task EditIdentityAsync(string user)
    {
        var host = RepoAccountHost;
        var cur = await AccountIdentities.ResolveAsync(AppSettings, host, user);
        var d = new PromptDialog(Owner, L($"コミットの名前とメール ({user})"), L("保存"), width: 520);
        d.AddText(L($"{user} ({host}) でコミットするときの作成者です。このアカウントを使うすべてのリポジトリに効きます。"), dim: true);
        var name = d.AddTextBox(L("名前"), cur?.Name ?? "", user, s => string.IsNullOrWhiteSpace(s) ? L("名前を入力してください。") : null);
        var email = d.AddTextBox(L("メールアドレス"), cur?.Email ?? "", "you@example.com",
            s => string.IsNullOrWhiteSpace(s) || !s.Contains('@') ? L("メールアドレスを入力してください。") : null);
        d.AddText(L("GitHub はこのメールアドレスでコミットをアカウントに結び付けます (アカウントに登録したメールアドレスか、noreply アドレス ID+ユーザー名@users.noreply.github.com)。"), dim: true);
        var fetch = new Button { Content = L("GitHub のプロフィールから入れる"), Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        fetch.Click += async (_, _) =>
        {
            if (await AccountIdentities.FromGitHubAsync(host, user) is { } g) { name.Text = g.Name; email.Text = g.Email; }
            else MessageDialog.Show(Owner, L("コミットの名前とメール"), L("GitHub からプロフィールを読み込めませんでした。"));
        };
        d.AddElement(fetch);
        if (DialogTestHook is { } hook) { hook(d); return; }
        if (d.ShowDialog() != true) return;
        AppSettings.SetIdentity(host, user, new CommitIdentity { Name = name.Text.Trim(), Email = email.Text.Trim(), Source = L("手で入力") });
        AppSettings.Save();
        if (IdentitiesChanged != null) await IdentitiesChanged(); else await UpdateGitCredentialArgsAsync();
        Notify(L($"✓ {user} のコミットの名前とメールを {name.Text.Trim()} <{email.Text.Trim()}> にしました"));
    }

    // ================================================================== リポジトリのページ (ブラウザ)

    private async void OnOpenRemoteWeb(object sender, RoutedEventArgs e) => await OpenRemoteWebAsync();

    /// <summary>リモートの URL からリポジトリのページを開く。リモートが複数あれば選んでもらう (origin が先頭)。</summary>
    public async Task OpenRemoteWebAsync()
    {
        var list = await RemoteWebUrlsAsync();
        if (list.Count == 0)
        {
            ShowNotice(_refs.RemoteNames.Count == 0 ? L("リモートが設定されていません") : L("リモートの URL から、ブラウザで開くページが分かりません"),
                new() { (L("リモートを設定…"), () => SetupRemoteAsync()) });
            return;
        }
        if (list.Count == 1) { GitHubView.OpenUrl(list[0].Url); return; }
        BuildRemoteWebMenu(list).IsOpen = true;
    }

    public async Task<List<(string Remote, string Url)>> RemoteWebUrlsAsync()
    {
        var list = new List<(string, string)>();
        foreach (var rn in _refs.RemoteNames.OrderBy(n => n == "origin" ? 0 : 1).ThenBy(n => n))
        {
            var r = await GitRunner.RunAsync(Repo.Root, new[] { "remote", "get-url", rn });
            if (r.Ok && RemoteUrl.ToWebUrl(r.Stdout.Trim()) is { } w) list.Add((rn, w));
        }
        return list;
    }

    public ContextMenu BuildRemoteWebMenu(List<(string Remote, string Url)> list)
    {
        var menu = new ContextMenu { PlacementTarget = WebButton, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = L("ブラウザで開くリポジトリ"), IsEnabled = false });
        foreach (var (remote, url) in list)
        {
            var p = new StackPanel();
            p.Children.Add(new TextBlock { Text = remote, FontWeight = FontWeights.SemiBold });
            p.Children.Add(new TextBlock { Text = url, FontSize = 11, Foreground = (Brush)FindResource("TextDim") });
            var mi = new MenuItem { Header = p };
            var u = url;
            mi.Click += (_, _) => GitHubView.OpenUrl(u);
            menu.Items.Add(mi);
        }
        return menu;
    }

    // ---- テスト用
    public async Task SetCommitAccountForTestAsync(string user)
    {
        _commitAccount = user == AccountUser ? null : user;
        await UpdateCommitAuthorAsync();
    }
}
