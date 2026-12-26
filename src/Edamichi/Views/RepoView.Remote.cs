using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// リモートの設定: GitHub CLI (gh) で GitHub にリポジトリを作る / 既存のリポジトリを選ぶ、または URL を指定する。
/// 実行するコマンド (gh repo create / git remote add) はダイアログに表示する。
/// </summary>
public partial class RepoView
{
    private static readonly (string Label, string Desc)[] RemoteModes =
    {
        (L("GitHub に新しいリポジトリを作成"), L("gh repo create で GitHub にリポジトリを作り、リモートに登録します。そのままプッシュもできます")),
        (L("GitHub の既存のリポジトリを使う"), L("自分や所属する組織のリポジトリから選んで、リモートに登録します")),
        (L("URL を指定する"), L("GitHub 以外 (社内の Git サーバーなど) や、URL が分かっているとき")),
    };

    private static readonly (string Key, string Label)[] Visibilities =
    {
        ("private", L("非公開 (Private) — 招待した人だけが見られる")),
        ("public", L("公開 (Public) — 誰でも見られる")),
        ("internal", L("組織内 (Internal) — 組織 (Enterprise) のメンバーが見られる")),
    };

    public async Task SetupRemoteAsync(string? remoteName = null)
    {
        SetStatus(L("GitHub CLI (gh) を確認しています…"), busy: true);
        var ghEnv = await GhEnvAsync("github.com");   // このリポジトリで使うと決めたアカウントがあれば、それで動かす
        var (installed, login, ghError) = await GhCli.StatusAsync(Repo.Root, ghEnv);
        var orgs = login != null ? await GhCli.OrgsAsync(Repo.Root, ghEnv) : new();
        var protocol = login != null ? await GhCli.GitProtocolAsync(Repo.Root) : "https";
        SetStatus("", busy: false);
        bool ghOk = login != null;
        var owners = login != null ? new List<string> { login }.Concat(orgs).ToList() : new List<string>();
        bool hasCommits = _refs.HeadSha != null;
        var branch = _refs.CurrentBranch;

        var d = new PromptDialog(Owner, L("リモートを設定"), L("設定"), width: 640);
        if (!installed)
            d.AddText(L("GitHub CLI (gh) が見つかりません。GitHub にリポジトリを作る・選ぶには https://cli.github.com/ からインストールしてください (URL の指定はそのまま使えます)。"), dim: true);
        else if (!ghOk)
            d.AddText(L("GitHub CLI (gh) にログインしていません。ターミナルで gh auth login を実行してから、もう一度開いてください。") +
                      (ghError is { Length: > 0 } ? $"\n({ghError})" : ""), dim: true);
        else
            d.AddText(L($"GitHub CLI (gh) に {login} でログインしています。"), dim: true);
        // アカウントの切り替え・追加: このダイアログを閉じて管理画面を開き、終わったら開き直す
        bool manage = false;
        var switchLink = new Button
        {
            Content = installed ? L("GitHub のアカウントの管理 (追加・既定の変更)…") : L("GitHub CLI (gh) について…"),
            Style = (Style)FindResource("LinkButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-4, -6, 0, 8),
        };
        switchLink.Click += (_, _) => { manage = true; d.DialogResult = false; };
        if (installed) d.AddElement(switchLink);
        else
        {
            var guideLink = new Button
            {
                Content = L("GitHub CLI (gh) のインストール方法…"),
                Style = (Style)FindResource("LinkButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-4, -6, 0, 8),
            };
            guideLink.Click += (_, _) => SetupGuide.Show(d);
            d.AddElement(guideLink);
        }

        Action<int>? onMode = null;
        var mode = d.AddRadios(RemoteModes, ghOk ? 0 : 2, m => onMode?.Invoke(m));
        if (!ghOk) d.LastRadios[0].IsEnabled = d.LastRadios[1].IsEnabled = false;

        var remote = d.AddTextBox(L("リモート名"), remoteName ?? "origin", null, RefName.Validate);

        // ---- 新しく作る
        ComboBox createOwner = null!, visibility = null!;
        TextBox repoName = null!, description = null!;
        CheckBox push = null!;
        var createGroup = d.AddGroup(() =>
        {
            createOwner = d.AddCombo(L("所有者 (自分または組織)"), owners, login);
            repoName = d.AddTextBox(L("リポジトリ名"), GhCli.SuggestName(Path.GetFileName(Repo.Root.TrimEnd('\\'))), null);
            visibility = d.AddCombo(L("公開範囲"), Visibilities.Select(v => v.Label), Visibilities[0].Label);
            description = d.AddTextBox(L("説明 (任意)"), "", L("例: 社内ツールの設定画面"));
            push = d.AddCheckBox(hasCommits && branch != null ? L($"作成後に {branch} をプッシュする") : L("作成後にプッシュする (まだコミットがないのでできません)"), hasCommits && branch != null);
            push.IsEnabled = hasCommits && branch != null;
        });

        // ---- 既存のものを使う
        ComboBox pickOwner = null!, pickRepo = null!, proto = null!;
        var repos = new List<GhRepoEntry>();
        TextBlock pickNote = null!;
        var pickGroup = d.AddGroup(() =>
        {
            pickOwner = d.AddCombo(L("所有者 (自分または組織)"), owners, login);
            pickRepo = d.AddCombo(L("リポジトリ"), Array.Empty<string>(), null);
            pickNote = d.AddText("", dim: true);
            proto = d.AddCombo(L("接続方法"), new[] { "HTTPS", "SSH" }, protocol == "ssh" ? "SSH" : "HTTPS");
        });

        // ---- URL
        TextBox url = null!;
        var urlGroup = d.AddGroup(() => url = d.AddTextBox("URL", "", L("例: https://github.com/owner/repo.git または git@server:owner/repo.git")));

        var warn = d.AddText("", dim: true);
        warn.Foreground = (Brush)FindResource("St.Modified");
        var cmd = d.AddText("", dim: true, mono: true);
        if (!PromptDialog.ShowCommandPreview) cmd.Visibility = Visibility.Collapsed;   // 実行するコマンドは表示しない

        string RemoteName() => remote.Text.Trim().Length > 0 ? remote.Text.Trim() : "origin";
        string? PickedUrl()
        {
            var e = pickRepo.SelectedIndex >= 0 && pickRepo.SelectedIndex < repos.Count ? repos[pickRepo.SelectedIndex] : null;
            if (e == null) return null;
            return proto.SelectedIndex == 1 ? e.SshUrl : e.Url + ".git";
        }
        List<string> CreateArgs() => GhCli.CreateArgs((string?)createOwner.SelectedItem ?? login ?? "", repoName.Text.Trim(),
            Visibilities[Math.Max(0, visibility.SelectedIndex)].Key, description.Text, RemoteName(), push.IsChecked == true && push.IsEnabled);

        void Update(int m)
        {
            if (cmd == null || remote == null) return;
            PromptDialog.ShowGroup(createGroup, m == 0);
            PromptDialog.ShowGroup(pickGroup, m == 1);
            PromptDialog.ShowGroup(urlGroup, m == 2);
            bool exists = _refs.RemoteNames.Contains(RemoteName());
            warn.Text = exists ? L($"⚠ リモート {RemoteName()} はすでにあります。") + (m == 0 ? L("別の名前にしてください (gh repo create は既存のリモートを置き換えません)。") : L("URL を置き換えます (git remote set-url)。")) : "";
            warn.Visibility = exists ? Visibility.Visible : Visibility.Collapsed;
            var git = exists ? "set-url" : "add";
            cmd.Text = m switch
            {
                0 => "$ " + GhCli.Display(CreateArgs()),
                1 => PickedUrl() is { } u ? "$ " + GitRunner.Display(new[] { "remote", git, RemoteName(), u }) : "",
                _ => url.Text.Trim().Length > 0 ? "$ " + GitRunner.Display(new[] { "remote", git, RemoteName(), url.Text.Trim() }) : "",
            };
            d.OkButton.Content = m == 0 ? L("作成して設定") : L("設定");
        }

        async Task LoadReposAsync()
        {
            if (pickOwner.SelectedItem is not string o) return;
            pickRepo.Items.Clear();
            pickNote.Text = L("読み込んでいます…");
            try
            {
                repos = await GhCli.ReposAsync(Repo.Root, o, ghEnv);
                foreach (var r in repos) pickRepo.Items.Add(r.Name + (r.IsPrivate ? L("  (非公開)") : "") + (string.IsNullOrEmpty(r.Description) ? "" : "  — " + r.Description));
                // フォルダ名と同じ名前があれば選んでおく
                var folder = Path.GetFileName(Repo.Root.TrimEnd('\\'));
                var same = repos.FindIndex(r => string.Equals(r.Name, folder, StringComparison.OrdinalIgnoreCase));
                pickRepo.SelectedIndex = same >= 0 ? same : repos.Count > 0 ? 0 : -1;
                pickNote.Text = repos.Count == 0 ? L($"{o} にはリポジトリがありません") : L($"{repos.Count} 件");
            }
            catch (GitException ex) { pickNote.Text = L("リポジトリの一覧を取得できませんでした: ") + FirstLine(ex.Message); }
            Update(mode());
        }

        onMode = Update;
        remote.TextChanged += (_, _) => Update(mode());
        foreach (var c in new[] { createOwner, visibility, pickRepo, proto }) c.SelectionChanged += (_, _) => Update(mode());
        repoName.TextChanged += (_, _) => Update(mode());
        description.TextChanged += (_, _) => Update(mode());
        url.TextChanged += (_, _) => Update(mode());
        push.Checked += (_, _) => Update(mode());
        push.Unchecked += (_, _) => Update(mode());
        pickOwner.SelectionChanged += async (_, _) => await LoadReposAsync();
        d.AddValidator(() => mode() switch
        {
            0 when !GhCli.IsValidRepoName(repoName.Text.Trim()) => L("リポジトリ名には英数字・ハイフン (-)・アンダースコア (_)・ピリオド (.) が使えます。"),
            0 when _refs.RemoteNames.Contains(RemoteName()) => L($"リモート {RemoteName()} はすでにあります。別の名前にしてください。"),
            1 when PickedUrl() == null => L("リポジトリを選んでください。"),
            2 when url.Text.Trim().Length == 0 => L("URL を入力してください。"),
            _ => null,
        });
        Update(mode());
        if (ghOk) await LoadReposAsync();
        if (!await ShowDialogAsync(d, () => Update(mode())))
        {
            if (manage)
            {
                await ManageGitHubAccountsAsync();
                await SetupRemoteAsync(remoteName);
            }
            return;
        }

        int m = mode();
        var name = RemoteName();
        bool exists = _refs.RemoteNames.Contains(name);
        if (m == 0)
        {
            var args = CreateArgs();
            var full = $"{createOwner.SelectedItem}/{repoName.Text.Trim()}";
            if (!await RunOp(L("GitHub にリポジトリを作成"), async () =>
                {
                    var r = await GhCli.RunAsync(Repo.Root, args, ghEnv);
                    if (!r.Ok) throw new GitException(GhCli.Display(args), r);
                }))
            {
                // リポジトリの作成とリモートの登録はできて、プッシュだけ拒否された (容量の上限など) ときも、GitHub のリポジトリとして扱う
                if (_refs.RemoteNames.Contains(name)) await DetectGitHubAsync();
                return;
            }
            await DetectGitHubAsync();
            var web = $"https://github.com/{full}";
            ShowNotice(L($"✓ GitHub に {full} を作成して {name} に設定しました") + (args.Contains("--push") ? L(" (プッシュ済み)") : ""),
                new() { (L("ブラウザで開く"), () => { GitHubView.OpenUrl(web); return Task.CompletedTask; }) });
            return;
        }
        var target = m == 1 ? PickedUrl()! : url.Text.Trim();
        if (!await RunOp(L("リモートの設定"), () => exists ? Repo.ExecAsync("remote", "set-url", name, target) : Repo.ExecAsync("remote", "add", name, target)))
            return;
        await DetectGitHubAsync();
        var actions = new List<(string, Func<Task>)> { (L("フェッチ"), () => RunOp(L("フェッチ"), () => Repo.ExecAsync("fetch", "--prune", name))) };
        if (hasCommits) actions.Add((L("プッシュ…"), () => PushAsync(null)));
        ShowNotice(L($"✓ リモート {name} を {target} に設定しました"), actions);
    }

    // ================================================================== リモートの管理 (後からの変更)

    /// <summary>
    /// リモートの管理: 登録しているリモートの一覧 (フェッチ / プッシュの URL) と、URL の変更・名前の変更・削除・追加。
    /// URL に含まれるパスワードやトークンは伏せて表示する。
    /// </summary>
    public async Task ManageRemotesAsync()
    {
        var d = new PromptDialog(Owner, L("リモートの管理"), L("閉じる"), width: 680);
        if (d.OkButton.Parent is StackPanel sp && sp.Children.Count > 1) sp.Children.RemoveAt(1);   // キャンセルは不要
        d.AddText(L("このリポジトリが送り先・取得元にしているサーバーです。URL の変更・名前の変更・削除ができます。"), dim: true);
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        d.AddElement(list);
        var add = new Button { Content = L("＋ リモートを追加 (GitHub に作成 / 既存を選ぶ / URL)…"), Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) };
        d.AddElement(add);
        bool reopenSetup = false;
        string? setupFor = null;

        async Task LoadAsync()
        {
            list.Children.Clear();
            var remotes = await Repo.RemoteUrlsAsync();
            if (remotes.Count == 0)
                list.Children.Add(new TextBlock { Text = L("リモートは登録されていません。「リモートを追加」から設定してください。"), Foreground = (Brush)FindResource("TextDim"), Margin = new Thickness(0, 4, 0, 4) });
            foreach (var (name, fetch, push) in remotes) list.Children.Add(Row(name, fetch, push));
        }

        FrameworkElement Row(string name, string fetch, string push)
        {
            var body = new StackPanel();
            var head = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(actions, Dock.Right);
            Button Act(string text, string tip, Func<Task> run, bool danger = false)
            {
                var b = new Button { Content = text, Style = (Style)FindResource(danger ? "LinkButton" : "FlatButton"), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2), ToolTip = tip };
                if (danger) b.Foreground = (Brush)FindResource("St.Deleted");
                b.Click += async (_, _) => { await run(); await LoadAsync(); };
                return b;
            }
            actions.Children.Add(Act(L("編集…"), L("名前・フェッチの URL・プッシュの URL を変更します"), () => EditRemoteAsync(d, name, fetch, push)));
            actions.Children.Add(Act(L("GitHub から選び直す…"), L("GitHub のリポジトリを作る / 選び直して、この URL を置き換えます"),
                () => { reopenSetup = true; setupFor = name; d.DialogResult = false; return Task.CompletedTask; }));
            actions.Children.Add(Act(L("削除…"), L("このリモートの登録を外します (サーバーのリポジトリは消えません)"), () => RemoveRemoteAsync(d, name), danger: true));
            head.Children.Add(actions);
            head.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(head);
            TextBlock UrlLine(string label, string url)
            {
                var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), FontSize = 11.5 };
                t.Inlines.Add(new System.Windows.Documents.Run(label + "  ") { Foreground = (Brush)FindResource("TextDim") });
                t.Inlines.Add(new System.Windows.Documents.Run(GitRepo.MaskUrl(url)) { FontFamily = (FontFamily)FindResource("MonoFont") });
                CopyMenu.Attach(t, () => GitRepo.MaskUrl(url));
                return t;
            }
            body.Children.Add(UrlLine(push == fetch ? "URL" : L("フェッチ"), fetch));
            if (push != fetch) body.Children.Add(UrlLine(L("プッシュ"), push));
            var branches = _refs.Remotes.Count(b => b.Remote == name);
            var tracking = _refs.Locals.Count(b => b.Upstream?.StartsWith(name + "/", StringComparison.Ordinal) == true);
            body.Children.Add(new TextBlock { Text = Terms.T(L($"リモートブランチ {branches} 件 ・ 追跡しているローカルブランチ {tracking} 件")), Foreground = (Brush)FindResource("TextDim"), FontSize = 11, Margin = new Thickness(0, 3, 0, 0) });
            return new Border
            {
                Background = (Brush)FindResource("Bg2"), BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 9), Margin = new Thickness(0, 0, 0, 8), Child = body,
            };
        }

        add.Click += (_, _) => { reopenSetup = true; setupFor = null; d.DialogResult = false; };
        await LoadAsync();
        await ShowDialogAsync(d);
        if (reopenSetup) await SetupRemoteAsync(setupFor);
    }

    /// <summary>リモートの編集: 名前 (git remote rename)・フェッチの URL・別のプッシュ先 (git remote set-url --push)。</summary>
    private async Task EditRemoteAsync(Window owner, string name, string fetch, string push)
    {
        var d = new PromptDialog(owner, L($"リモート {name} を編集"), L("保存"), width: 600);
        var nameBox = d.AddTextBox(L("名前"), name, L("例: origin"), s =>
        {
            s = s.Trim();
            if (RefName.Validate(s) is { } err) return err;
            return s != name && _refs.RemoteNames.Contains(s) ? L($"リモート {s} はすでにあります。") : null;
        });
        var fetchBox = d.AddTextBox(L("URL (フェッチ・プッシュ)"), fetch, L("https://github.com/user/repo.git または git@github.com:user/repo.git"),
            s => string.IsNullOrWhiteSpace(s) ? L("URL を入力してください。") : null);
        var separate = d.AddCheckBox(L("プッシュは別の URL にする"), push != fetch,
            L("取得 (フェッチ) とは別のサーバーに送りたいとき (例: 読み取りは HTTPS、送信は SSH)。git remote set-url --push を使います。"));
        var pushGroup = d.AddGroup(() => d.AddTextBox(L("プッシュの URL"), push != fetch ? push : "", null,
            s => separate.IsChecked == true && string.IsNullOrWhiteSpace(s) ? L("プッシュの URL を入力してください。") : null));
        var pushBox = pushGroup.OfType<TextBox>().First();
        void Upd() => PromptDialog.ShowGroup(pushGroup, separate.IsChecked == true);
        separate.Checked += (_, _) => Upd();
        separate.Unchecked += (_, _) => Upd();
        Upd();
        if (fetch.Contains('@') && System.Text.RegularExpressions.Regex.IsMatch(fetch, @"^\w+://[^/:@]+:[^@/]+@"))
            d.AddText(L("⚠ この URL にはパスワードかトークンが含まれています。Git Credential Manager や gh のログインを使い、URL からは外すのがおすすめです。"), dim: true);
        if (d.ShowDialog() != true) return;

        var newName = nameBox.Text.Trim();
        var newFetch = fetchBox.Text.Trim();
        var newPush = separate.IsChecked == true ? pushBox.Text.Trim() : null;
        await RunOp(L("リモートの変更"), async () =>
        {
            if (newName != name) await Repo.ExecAsync("remote", "rename", name, newName);
            if (newFetch != fetch) await Repo.ExecAsync("remote", "set-url", newName, newFetch);
            if (newPush != null && newPush != push) await Repo.ExecAsync("remote", "set-url", "--push", newName, newPush);
            if (newPush == null && push != fetch)
                await Repo.ExecAsync("config", "--unset-all", $"remote.{newName}.pushurl");
        });
        await DetectGitHubAsync();
    }

    private async Task RemoveRemoteAsync(Window owner, string name)
    {
        var tracking = _refs.Locals.Count(b => b.Upstream?.StartsWith(name + "/", StringComparison.Ordinal) == true);
        var msg = L($"リモート {name} の登録を外します。サーバー上のリポジトリは消えません。\n手元のリモートブランチ ({name}/…) の記録も消え、")
                  + (tracking > 0 ? L($"追跡しているローカルブランチ {tracking} 件は追跡先がなくなります。") : "") + L("\n\nあとで同じ URL を追加し直せば元に戻せます。");
        if (!PromptDialog.Confirm(owner, L("リモートを削除"), msg, L("削除"), danger: true)) return;
        await RunOp(L("リモートを削除"), () => Repo.ExecAsync("remote", "remove", name));
        await DetectGitHubAsync();
    }

    // ---- テスト用
    public Task SetupRemoteForTestAsync() => SetupRemoteAsync();
    public Task ManageRemotesForTestAsync() => ManageRemotesAsync();
}
