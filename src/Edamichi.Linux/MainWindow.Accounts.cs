using Avalonia.Controls;
using Edamichi.Git;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>
/// タブバーのアカウントのアイコン (設定の左)。開いているリポジトリで使う GitHub のアカウントを表示し、押すと選択・ログイン・管理のメニューを開く。
/// 使うアカウント: リポジトリ用のアカウント → なければ「既定のアカウント」(ホストごとに 1 つ。Edamichi の設定)。
/// </summary>
public sealed partial class MainWindow
{
    private List<GhAccount> _accounts = new();
    private Task _accountsTask = Task.CompletedTask;

    private static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private string GhDir => _active?.View?.Repo.Root ?? HomeDir;
    private static bool SameHost(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal IReadOnlyList<GhAccount> Accounts => _accounts;
    /// <summary>ホストにログインしている (使える) アカウント。</summary>
    internal IReadOnlyList<string> AccountsFor(string host) => _accounts.Where(a => a.Ok && SameHost(a.Host, host)).Select(a => a.User).ToList();

    /// <summary>gh のアカウントを読み直す (トークンの確認があるので裏で)。</summary>
    internal Task LoadAccountsAsync() => _accountsTask = LoadAccountsCoreAsync();

    private async Task LoadAccountsCoreAsync()
    {
        var (list, error) = await GhAuth.StatusAsync(GhDir);
        _accounts = list;
        if (error == null || list.Count > 0) await NormalizeDefaultsAsync();
        UpdateAccountButton();
        await RefreshIdentitiesAsync();   // コミットの名前とメール (アカウントが分かってから決まる)
        if (_notifications.HasLoaded) _ = RefreshNotificationsAsync();   // ログイン・ログアウトしたアカウントの通知を反映
    }

    /// <summary>
    /// ホストごとの既定のアカウントを必ず 1 つに決めておく: 未設定、またはログアウトして使えなくなったときは、
    /// gh で使用中のアカウント (なければ最初のアカウント) を既定にする。表示と実際の動きを一致させるため。
    /// </summary>
    private async Task NormalizeDefaultsAsync()
    {
        if (!Settings.NormalizeDefaultAccounts(_accounts)) return;
        Settings.Save();
        foreach (var t in _tabs.ToList())
            if (t.View is { } v) await v.ApplyDefaultAccountAsync(reload: false);
    }

    /// <summary>すべてのタブのコミットの名前とメールと、コミット欄の「作成者」を更新する。</summary>
    internal async Task RefreshIdentitiesAsync()
    {
        foreach (var t in _tabs.ToList())
            if (t.View is { } v) await v.UpdateGitCredentialArgsAsync();
    }

    private void UpdateAccountButton()
    {
        var v = _active?.View;
        var host = v?.RepoAccountHost ?? "github.com";
        bool perRepo = v?.RepoAccountUser != null;
        var user = v?.AccountUser ?? Settings.DefaultAccountFor(host);
        var button = _tabBar.AccountButton;
        button.Content = Avatar.Create(user, host, 20, perRepo ? Palette.Accent : null);
        var name = v?.Repo.Name;
        var how = perRepo ? L($"{name} 用に設定したアカウント") : name != null ? L($"{name} 用には未設定 — 既定のアカウントを使用") : L("既定のアカウント");
        ToolTip.SetTip(button, user == null ? L("GitHub にログインしていません — クリックでブラウザでログイン") : L($"GitHub ({host}): {user}\n{how}\nクリックで切り替え・追加"));
    }

    private async Task ShowAccountMenuAsync()
    {
        await _accountsTask;
        var menu = RepoView.Menu((_active?.View is { } v ? RepoAccountItems(v) : DefaultAccountItems()).ToArray());
        RepoView.LastMenu = menu;
        menu.Open(_tabBar.AccountButton);
        _ = LoadAccountsAsync();   // 開いたついでに最新にしておく (次に開いたとき用)
    }

    private string AccountNote(GhAccount a, params string?[] notes) => string.Join(L(" ・ "), notes
        .Append(a.User == Settings.DefaultAccountFor(a.Host) ? L("既定") : null).Append(a.Ok ? null : L("使えません (ログインし直してください)")).Where(s => s != null));

    /// <summary>開いているリポジトリで使うアカウントを選ぶ (選ぶとそのリポジトリ用の設定になる。全体の既定は変えない)。</summary>
    private IEnumerable<Control> RepoAccountItems(RepoView v)
    {
        var (host, current, perRepo) = (v.RepoAccountHost, v.AccountUser, v.RepoAccountUser != null);
        yield return RepoView.MenuNote(L($"{v.Repo.Name} で使う GitHub のアカウント") + (host != "github.com" ? $" ({host})" : ""));
        yield return RepoView.MenuNote(perRepo ? L("このリポジトリ用に設定しています")
            : current != null ? L($"このリポジトリ用には未設定 — 既定のアカウント ({current}) を使用中") : L("このリポジトリ用には未設定"), small: true);
        var accounts = _accounts.Where(a => SameHost(a.Host, host)).ToList();
        foreach (var a in accounts)
        {
            var item = RepoView.AccountItem(a.User, a.Host, AccountNote(a, perRepo && a.User == current ? L("このリポジトリ用") : null), a.User == current, () => SetRepoAccountAsync(v, a.User), warn: !a.Ok);
            ToolTip.SetTip(item, Terms.T(L($"{v.Repo.Name} で使うアカウントを {a.User} にします (このリポジトリだけ。既定は変わりません)")));
            yield return item;
        }
        if (accounts.Count == 0) yield return RepoView.MenuNote(L($"{host} にログインしているアカウントはありません"));
        if (perRepo)
            yield return RepoView.Item(L("このリポジトリ用の設定を解除") + (Settings.DefaultAccountFor(host) is { } def ? L($" (既定の {def} を使う)") : ""), () => SetRepoAccountAsync(v, null));
        foreach (var c in CommonAccountItems(host)) yield return c;
    }

    /// <summary>既定のアカウントを選ぶ (リポジトリを開いていないとき)。</summary>
    private IEnumerable<Control> DefaultAccountItems()
    {
        yield return RepoView.MenuNote(L("既定の GitHub のアカウント"));
        yield return RepoView.MenuNote(L("リポジトリ用に決めていないリポジトリで使います (選ぶと既定が変わります)"), small: true);
        bool many = _accounts.Select(a => a.Host).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
        foreach (var a in _accounts)
            yield return RepoView.AccountItem(a.User, a.Host, AccountNote(a, many ? a.Host : null), a.User == Settings.DefaultAccountFor(a.Host), () => SetDefaultAccountAsync(a.Host, a.User), warn: !a.Ok);
        if (_accounts.Count == 0) yield return RepoView.MenuNote(L("ログインしているアカウントはありません"));
        foreach (var c in CommonAccountItems("github.com")) yield return c;
    }

    private IEnumerable<Control> CommonAccountItems(string host)
    {
        yield return new Separator();
        yield return RepoView.Item(L("＋ アカウントを追加 (ブラウザでログイン)…"), () => LoginInBrowserAsync(host));
        yield return RepoView.Item(L("アカウントの管理 (既定の変更・ログアウト)…"), () => ManageAccountsAsync(this));
    }

    /// <summary>リポジトリで使うアカウントを決める (null = このリポジトリ用の設定を解除して既定を使う)。git の認証のユーザー名も合わせる。</summary>
    private async Task SetRepoAccountAsync(RepoView v, string? user)
    {
        var key = v.Repo.Root.ToLowerInvariant();
        if (user == null) Settings.RepoAccounts.Remove(key);
        else Settings.RepoAccounts[key] = $"{v.RepoAccountHost}/{user}";
        Settings.Save();
        await v.ApplyRepoAccountAsync();
        UpdateAccountButton();
    }

    /// <summary>既定のアカウントを決める。リポジトリ用の設定がないタブに反映する。</summary>
    internal async Task SetDefaultAccountAsync(string host, string user)
    {
        Settings.SetDefaultAccount(host, user);
        Settings.Save();
        UpdateAccountButton();
        foreach (var t in _tabs.ToList())
            if (t.View is { } v) await v.ApplyDefaultAccountAsync();
        _active?.View?.Notify(L($"✓ 既定の GitHub のアカウントを {user} にしました ({host}。リポジトリ用に決めていないリポジトリで使います)"));
    }

    /// <summary>ブラウザでログインして、アカウントの一覧とアイコンを更新する (既定のアカウントは変えない)。</summary>
    internal async Task LoginInBrowserAsync(string host, Window? owner = null)
    {
        // gh はログインしたアカウントを「使用中」にするが、Edamichi の既定はそのまま (先に既定を確定しておく)
        await NormalizeDefaultsAsync();
        await BrowserLoginDialog.ShowAsync(owner ?? this, GhDir, host);
        await AccountsChangedAsync();
    }

    /// <summary>ログイン・ログアウトした: 一覧を読み直して、GitHub の画面も読み直す。</summary>
    internal async Task AccountsChangedAsync()
    {
        await LoadAccountsAsync();
        foreach (var t in _tabs.ToList())
            if (t.View is { } v) await v.OnGitHubAccountChangedAsync();
    }

    internal Task ManageAccountsAsync(Window owner) => AccountsDialog.ShowAsync(this, owner, _active?.View?.RepoAccountHost ?? "github.com", GhDir);
}
