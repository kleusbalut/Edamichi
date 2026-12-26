using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Git;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>リモートの設定: GitHub CLI (gh) でリポジトリを作る / 既存のものを選ぶ / URL を指定する、と、登録したリモートの管理。</summary>
public sealed partial class RepoView
{
    private static (string Key, string Label)[] Visibilities => new[]
    {
        ("private", L("非公開 (Private) — 招待した人だけが見られる")),
        ("public", L("公開 (Public) — 誰でも見られる")),
        ("internal", L("組織内 (Internal) — 組織 (Enterprise) のメンバーが見られる")),
    };

    private async Task SetupRemoteAsync(string? remoteName = null)
    {
        SetStatus(L("GitHub CLI (gh) を確認しています…"));
        var env = await GhEnvAsync();
        var (installed, login, ghError) = await GhCli.StatusAsync(_repo.Root, env);
        var owners = login != null ? new[] { login }.Concat(await GhCli.OrgsAsync(_repo.Root, env)).ToList() : new List<string>();
        var protocol = login != null ? await GhCli.GitProtocolAsync(_repo.Root) : "https";
        SetStatus("");
        bool hasCommits = _refs.HeadSha != null;
        var branch = _refs.CurrentBranch;
        var folder = _repo.Name;

        var d = new Dialog(Terms.T(L("リモートを設定")), L("設定"), 640);
        d.AddText(!installed ? L("GitHub CLI (gh) が見つかりません。GitHub にリポジトリを作る・選ぶには https://cli.github.com/ からインストールしてください (URL の指定はそのまま使えます)。")
            : login == null ? L("GitHub CLI (gh) にログインしていません。ターミナルで gh auth login を実行してから、もう一度開いてください。") + (ghError is { Length: > 0 } ? $"\n({ghError})" : "")
            : L($"GitHub CLI (gh) に {login} でログインしています。"), dim: true);
        Action update = () => { };
        int start = login != null ? 0 : 2;
        var mode = d.AddRadios(new[]
        {
            (L("GitHub に新しいリポジトリを作成"), L("gh repo create で GitHub にリポジトリを作り、リモートに登録します。そのままプッシュもできます")),
            (L("GitHub の既存のリポジトリを使う"), L("自分や所属する組織のリポジトリから選んで、リモートに登録します")),
            (L("URL を指定する"), L("GitHub 以外 (社内の Git サーバーなど) や、URL が分かっているとき")),
        }, start, _ => update());
        if (login == null) d.LastRadios[0].IsEnabled = d.LastRadios[1].IsEnabled = false;
        var remote = d.AddTextBox(Terms.T(L("リモート名")), remoteName ?? "origin", null, RefName.Validate);

        ComboBox createOwner = null!, visibility = null!, pickOwner = null!, pickRepo = null!, proto = null!;
        TextBox repoName = null!, description = null!, url = null!;
        CheckBox push = null!;
        TextBlock pickNote = null!;
        var repos = new List<GhRepoEntry>();
        var createGroup = d.AddGroup(() =>
        {
            createOwner = d.AddCombo(L("所有者 (自分または組織)"), owners, login);
            repoName = d.AddTextBox(Terms.T(L("リポジトリ名")), GhCli.SuggestName(folder));
            visibility = d.AddCombo(L("公開範囲"), Visibilities.Select(v => v.Label).ToList(), Visibilities[0].Label);
            description = d.AddTextBox(L("説明 (任意)"), "", L("例: 社内ツールの設定画面"));
            bool canPush = hasCommits && branch != null;
            push = d.AddCheckBox(canPush ? L($"作成後に {branch} をプッシュする") : L("作成後にプッシュする (まだコミットがないのでできません)"), canPush);
            push.IsEnabled = canPush;
        });
        var pickGroup = d.AddGroup(() =>
        {
            pickOwner = d.AddCombo(L("所有者 (自分または組織)"), owners, login);
            pickRepo = d.AddCombo(L("リポジトリ"), Array.Empty<string>(), null);
            pickNote = d.AddText("", dim: true);
            proto = d.AddCombo(L("接続方法"), new[] { "HTTPS", "SSH" }, protocol == "ssh" ? "SSH" : "HTTPS");
        });
        var urlGroup = d.AddGroup(() => url = d.AddTextBox("URL", "", L("例: https://github.com/owner/repo.git または git@server:owner/repo.git")));
        var warn = d.AddText("");
        warn.Foreground = Palette.StModified;

        string RemoteName() => remote.Text?.Trim() is { Length: > 0 } r ? r : "origin";
        string? PickedUrl() => pickRepo.SelectedIndex >= 0 && pickRepo.SelectedIndex < repos.Count ? proto.SelectedIndex == 1 ? repos[pickRepo.SelectedIndex].SshUrl : repos[pickRepo.SelectedIndex].Url + ".git" : null;
        bool Exists() => _refs.RemoteNames.Contains(RemoteName());
        update = () =>
        {
            int m = mode();
            (createGroup.IsVisible, pickGroup.IsVisible, urlGroup.IsVisible) = (m == 0, m == 1, m == 2);
            warn.IsVisible = Exists();
            warn.Text = Terms.T(L($"⚠ リモート {RemoteName()} はすでにあります。") + (m == 0 ? L("別の名前にしてください (gh repo create は既存のリモートを置き換えません)。") : L("URL を置き換えます (git remote set-url)。")));
            d.OkButton.Content = m == 0 ? L("作成して設定") : L("設定");
        };
        async Task LoadReposAsync()
        {
            if (pickOwner.SelectedItem is not string owner) return;
            pickNote.Text = L("読み込んでいます…");
            try
            {
                var list = await GhCli.ReposAsync(_repo.Root, owner, env);
                if (pickOwner.SelectedItem as string != owner) return;
                repos = list;
                pickRepo.ItemsSource = repos.Select(r => r.Name + (r.IsPrivate ? L("  (非公開)") : "") + (string.IsNullOrEmpty(r.Description) ? "" : "  — " + r.Description)).ToList();
                // フォルダ名と同じ名前があれば選んでおく
                pickRepo.SelectedIndex = repos.Count == 0 ? -1 : Math.Max(0, repos.FindIndex(r => string.Equals(r.Name, folder, StringComparison.OrdinalIgnoreCase)));
                pickNote.Text = Terms.T(repos.Count == 0 ? L($"{owner} にはリポジトリがありません") : L($"{repos.Count} 件"));
            }
            catch (GitException ex) { pickNote.Text = Terms.T(L("リポジトリの一覧を取得できませんでした: ")) + ex.Message.Split('\n')[0]; }
        }
        remote.TextChanged += (_, _) => update();
        pickOwner.SelectionChanged += async (_, _) => await LoadReposAsync();
        d.AddValidator(() => mode() switch
        {
            0 when !GhCli.IsValidRepoName(repoName.Text?.Trim() ?? "") => Terms.T(L("リポジトリ名には英数字・ハイフン (-)・アンダースコア (_)・ピリオド (.) が使えます。")),
            0 when Exists() => Terms.T(L($"リモート {RemoteName()} はすでにあります。別の名前にしてください。")),
            1 when PickedUrl() == null => Terms.T(L("リポジトリを選んでください。")),
            2 when string.IsNullOrWhiteSpace(url.Text) => L("URL を入力してください。"),
            _ => null,
        });
        update();
        if (login != null) _ = LoadReposAsync();
        if (!await d.ShowAsync(_window)) return;

        var name = RemoteName();
        if (mode() == 0)
        {
            var args = GhCli.CreateArgs((string?)createOwner.SelectedItem ?? login!, repoName.Text!.Trim(), Visibilities[Math.Max(0, visibility.SelectedIndex)].Key, description.Text, name, push.IsChecked == true && push.IsEnabled);
            var full = $"{createOwner.SelectedItem}/{repoName.Text.Trim()}";
            if (!await RunOp(L("GitHub にリポジトリを作成"), async () =>
                {
                    var r = await GhCli.RunAsync(_repo.Root, args, env);
                    if (!r.Ok) throw new GitException(GhCli.Display(args), r);
                })) return;
            ShowNotice(L($"✓ GitHub に {full} を作成して {name} に設定しました") + (args.Contains("--push") ? L(" (プッシュ済み)") : ""),
                (L("ブラウザで開く"), () => _window.OpenUrlAsync($"https://github.com/{full}")));
            return;
        }
        var target = mode() == 1 ? PickedUrl()! : url.Text!.Trim();
        bool exists = Exists();
        if (!await RunOp(L("リモートの設定"), () => _repo.ExecAsync("remote", exists ? "set-url" : "add", name, target))) return;
        var next = new List<(string, Func<Task>)> { (L("フェッチ"), () => RunOp(L("フェッチ"), () => _repo.ExecAsync("fetch", "--prune", name))) };
        if (hasCommits) next.Add((L("プッシュ…"), () => PushAsync(null)));
        ShowNotice(L($"✓ リモート {name} を {GitRepo.MaskUrl(target)} に設定しました"), next.ToArray());
    }

