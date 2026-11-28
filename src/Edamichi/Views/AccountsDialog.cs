using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// GitHub のアカウントの管理: ログインしているアカウント (GitHub CLI (gh) のもの) の一覧、
/// 既定のアカウントの変更 (Edamichi の設定。gh の「使用中」は変えない)、ブラウザでのログイン、ログアウト (gh auth logout)。
/// </summary>
public static class AccountsDialog
{
    /// <summary>テスト用: ダイアログを表示せずに渡す。</summary>
    public static Action<Window>? TestHook { get; set; }

    /// <param name="preferHost">「アカウントを追加」の既定のホスト (開いているリポジトリが GitHub Enterprise ならそのホスト)。</param>
    /// <param name="onChanged">アカウントが増減したとき (GitHub の画面を読み直す)。</param>
    /// <param name="defaultFor">ホストの既定のアカウント</param>
    /// <param name="setDefault">既定のアカウントを変える (ホスト, ユーザー)</param>
    public static async Task ShowAsync(Window owner, string workDir, string? preferHost, Func<Task> onChanged, Func<string, Task<string?>>? login = null,
        Func<string, string?>? defaultFor = null, Func<string, string, Task>? setDefault = null)
    {
        var d = new PromptDialog(owner, L("GitHub のアカウント"), L("閉じる"), width: 640);
        if (d.OkButton.Parent is StackPanel sp && sp.Children.Count > 1) sp.Children.RemoveAt(1);   // キャンセルは不要
        d.AddText(L("gh にログイン中のアカウントです。リポジトリごとの指定がなければ「既定」を使います。"), dim: true);
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        d.AddElement(list);
        var status = d.AddText("", dim: true);
        var cmd = d.AddText("", dim: true, mono: true);
        CopyMenu.AttachText(status);

        var guide = new Button
        {
            Content = L("GitHub CLI (gh) のインストール方法…"),
            Style = (Style)Application.Current.FindResource("LinkButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-4, -6, 0, 8),
            Visibility = Visibility.Collapsed,
        };
        guide.Click += (_, _) => SetupGuide.Show(d);
        d.AddElement(guide);
        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 6) };
        var add = new Button { Content = L("＋ アカウントを追加 (ブラウザでログイン)…"), Style = (Style)Application.Current.FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 0) };
        var reload = new Button { Content = L("再読み込み"), Style = (Style)Application.Current.FindResource("FlatButton") };
        buttons.Children.Add(add);
        buttons.Children.Add(reload);
        d.AddElement(buttons);
        if (Environment.GetEnvironmentVariable("EDAMICHI_GITHUB_TOKEN") is { Length: > 0 })
            d.AddText(L("※ 環境変数 EDAMICHI_GITHUB_TOKEN が設定されているため、Edamichi のプルリクエスト / Issue はそのトークンを使います (ここでの既定は反映されません)。"), dim: true);

        var hosts = new List<string>();

        async Task LoadAsync()
        {
            status.Text = L("読み込んでいます…");
            guide.Visibility = Visibility.Collapsed;
            list.Children.Clear();
            var (accounts, error) = await GhAuth.StatusAsync(workDir);
            hosts = accounts.Select(a => a.Host).Distinct().ToList();
            if (error != null && accounts.Count == 0)
            {
                bool notInstalled = error.StartsWith(L("GitHub CLI (gh) を起動できませんでした: "));
                status.Text = notInstalled ? L("GitHub CLI (gh) が見つかりません。インストールしてから「再読み込み」を押してください。") : error;
                if (notInstalled) guide.Visibility = Visibility.Visible;
                return;
            }
            status.Text = accounts.Count == 0 ? L("まだどのアカウントにもログインしていません。「アカウントを追加」からログインしてください。") : "";
            foreach (var g in accounts.GroupBy(a => a.Host))
            {
                list.Children.Add(new TextBlock
                {
                    Text = g.Key, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4),
                    Foreground = (Brush)Application.Current.FindResource("Text"),
                });
                foreach (var a in g) list.Children.Add(Row(a));
            }
        }

        FrameworkElement Row(GhAccount a)
        {
            bool isDefault = defaultFor?.Invoke(a.Host) == a.User;
            var row = new DockPanel { Margin = new Thickness(12, 3, 0, 3), LastChildFill = true };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);
            if (!isDefault && a.Ok && setDefault != null)
            {
                var use = new Button { Content = L("既定にする"), Style = (Style)Application.Current.FindResource("FlatButton"), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 2, 10, 2) };
                use.ToolTip = L($"リポジトリ用のアカウントを決めていないリポジトリで {a.User} を使います (Edamichi の設定。gh の設定は変えません)");
                use.Click += async (_, _) =>
                {
                    await setDefault(a.Host, a.User);
                    await LoadAsync();
                    status.Text = L($"✓ 既定のアカウントを {a.User} にしました ({a.Host})");
                };
                actions.Children.Add(use);
            }
            var logout = new Button { Content = L("ログアウト"), Style = (Style)Application.Current.FindResource("LinkButton"), Padding = new Thickness(4, 2, 4, 2) };
            logout.ToolTip = "$ " + GhCli.Display(GhAuth.LogoutArgs(a.Host, a.User));
            logout.Click += async (_, _) =>
            {
                var msg = L($"{a.Host} のアカウント {a.User} から gh をログアウトします。\n(GitHub のアカウント自体はそのままです。もう一度使うときは「アカウントを追加」からログインします)") +
                          (isDefault ? L("\n\n既定のアカウントなので、既定はほかのアカウントに変わります。") : "");
                if (!PromptDialog.Confirm(d, L("ログアウト"), msg, L("ログアウト"), danger: true)) return;
                await RunAsync(() => GhAuth.LogoutAsync(workDir, a.Host, a.User), L($"✓ {a.Host} の {a.User} からログアウトしました"));
            };
            actions.Children.Add(logout);

            // アバター・名前・「既定」のしるし・トークンの保存場所
            var name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var av = Avatar.Create(a.User, a.Host, 24);
            av.Margin = new Thickness(0, 0, 10, 0);
            name.Children.Add(av);
            name.Children.Add(new TextBlock
            {
                Text = a.User,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.FindResource(a.Ok ? "Text" : "St.Deleted"),
            });
            if (isDefault)
                name.Children.Add(new Border
                {
                    Background = (Brush)Application.Current.FindResource("Accent"),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 1, 8, 1),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = L("リポジトリ用のアカウントを決めていないリポジトリで使います"),
                    Child = new TextBlock { Text = L("既定"), FontSize = 11, Foreground = Brushes.White },
                });
            var info = string.Join(L(" ・ "), new[] { SourceText(a.TokenSource), a.Protocol != null ? "git: " + a.Protocol : null }.Where(s => !string.IsNullOrEmpty(s)));
            if (info.Length > 0)
                name.Children.Add(new TextBlock
                {
                    Text = info, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Foreground = (Brush)Application.Current.FindResource("TextDim"), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis,
                });
            name.ToolTip = a.Error;
            if (a.Ok) { row.Children.Add(name); return row; }
            // 使えないアカウント (トークンの期限切れ・取り消しなど): 理由を 2 行目に出し、ログインし直せるようにする
            var relogin = new Button { Content = L("ログインし直す"), Style = (Style)Application.Current.FindResource("FlatButton"), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 2, 10, 2) };
            relogin.ToolTip = "$ " + GhCli.Display(GhAuth.LoginArgs(a.Host));
            relogin.Click += async (_, _) => await LoginAsync(a.Host);
            actions.Children.Insert(0, relogin);
            var why = new TextBlock
            {
                Text = L("このアカウントは使えません (ログインの期限切れ・トークンの取り消しなど)。「ログインし直す」でもう一度ログインしてください。") + (a.Error != null ? "\n" + a.Error : ""),
                Foreground = (Brush)Application.Current.FindResource("St.Deleted"),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(14, 2, 0, 0),
            };
            CopyMenu.AttachText(why);
            row.Children.Add(new StackPanel { Children = { name, why } });
            return row;
        }

        async Task RunAsync(Func<Task<GitResult>> op, string done)
        {
            status.Text = L("実行しています…");
            var r = await op();
            if (!r.Ok) { status.Text = "✗ " + (r.Message.Length > 0 ? r.Message : L("失敗しました")); return; }
            await onChanged();   // 既定がログアウトしたアカウントだったら、ここで残ったアカウントに変わる
            await LoadAsync();
            status.Text = done;
        }

        add.Click += async (_, _) =>
        {
            var host = await AskHostAsync(d, preferHost ?? "github.com", hosts);
            if (host != null) await LoginAsync(host);
        };

        async Task LoginAsync(string host)
        {
            // ターミナルは使わず、ブラウザで認証する (ワンタイムコードを表示してブラウザを開く)
            if (login != null) { await login(host); await LoadAsync(); return; }
            await BrowserLoginDialog.ShowAsync(d, workDir, host);
            await LoadAsync();
            await onChanged();
        }
        reload.Click += async (_, _) => await LoadAsync();

        await LoadAsync();
        if (TestHook is { } hook) { TestHook = null; hook(d); return; }
        d.ShowDialog();
    }

    /// <summary>トークンの保存場所を分かる言葉に (keyring = Windows の資格情報マネージャー、パス = gh の設定ファイル)。</summary>
    public static string? SourceText(string? source) => source switch
    {
        null or "" => null,
        "keyring" => L("Windows の資格情報マネージャー"),
        "GH_TOKEN" or "GITHUB_TOKEN" or "GH_ENTERPRISE_TOKEN" or "GITHUB_ENTERPRISE_TOKEN" => L("環境変数 ") + source,
        _ when source.Contains('\\') || source.Contains('/') => L("gh の設定ファイル (") + Path.GetFileName(source) + ")",
        _ => source,
    };

    /// <summary>ログインするホスト (github.com か GitHub Enterprise のホスト名)。</summary>
    private static Task<string?> AskHostAsync(Window owner, string preferHost, List<string> known)
    {
        var d = new PromptDialog(owner, L("アカウントを追加"), L("ブラウザでログイン"), width: 520);
        d.AddText(L("ブラウザで GitHub にログインします (ワンタイムコードを貼り付けて承認)。") +
                  L("ログインしても既定のアカウントは変わりません (変えるときは「既定にする」)。"), dim: true);
        var hostBox = d.AddTextBox(L("ホスト"), preferHost, L("github.com または GitHub Enterprise のホスト名"),
            s => System.Text.RegularExpressions.Regex.IsMatch(s.Trim(), @"^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?(:\d+)?$") ? null : L("ホスト名を入力してください (例: github.com)"));
        if (known.Count > 0) d.AddText(L("ログイン済みのホスト: ") + string.Join(", ", known), dim: true);
        return Task.FromResult(d.ShowDialog() == true ? hostBox.Text.Trim() : null);
    }
}
