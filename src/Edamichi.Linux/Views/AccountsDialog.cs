using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Git;

namespace Edamichi.Linux.Views;

/// <summary>
/// GitHub のアカウントの管理: ログインしているアカウント (GitHub CLI (gh) のもの) の一覧、
/// 既定のアカウントの変更 (Edamichi の設定。gh の「使用中」は変えない)、ブラウザでのログイン、ログアウト (gh auth logout)。
/// </summary>
public static class AccountsDialog
{
    private const string InstallPage = "https://github.com/cli/cli#installation";

    /// <param name="preferHost">「アカウントを追加」の最初のホスト (開いているリポジトリが GitHub Enterprise ならそのホスト)。</param>
    public static async Task ShowAsync(MainWindow main, Window owner, string preferHost, string workDir)
    {
        var d = new Dialog(L("GitHub のアカウント"), L("閉じる"), 660);
        d.CancelButton.IsVisible = false;
        d.AddText(Terms.T(L("gh にログイン中のアカウントです。リポジトリごとの指定がなければ「既定」を使います。")), dim: true);
        var list = d.Add(new StackPanel { Margin = new Thickness(0, 0, 0, 8) });
        var status = d.AddText("", dim: true);
        var guide = d.AddLink(L("GitHub CLI (gh) のインストール方法…"), () => _ = MainWindow.OpenUrlAsync(d, InstallPage));
        Button add = new() { Content = L("＋ アカウントを追加 (ブラウザでログイン)…") }, reload = new() { Content = L("再読み込み") };
        d.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 10), Children = { add, reload } });
        if (Environment.GetEnvironmentVariable("EDAMICHI_GITHUB_TOKEN") is { Length: > 0 })
            d.AddText(Terms.T(L("※ 環境変数 EDAMICHI_GITHUB_TOKEN が設定されているため、github.com (と環境変数 GH_HOST のホスト) のプルリクエスト / Issue はそのトークンを使います (ここでの既定は反映されません)。")), dim: true);
        var hosts = new List<string>();

        async Task LoadAsync(string? done = null)
        {
            status.Text = L("読み込んでいます…");
            guide.IsVisible = false;
            list.Children.Clear();
            var (accounts, error) = await GhAuth.StatusAsync(workDir);
            hosts = accounts.Select(a => a.Host).Distinct().ToList();
            if (error != null && accounts.Count == 0)
            {
                guide.IsVisible = error.StartsWith(L("GitHub CLI (gh) を起動できませんでした: "), StringComparison.Ordinal);
                status.Text = guide.IsVisible ? L("GitHub CLI (gh) が見つかりません。インストールしてから「再読み込み」を押してください。") : error;
                return;
            }
            status.Text = done ?? (accounts.Count == 0 ? L("まだどのアカウントにもログインしていません。「アカウントを追加」からログインしてください。") : "");
            foreach (var g in accounts.GroupBy(a => a.Host))
            {
                list.Children.Add(new TextBlock { Text = g.Key, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, Margin = new Thickness(0, 8, 0, 4) });
                foreach (var a in g) list.Children.Add(Row(a));
            }
        }

        async Task LoginAsync(string host)
        {
            await main.LoginInBrowserAsync(host, d);
            await LoadAsync();
        }

        Control Row(GhAccount a)
        {
            bool isDefault = Program.AppSettings.DefaultAccountFor(a.Host) == a.User;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            if (!a.Ok) actions.Children.Add(Palette.SmallButton(L("ログインし直す"), async () => await LoginAsync(a.Host), "$ " + GhCli.Display(GhAuth.LoginArgs(a.Host))));
            else if (!isDefault)
                actions.Children.Add(Palette.SmallButton(L("既定にする"), async () =>
                {
                    await main.SetDefaultAccountAsync(a.Host, a.User);
                    await LoadAsync(L($"✓ 既定のアカウントを {a.User} にしました ({a.Host})"));
                }, Terms.T(L($"リポジトリ用のアカウントを決めていないリポジトリで {a.User} を使います (Edamichi の設定。gh の設定は変えません)"))));
            actions.Children.Add(Palette.LinkButton(L("ログアウト"), async () => await LogoutAsync(a, isDefault), "$ " + GhCli.Display(GhAuth.LogoutArgs(a.Host, a.User))));

            // アバター・名前・「既定」のしるし・トークンの保存場所
            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { Avatar.Create(a.User, a.Host, 24), Palette.Label(a.User, 13, a.Ok ? Palette.Text : Palette.StDeleted, FontWeight.SemiBold) } };
            if (isDefault) name.Children.Add(new Border { Background = Palette.Accent, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 1), VerticalAlignment = VerticalAlignment.Center, Child = Palette.Label(L("既定"), 11, Brushes.White) });
            name.Children.Add(Palette.Label(string.Join(L(" ・ "), new[] { GhAuth.SourceText(a.TokenSource), a.Protocol != null ? "git: " + a.Protocol : null }.Where(s => !string.IsNullOrEmpty(s))), 11.5, Palette.TextDim));
            var body = new StackPanel { Children = { name } };
            if (!a.Ok)
                body.Children.Add(new SelectableTextBlock
                {
                    Text = L("このアカウントは使えません (ログインの期限切れ・トークンの取り消しなど)。「ログインし直す」でもう一度ログインしてください。") + (a.Error != null ? "\n" + a.Error : ""),
                    Foreground = Palette.StDeleted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(34, 2, 0, 0),
                });
            DockPanel.SetDock(actions, Dock.Right);
            return new DockPanel { Margin = new Thickness(12, 3, 0, 3), Children = { actions, body } };
        }

        async Task LogoutAsync(GhAccount a, bool isDefault)
        {
            var msg = L($"{a.Host} のアカウント {a.User} から gh をログアウトします。\n(GitHub のアカウント自体はそのままです。もう一度使うときは「アカウントを追加」からログインします)")
                + (isDefault ? L("\n\n既定のアカウントなので、既定はほかのアカウントに変わります。") : "");
            if (!await Dialog.ConfirmAsync(d, L("ログアウト"), msg, L("ログアウト"), danger: true)) return;
            status.Text = L("実行しています…");
            var r = await GhAuth.LogoutAsync(workDir, a.Host, a.User);
            if (!r.Ok) { status.Text = "✗ " + (r.Message.Length > 0 ? r.Message : L("失敗しました")); return; }
            await main.AccountsChangedAsync();   // 既定がログアウトしたアカウントだったら、ここで残ったアカウントに変わる
            await LoadAsync(L($"✓ {a.Host} の {a.User} からログアウトしました"));
        }

        add.Click += async (_, _) => { if (await AskHostAsync(d, preferHost, hosts) is { } host) await LoginAsync(host); };
        reload.Click += async (_, _) =>
        {
            await LoadAsync();
            await main.LoadAccountsAsync();
        };
        _ = LoadAsync();
        await d.ShowAsync(owner);
    }

    /// <summary>ログインするホスト (github.com か GitHub Enterprise のホスト名)。</summary>
    private static async Task<string?> AskHostAsync(Window owner, string preferHost, List<string> known)
    {
        var d = new Dialog(L("アカウントを追加"), L("ブラウザでログイン"), 520);
        d.AddText(L("ブラウザで GitHub にログインします (ワンタイムコードを貼り付けて承認)。") + L("ログインしても既定のアカウントは変わりません (変えるときは「既定にする」)。"), dim: true);
        var host = d.AddTextBox(L("ホスト"), preferHost, L("github.com または GitHub Enterprise のホスト名"),
            s => Regex.IsMatch(s.Trim(), @"^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?(:\d+)?$") ? null : L("ホスト名を入力してください (例: github.com)"));
        if (known.Count > 0) d.AddText(L("ログイン済みのホスト: ") + string.Join(", ", known), dim: true);
        return await d.ShowAsync(owner) ? host.Text!.Trim() : null;
    }
}