    /// <summary>登録しているリモートの一覧と、URL の変更・名前の変更・削除・追加。URL に含まれるパスワードやトークンは伏せて表示する。</summary>
    private async Task ManageRemotesAsync()
    {
        var d = new Dialog(Terms.T(L("リモートの管理")), L("閉じる"), 680);
        d.CancelButton.IsVisible = false;
        d.AddText(Terms.T(L("このリポジトリが送り先・取得元にしているサーバーです。URL の変更・名前の変更・削除ができます。")), dim: true);
        var list = d.Add(new StackPanel());
        (bool Open, string? Name) setup = (false, null);
        async Task LoadAsync()
        {
            list.Children.Clear();
            var remotes = await _repo.RemoteUrlsAsync();
            if (remotes.Count == 0) list.Children.Add(new TextBlock { Text = Terms.T(L("リモートは登録されていません。「リモートを追加」から設定してください。")), Foreground = Palette.TextDim, Margin = new Thickness(0, 4) });
            foreach (var (name, fetch, push) in remotes)
            {
                Button Act(string text, Func<Task> run) => Palette.SmallButton(text, async () => { await run(); await LoadAsync(); });
                var actions = new StackPanel
                {
                    Orientation = Orientation.Horizontal, [DockPanel.DockProperty] = Dock.Right,
                    Children =
                    {
                        Act(L("編集…"), () => EditRemoteAsync(d, name, fetch, push)),
                        Palette.SmallButton(L("GitHub から選び直す…"), () => { setup = (true, name); d.Close(true); }),
                        Act(L("削除…"), () => RemoveRemoteAsync(d, name)),
                    },
                };
                TextBlock Url(string label, string value) => new() { Text = label + "  " + GitRepo.MaskUrl(value), FontFamily = Palette.MonoFont, FontSize = 11.5, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
                var body = new StackPanel { Children = { new DockPanel { Children = { actions, Palette.Label(name, 13, Palette.Text, FontWeight.SemiBold) } }, Url(push == fetch ? "URL" : Terms.T(L("フェッチ")), fetch) } };
                if (push != fetch) body.Children.Add(Url(Terms.T(L("プッシュ")), push));
                int branches = _refs.Remotes.Count(b => b.Remote == name), tracking = _refs.Locals.Count(b => b.Upstream?.StartsWith(name + "/", StringComparison.Ordinal) == true);
                body.Children.Add(new TextBlock { Text = Terms.T(L($"リモートブランチ {branches} 件 ・ 追跡しているローカルブランチ {tracking} 件")), Foreground = Palette.TextDim, FontSize = 11, Margin = new Thickness(0, 3, 0, 0) });
                list.Children.Add(new Border { Background = Palette.Bg2, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8), Margin = new Thickness(0, 0, 0, 8), Child = body });
            }
        }
        d.AddLink(L("＋ リモートを追加 (GitHub に作成 / 既存を選ぶ / URL)…"), () => { setup = (true, null); d.Close(true); });
        await LoadAsync();
        await d.ShowAsync(_window);
        if (setup.Open) await SetupRemoteAsync(setup.Name);
    }

