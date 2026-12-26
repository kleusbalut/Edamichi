using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Git;
using Edamichi.GitHub;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>
/// コミットの作成者 (コミット欄の「作成者」)。名前とメールは、このリポジトリで使う GitHub のアカウント (リポジトリ用 → 既定) のもの。
/// アカウントが複数あれば、「このコミットだけ」別のアカウントにできる (リポジトリ用の設定・既定は変えない)。
/// </summary>
public sealed partial class RepoView
{
    /// <summary>このコミットだけ使うアカウント (null = このリポジトリで使うアカウント)。コミットしたら元に戻す。</summary>
    private string? _commitAccount;
    private readonly Button _authorBtn = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(6, 3), Margin = new Thickness(-6, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Left, Focusable = false };

    /// <summary>次のコミットの作成者のアカウント。</summary>
    private string? CommitAccountUser => _commitAccount ?? AccountUser;

    private async Task UpdateCommitAuthorAsync()
    {
        var (s, host, accounts) = (Program.AppSettings, RepoAccountHost, _window.AccountsFor(RepoAccountHost));
        if (_commitAccount != null && !accounts.Contains(_commitAccount)) _commitAccount = null;
        // ほかのアカウントの名前とメールも先に決めておく (作成者のメニューに出すため。一度決めたら設定に保存される)
        if (accounts.Count > 1)
            foreach (var other in accounts.Where(a => s.IdentityFor(host, a) == null)) await AccountIdentities.ResolveAsync(s, host, other);

        var user = CommitAccountUser;
        CommitIdentity? shown;
        string source;
        if (_commitAccount != null)
        {
            shown = await AccountIdentities.ResolveAsync(s, host, _commitAccount);
            source = AccountUser != null ? L($"次からはまた {AccountUser}") : L("このコミットだけ");
        }
        else if (_identityFromAccount)
        {
            shown = _accountIdentity;
            source = RepoAccountUser != null ? L("このリポジトリ用のアカウント") : L("既定のアカウント");
        }
        else
        {
            // アカウントがない・決められない、またはこのリポジトリの git の設定で名前とメールを決めている
            shown = new CommitIdentity { Name = await _repo.EffectiveConfigAsync("user.name") ?? "", Email = await _repo.EffectiveConfigAsync("user.email") ?? "" };
            bool local = await GitRepo.LocalConfigAsync(_repo.Root, "user.email") != null;
            source = local ? L("このリポジトリの git の設定") : L("git の設定");
            if (AccountUser != null && _accountIdentity == null) source += L(" (アカウントの名前とメールが未設定)");
            if (local) user = null;
        }

        bool complete = shown is { IsComplete: true };
        // 1 行目: 名前・「このコミットだけ」・▾ / 2 行目: どの設定か (メールアドレスは表示しない)
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Palette.Label(complete ? shown!.Name : L("名前とメールが未設定"), 13, complete ? Palette.Text : Palette.StModified, FontWeight.SemiBold) } };
        if (_commitAccount != null)
            line.Children.Add(new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Background = Palette.Accent, VerticalAlignment = VerticalAlignment.Center, Child = Palette.Label(L($"このコミットだけ {_commitAccount}"), 10.5, Brushes.White) });
        line.Children.Add(new Border { Width = 10, Child = Icons.Create("down", 7, Palette.TextDim, 1.6) });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (user != null) row.Children.Add(Avatar.Create(user, host, 24, _commitAccount != null ? Palette.Accent : null));
        row.Children.Add(new StackPanel { Children = { line, Palette.Label(source, 11, Palette.TextDim) } });
        _authorBtn.Content = row;
        ToolTip.SetTip(_authorBtn, (complete ? $"{shown!.Name}\n" : "") + $"{source}{(user != null ? $" ({user})" : "")}\n"
            + Terms.T(accounts.Count > 1 ? L("クリックで、このコミットだけ別のアカウントにできます (リポジトリ用の設定・既定は変わりません)") : L("クリックで名前とメールを変更")));
    }

    /// <summary>作成者のメニュー: アカウントを選ぶ (このコミットだけ) / 名前とメールを変更。</summary>
    private void ShowAuthorMenu()
    {
        var host = RepoAccountHost;
        var items = new List<Control>
        {
            MenuNote(L("このコミットの作成者 (GitHub のアカウント)")),
            MenuNote(L("ここで選んだアカウントは、このコミットだけに使います (リポジトリ用の設定・既定は変わりません)"), small: true),
        };
        var accounts = _window.AccountsFor(host);
        foreach (var u in accounts)
        {
            var id = Program.AppSettings.IdentityFor(host, u);
            var sub = string.Join(L(" ・ "), new[]
            {
                u == AccountUser ? (RepoAccountUser != null ? L("このリポジトリ用") : L("このリポジトリで使用 (既定)")) : null,
                id is { IsComplete: true } ? id.Name : L("名前とメールは選んだときに GitHub から取得"),
            }.Where(x => x != null));
            items.Add(AccountItem(u, host, sub, u == CommitAccountUser, async () =>
            {
                _commitAccount = u == AccountUser ? null : u;
                await UpdateCommitAuthorAsync();
            }));
        }
        if (accounts.Count == 0) items.Add(MenuNote(L($"{host} にログインしているアカウントはありません (git の設定の名前とメールを使います)")));
        if (_commitAccount == null && !_identityFromAccount && AccountUser != null && _accountIdentity != null)
            items.Add(MenuNote(L("いまはこのリポジトリの git の設定 (user.name / user.email) を使っています。リポジトリ用のアカウントを決めるか、ここでアカウントを選ぶと、そのアカウントの名前とメールになります"), small: true));
        if (CommitAccountUser is { } target)
        {
            items.Add(new Separator());
            items.Add(Item(L($"{target} の名前とメールを変更…"), () => EditIdentityAsync(target)));
        }
        var menu = Menu(items.ToArray());
        LastMenu = menu;
        menu.Open(_authorBtn);
    }

    /// <summary>メニューの中の説明 (選べない)。</summary>
    internal static MenuItem MenuNote(string text, bool small = false) => new()
    {
        IsEnabled = false, Header = new TextBlock { Text = Terms.T(text), FontSize = small ? 11 : 12.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
    };

    /// <summary>メニューの中のアカウント 1 つ (選んでいれば ✓)。</summary>
    internal static MenuItem AccountItem(string user, string host, string sub, bool selected, Func<Task> run, bool warn = false)
    {
        var mark = new Border { Width = 14 };
        if (selected) mark.Child = Icons.Create("check", 11, Palette.Accent, 1.8);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { Palette.Label(user, 13, Palette.Text, FontWeight.SemiBold) } };
        if (sub.Length > 0) text.Children.Add(Palette.Label(sub, 11, warn ? Palette.StDeleted : Palette.TextDim));
        var mi = new MenuItem { Tag = user, Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { mark, Avatar.Create(user, host, 22), text } } };
        mi.Click += async (_, _) => await run();
        return mi;
    }

    /// <summary>アカウントのコミットの名前とメールを変える (Edamichi の設定に保存。すべてのリポジトリに効く)。</summary>
    private async Task EditIdentityAsync(string user)
    {
        var host = RepoAccountHost;
        var cur = await AccountIdentities.ResolveAsync(Program.AppSettings, host, user);
        var d = new Dialog(Terms.T(L($"コミットの名前とメール ({user})")), L("保存"), 520);
        d.AddText(Terms.T(L($"{user} ({host}) でコミットするときの作成者です。このアカウントを使うすべてのリポジトリに効きます。")), dim: true);
        var name = d.AddTextBox(L("名前"), cur?.Name ?? "", user, s => string.IsNullOrWhiteSpace(s) ? L("名前を入力してください。") : null);
        var email = d.AddTextBox(L("メールアドレス"), cur?.Email ?? "", "you@example.com", s => string.IsNullOrWhiteSpace(s) || !s.Contains('@') ? L("メールアドレスを入力してください。") : null);
        d.AddText(Terms.T(L("GitHub はこのメールアドレスでコミットをアカウントに結び付けます (アカウントに登録したメールアドレスか、noreply アドレス ID+ユーザー名@users.noreply.github.com)。")), dim: true);
        d.AddLink(L("GitHub のプロフィールから入れる"), async () =>
        {
            if (await AccountIdentities.FromGitHubAsync(host, user) is { } g) (name.Text, email.Text) = (g.Name, g.Email);
            else d.ShowError(L("GitHub からプロフィールを読み込めませんでした。"));
        });
        if (!await d.ShowAsync(_window)) return;
        var id = new CommitIdentity { Name = name.Text!.Trim(), Email = email.Text!.Trim(), Source = L("手で入力") };
        Program.AppSettings.SetIdentity(host, user, id);
        Program.AppSettings.Save();
        await _window.RefreshIdentitiesAsync();
        Notify(L($"✓ {user} のコミットの名前とメールを {id.Name} <{id.Email}> にしました"));
    }
}