    /// <summary>リモートの編集: 名前・フェッチの URL・別のプッシュ先。</summary>
    private async Task EditRemoteAsync(Window owner, string name, string fetch, string push)
    {
        var d = new Dialog(Terms.T(L($"リモート {name} を編集")), L("保存"), 600);
        var nameBox = d.AddTextBox(L("名前"), name, L("例: origin"), s => RefName.Validate(s.Trim()) ?? (s.Trim() != name && _refs.RemoteNames.Contains(s.Trim()) ? Terms.T(L($"リモート {s.Trim()} はすでにあります。")) : null));
        var fetchBox = d.AddTextBox(L("URL (フェッチ・プッシュ)"), fetch, L("https://github.com/user/repo.git または git@github.com:user/repo.git"), s => string.IsNullOrWhiteSpace(s) ? L("URL を入力してください。") : null);
        var separate = d.AddCheckBox(L("プッシュは別の URL にする"), push != fetch);
        TextBox pushBox = null!;
        var group = d.AddGroup(() => pushBox = d.AddTextBox(L("プッシュの URL"), push != fetch ? push : "", null, s => separate.IsChecked == true && string.IsNullOrWhiteSpace(s) ? Terms.T(L("プッシュの URL を入力してください。")) : null));
        group.IsVisible = push != fetch;
        separate.IsCheckedChanged += (_, _) => group.IsVisible = separate.IsChecked == true;
        if (GitRepo.MaskUrl(fetch) != fetch)
            d.AddText(Terms.T(L("⚠ この URL にはパスワードかトークンが含まれています。Git Credential Manager や gh のログインを使い、URL からは外すのがおすすめです。")), dim: true);
        if (!await d.ShowAsync(owner)) return;
        var (newName, newFetch, newPush) = (nameBox.Text!.Trim(), fetchBox.Text!.Trim(), separate.IsChecked == true ? pushBox.Text!.Trim() : null);
        await RunOp(L("リモートの変更"), async () =>
        {
            if (newName != name) await _repo.ExecAsync("remote", "rename", name, newName);
            if (newFetch != fetch) await _repo.ExecAsync("remote", "set-url", newName, newFetch);
            if (newPush != null && newPush != push) await _repo.ExecAsync("remote", "set-url", "--push", newName, newPush);
            if (newPush == null && push != fetch) await _repo.ExecAsync("config", "--unset-all", $"remote.{newName}.pushurl");
        });
    }

    private async Task RemoveRemoteAsync(Window owner, string name)
    {
        int tracking = _refs.Locals.Count(b => b.Upstream?.StartsWith(name + "/", StringComparison.Ordinal) == true);
        var msg = L($"リモート {name} の登録を外します。サーバー上のリポジトリは消えません。\n手元のリモートブランチ ({name}/…) の記録も消え、")
                  + (tracking > 0 ? L($"追跡しているローカルブランチ {tracking} 件は追跡先がなくなります。") : "") + L("\n\nあとで同じ URL を追加し直せば元に戻せます。");
        if (await Dialog.ConfirmAsync(owner, L("リモートを削除"), msg, L("削除"), danger: true)) await RunOp(L("リモートを削除"), () => _repo.ExecAsync("remote", "remove", name));
    }

    /// <summary>gh を動かすときの環境変数 (このリポジトリで使うアカウントを決めてあれば、それで動かす)。</summary>
    private Task<IReadOnlyDictionary<string, string>?> GhEnvAsync() => Task.FromResult<IReadOnlyDictionary<string, string>?>(null);
}
