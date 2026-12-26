using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.Git;
using Edamichi.GitHub;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>
/// GitHub との連携: リポジトリの判定・使うアカウント・プルリクエスト / Issue の作成・PR のブランチの取り出しとコンフリクトの解決・マージのあとの後片付け・ブランチの PR のバッジ。
/// 一覧と詳細の画面は GitHubPanel。
/// </summary>
public sealed partial class RepoView
{
    private readonly GitHubPanel _githubPanel;
    private GitHubService? _github;
    private GhRepo? _ghRepoInfo;
    private Dictionary<string, GhItem> _prByBranch = new();
    private Task _ghDetect = Task.CompletedTask;
    private readonly Border _visibility = new() { IsVisible = false, Margin = new Thickness(6, 0, 0, 0) };

    internal MainWindow Window => _window;
    internal GitHubPanel GitHub => _githubPanel;
    /// <summary>このリポジトリの GitHub のリポジトリ (GitHub でなければ null)。</summary>
    internal GitHubRepoRef? GitHubRepo => _github?.Repo;

    // ---- 判定・アカウント

    /// <summary>GitHub のリポジトリかを調べる (リモートが変わったかもしれないので、読み直すたびに呼ぶ)。同じリポジトリのままなら何もしない。</summary>
    private Task DetectGitHubAsync() => _ghDetect = DetectCoreAsync();

    private async Task DetectCoreAsync()
    {
        var found = await GitHubService.DetectAsync(_repo, _refs.RemoteNames);
        // テストで本物の GitHub に問い合わせない
        if (AppEnv.TestMode && AppEnv.GitHubApiOverride == null) found = null;
        if (_disposed || _github != null && found != null && found.RemoteName == _github.RemoteName && found.Repo.WebUrl == _github.Repo.WebUrl || _github == null && found == null)
        {
            if (!_accountApplied) await UpdateGitCredentialArgsAsync();
            return;
        }
        _github = found;
        _ghRepoInfo = null;
        _prByBranch = new();
        _visibility.IsVisible = false;
        (_navPulls.Count, _navIssues.Count) = (0, 0);
        _ = UpdateForkBarAsync();
        ApplyPrBadges();
        if (found != null) found.PreferredUser = AccountUser;
        await UpdateGitCredentialArgsAsync();
        RebuildNav();
        if (found == null)
        {
            if (CurrentView is NavKind.Pulls or NavKind.Issues) ShowView(NavKind.History);
            return;
        }
        _githubPanel.Configure(found);
        ReloadPullBadges();
    }

    /// <summary>アカウントを決めるホスト (GitHub のリモートがまだないリポジトリは github.com)。</summary>
    internal string RepoAccountHost => _github?.Repo.Host ?? "github.com";

    /// <summary>このリポジトリ用に決めたアカウント (なければ null)。</summary>
    internal string? RepoAccountUser =>
        Program.AppSettings.RepoAccounts.TryGetValue(_repo.Root.ToLowerInvariant(), out var v) && v.Split('/', 2) is [var h, var u]
        && string.Equals(h, RepoAccountHost, StringComparison.OrdinalIgnoreCase) ? u : null;

    /// <summary>このリポジトリで実際に使うアカウント: リポジトリごとの設定 → Edamichi の既定 → null (gh の使用中)。</summary>
    internal string? AccountUser => RepoAccountUser ?? Program.AppSettings.DefaultAccountFor(RepoAccountHost);

    /// <summary>このリポジトリで使うアカウントの、コミットの名前とメール (決められなければ null)。</summary>
    private CommitIdentity? _accountIdentity;
    /// <summary>コミットにアカウントの名前とメールを使っている (false = リポジトリやグローバルの git の設定のまま)。</summary>
    private bool _identityFromAccount, _accountApplied;

    /// <summary>
    /// git の認証と、コミットの名前とメールに、使うアカウントのものを使う (このリポジトリの git に -c で渡す。リポジトリの設定ファイルは変えない)。
    /// リポジトリの git の設定で決めているものは、そちらを優先する。
    /// </summary>
    internal async Task UpdateGitCredentialArgsAsync()
    {
        _accountApplied = true;
        var cred = await GitRepo.DefaultCredentialArgsAsync(_repo.Root, Program.AppSettings.DefaultAccounts);
        var user = AccountUser;
        _accountIdentity = user != null ? await AccountIdentities.ResolveAsync(Program.AppSettings, RepoAccountHost, user) : null;
        var ident = await GitRepo.IdentityArgsAsync(_repo.Root, _accountIdentity, overrideLocal: RepoAccountUser != null);
        _identityFromAccount = ident.Length > 0;
        _repo.ConfigArgs = cred.Concat(ident).ToArray();
        await UpdateCommitAuthorAsync();
    }

    /// <summary>リポジトリ用のアカウントを決めた / 解除した: git の認証のユーザー名も合わせて、GitHub の画面を読み直す。</summary>
    internal async Task ApplyRepoAccountAsync()
    {
        var user = RepoAccountUser;
        if (_github != null) _github.PreferredUser = AccountUser;
        var key = $"credential.https://{RepoAccountHost}.username";
        await GitRunner.RunAsync(_repo.Root, user != null ? new[] { "config", "--local", key, user } : new[] { "config", "--local", "--unset", key });
        await UpdateGitCredentialArgsAsync();
        await OnGitHubAccountChangedAsync();
        Notify(user != null ? L($"✓ {_repo.Name} では GitHub のアカウント {user} を使います (git の認証も {user})")
            : AccountUser is { } d ? L($"✓ {_repo.Name} 用のアカウントの設定を解除しました (既定のアカウント {d} を使います)")
            : L($"✓ {_repo.Name} 用のアカウントの設定を解除しました (既定のアカウントを使います)"));
    }

    /// <summary>既定のアカウントが変わった。</summary>
    /// <param name="reload">false = 同じアカウントのまま既定が確定しただけなので、GitHub の画面は読み直さない</param>
    internal async Task ApplyDefaultAccountAsync(bool reload = true)
    {
        await UpdateGitCredentialArgsAsync();
        if (_github == null || _github.PreferredUser == AccountUser) return;
        _github.PreferredUser = AccountUser;
        if (reload) await OnGitHubAccountChangedAsync();
        else _github.Reset();
    }

    /// <summary>gh を動かすときの環境変数 (このリポジトリで使うアカウント。決まっていなければ null = gh の使用中)。</summary>
    private async Task<IReadOnlyDictionary<string, string>?> GhEnvAsync() =>
        AccountUser is { } u ? await GhAuth.EnvForAsync(_repo.Root, RepoAccountHost, u) : null;

    /// <summary>ログイン・ログアウト・アカウントの切り替え: トークンを取り直して読み直す。</summary>
    internal async Task OnGitHubAccountChangedAsync()
    {
        if (_github == null) return;
        _github.Reset();
        ReloadPullBadges();
        await _githubPanel.OnAccountChangedAsync();
    }

    // ---- 知らせる・移る

    internal void Notify(string text) => ShowNotice(text);
    internal void NotifyWithAction(string text, string button, Func<Task> run) => ShowNotice(text, (button, run));

    internal async void ReportGitHubError(string what, GitHubException ex)
    {
        SetStatus(Terms.T(L($"✗ {what}に失敗しました — {ex.Message.Split('\n')[0]}")));
        var fixes = new List<(string, Func<Task>)>();
        if (ex.Status == System.Net.HttpStatusCode.Unauthorized) fixes.Add((L("GitHub にログイン…"), () => _window.LoginInBrowserAsync(RepoAccountHost)));
        if (IsVisible) await ShowFailureAsync(what, ex.Message, ex.Details ?? "", fixes);
    }

    private Task ShowGitHubAsync(bool pulls)
    {
        if (_github != null) ShowView(pulls ? NavKind.Pulls : NavKind.Issues);
        return Task.CompletedTask;
    }

    /// <summary>PR / Issue を番号で開く (バッジ・通知・戻る / 進むから)。</summary>
    internal async Task OpenGitHubItemAsync(int number, bool pull)
    {
        if (_github == null) return;
        ShowView(pull ? NavKind.Pulls : NavKind.Issues);
        await _githubPanel.OpenNumberAsync(number, pull);
    }

    /// <summary>詳細を開いた (戻る / 進むの履歴)。</summary>
    internal void VisitGitHub(GhItem item)
    {
        var kind = item.IsPull ? NavKind.Pulls : NavKind.Issues;
        if (CurrentView == kind) Visit(kind, item.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    internal bool IsSameRepo(GhItem pr) => string.Equals(pr.Head?.Repo?.FullName, _github?.Repo.FullName, StringComparison.OrdinalIgnoreCase);

    /// <summary>履歴でブランチの先端を選ぶ (手元 → リモートの順に探す。どちらにもなければ、その SHA のコミット)。</summary>
    internal void JumpToBranch(string name, string? sha)
    {
        var at = _refs.Locals.FirstOrDefault(b => b.Name == name)?.Sha ?? _refs.Remotes.FirstOrDefault(b => b.Name == $"{_github?.RemoteName}/{name}")?.Sha ?? sha;
        if (at != null && _commits.Any(c => c.Sha == at)) JumpTo(at);
        else ShowNotice(L($"{name} は手元の履歴にありません。フェッチすると表示できます"), (L("フェッチ"), FetchAsync));
    }

    /// <summary>更新 (F5・ツールバー): git と、GitHub の表示中の画面。</summary>
    internal async Task RefreshEverythingAsync()
    {
        await RefreshAllAsync();
        if (_github == null) return;
        ReloadPullBadges();
        if (CurrentView is NavKind.Pulls or NavKind.Issues) await _githubPanel.RefreshAsync();
    }

    // ---- ブランチの PR のバッジ・件数・公開状態

    internal void ReloadPullBadges()
    {
        _ = Quiet(LoadPullBadgesAsync);
        _ = Quiet(LoadOpenCountsAsync);
        _ = Quiet(LoadRepoInfoAsync);

        // 未ログイン・オフラインなどでは、出さないだけにする
        static async Task Quiet(Func<Task> load)
        {
            try { await load(); }
            catch (Exception ex) when (ex is GitHubException or HttpRequestException or TaskCanceledException) { }
        }
    }

    private async Task LoadPullBadgesAsync()
    {
        if (_github is not { } gh) return;
        var prs = await (await gh.GetClientAsync()).ListPullsAsync("open");
        if (gh != _github) return;
        _prByBranch = prs.Where(p => p.Head != null && IsSameRepo(p)).GroupBy(p => p.Head!.Ref).ToDictionary(g => g.Key, g => g.First());
        BuildBranches();
        ApplyPrBadges();
    }

    private async Task LoadOpenCountsAsync()
    {
        if (_github is not { } gh) return;
        var c = await (await gh.GetClientAsync()).OpenCountsAsync((true, ""), (false, ""));
        if (gh != _github || (_navPulls.Count, _navIssues.Count) == (c[0], c[1])) return;
        (_navPulls.Count, _navIssues.Count) = (c[0], c[1]);
        RebuildNav();
    }

    private async Task LoadRepoInfoAsync()
    {
        if (_github is not { } gh) return;
        var info = await (await gh.GetClientAsync()).GetRepoAsync();
        if (gh != _github) return;
        _ghRepoInfo = info;
        var (icon, text) = info.VisibilityKind switch
        {
            "private" => ("lock", L("非公開 (Private): 招待した人だけが見られます")),
            "internal" => ("org", L("組織内 (Internal): 組織のメンバーだけが見られます")),
            _ => ("web", L("公開 (Public): 誰でも見られます")),
        };
        _visibility.Child = Icons.Create(icon, 12, Palette.TextDim);
        ToolTip.SetTip(_visibility, $"{gh.Repo.FullName}\n{text}");
        _visibility.IsVisible = true;
        await UpdateForkBarAsync(force: true);
    }

    private GhItem? PrForBranch(BranchInfo? b) =>
        b != null && b.Kind != RefKind.Tag && _prByBranch.TryGetValue(b.Kind == RefKind.RemoteBranch ? b.ShortName : b.Name, out var pr) ? pr : null;

    private Border PrBadge(int number, string tip)
    {
        var badge = new Border
        {
            Background = Palette.Accent, CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(0, 0, 4, 0), Height = 17, VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand), Child = new TextBlock { Text = $"PR #{number}", FontSize = 11, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center },
        };
        ToolTip.SetTip(badge, tip);
        badge.PointerPressed += async (_, e) =>
        {
            if (!e.GetCurrentPoint(badge).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            await OpenGitHubItemAsync(number, pull: true);
        };
        return badge;
    }

    private static string PrTip(GhItem pr) => Terms.T(L($"プルリクエスト {pr.NumberText} {pr.Title}\nクリックで開く"));

    /// <summary>コミットのブランチのバッジの後ろに PR の番号を付ける。変わったら true。</summary>
    private bool AddPrBadges(IEnumerable<CommitInfo> commits, RefsSnapshot refs)
    {
        bool changed = false;
        foreach (var c in commits)
        {
            var before = c.Refs.Where(r => r.Kind == RefKind.PullRequest).Select(r => r.Number).ToList();
            c.Refs.RemoveAll(r => r.Kind == RefKind.PullRequest);
            var added = new List<int>();
            for (int i = 0; _prByBranch.Count > 0 && i < c.Refs.Count; i++)
            {
                var r = c.Refs[i];
                if (r.Kind is not (RefKind.LocalBranch or RefKind.RemoteBranch)) continue;
                var name = r.Kind == RefKind.RemoteBranch ? refs.Remotes.FirstOrDefault(b => b.Name == r.Name)?.ShortName ?? r.Name : r.Name;
                if (!_prByBranch.TryGetValue(name, out var pr) || added.Contains(pr.Number)) continue;
                added.Add(pr.Number);
                c.Refs.Insert(++i, new RefBadge(pr.NumberText, RefKind.PullRequest) { Number = pr.Number, ToolTipText = PrTip(pr) });
            }
            changed |= !before.SequenceEqual(added);
        }
        return changed;
    }

    /// <summary>履歴の PR のバッジを付け直す (選択とスクロールの位置は保つ)。</summary>
    private void ApplyPrBadges()
    {
        if (!AddPrBadges(_commits, _refs)) return;
        var (selected, offset) = (_commitList.SelectedItem, _commitList.Scroll?.Offset);
        _commits = _commits.ToList();
        _syncingCommits = true;
        if (Searching) RefreshSearch((selected as CommitInfo)?.Sha);
        else
        {
            _commitList.ItemsSource = _commits;
            _commitList.SelectedItem = selected;
        }
        _syncingCommits = false;
        if (offset is { } o) Dispatcher.UIThread.Post(() => { if (_commitList.Scroll is { } sc) sc.Offset = o; }, DispatcherPriority.Loaded);
    }

    // ---- 作成

    /// <summary>プルリクエストを作成する。タイトルと説明は、取り込み先との差分のコミットから下書きする。</summary>
    internal async Task CreatePullRequestAsync(string? headBranch)
    {
        if (_github is not { } gh) return;
        GitHubClient client;
        GhRepo info;
        try
        {
            client = await gh.GetClientAsync();
            info = await client.GetRepoAsync();
        }
        catch (GitHubException ex) { ReportGitHubError(L("プルリクエストの作成"), ex); return; }

        if ((headBranch ?? _refs.CurrentBranch) is not { } head)
        {
            await Dialog.ShowMessageAsync(_window, Terms.T(L("プルリクエストの作成")), Terms.T(L("ブランチがチェックアウトされていません。")));
            return;
        }
        var remote = gh.RemoteName;
        var bases = _refs.Remotes.Where(r => r.Remote == remote).Select(r => r.ShortName).Distinct().ToList();
        if (!bases.Contains(info.DefaultBranch)) bases.Insert(0, info.DefaultBranch);
        var baseDefault = info.DefaultBranch != head ? info.DefaultBranch : bases.FirstOrDefault(b => b != head) ?? info.DefaultBranch;
        bool NeedPush(string h) => !_refs.Remotes.Any(r => r.Name == $"{remote}/{h}") || (_refs.Locals.FirstOrDefault(l => l.Name == h)?.Ahead ?? 0) > 0;
        var log = await GitRunner.RunAsync(_repo.Root, new[] { "log", "--reverse", "--format=%s", $"{remote}/{baseDefault}..{head}" });
        var subjects = log.Ok ? log.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : Array.Empty<string>();

        var d = new Dialog(Terms.T(L("プルリクエストを作成")), L("作成"), 660);
        d.AddText($"{gh.Repo.FullName}  ({gh.Repo.Host})", dim: true);
        var headBox = d.AddCombo(L("この変更を (head)"), _refs.Locals.Select(l => l.Name).ToList(), head);
        var baseBox = d.AddCombo(L("このブランチへ取り込む (base)"), bases, baseDefault);
        d.AddText(Terms.T(subjects.Length > 0 ? L($"{subjects.Length} 件のコミットが含まれます") : L("⚠ 取り込み先との間にコミットがありません (変更がないとプルリクエストは作れません)")), dim: true);
        var title = d.AddTextBox(L("タイトル"), subjects.Length > 0 ? subjects[^1] : head, null, s => string.IsNullOrWhiteSpace(s) ? L("タイトルを入力してください。") : null);
        d.AddLabel(L("説明"));
        var body = d.AddMarkdown(gh.Repo, subjects.Length > 1 ? L("## 変更内容\n") + string.Join("\n", subjects.Select(s => "- " + s)) : "", 180, document: true);
        var draft = d.AddCheckBox(L("下書き (Draft) として作成する — レビュー依頼はまだ出さない"), false);
        var push = d.AddCheckBox(L($"作成する前に {remote} へプッシュする (-u)"), true);
        string Head() => headBox.SelectedItem as string ?? head;
        void UpdatePush() => push.IsChecked = push.IsVisible = NeedPush(Head());
        headBox.SelectionChanged += (_, _) => UpdatePush();
        UpdatePush();
        if (!await d.ShowAsync(_window)) return;

        var (h, b) = (Head(), baseBox.SelectedItem as string ?? baseDefault);
        if (push.IsChecked == true && !await RunOp(L("プッシュ"), () => _repo.PushAsync(remote, h, true, false))) return;
        try
        {
            await ShowCreatedAsync(await client.CreatePullAsync(title.Text!.Trim(), h, b, body.Text, draft.IsChecked == true));
        }
        catch (GitHubException ex) { ReportGitHubError(L("プルリクエストの作成"), ex); }
    }

    private async Task ShowCreatedAsync(GhItem created)
    {
        ShowView(created.IsPull ? NavKind.Pulls : NavKind.Issues);
        await _githubPanel.ShowCreatedAsync(created);
        ReloadPullBadges();
        ShowNotice(created.IsPull ? L($"✓ プルリクエスト {created.NumberText} を作成しました") : L($"✓ Issue {created.NumberText} を作成しました"), (L("ブラウザで開く"), () => _window.OpenUrlAsync(created.HtmlUrl)));
    }

    internal async Task CreateIssueAsync()
    {
        if (_github is not { } gh) return;
        GitHubClient client;
        try { client = await gh.GetClientAsync(); }
        catch (GitHubException ex) { ReportGitHubError(L("Issue の作成"), ex); return; }

        // Issue テンプレート (.github/ISSUE_TEMPLATE) があれば、GitHub のページと同じく先に選ぶ
        SetStatus(L("Issue テンプレートを確認しています…"));
        var templates = new IssueTemplateSet();
        try
        {
            templates = await client.GetIssueTemplatesAsync();
            SetStatus("");
        }
        catch (GitHubException ex) { SetStatus(L("Issue テンプレートを読み込めませんでした (テンプレートなしで作成します): ") + ex.Message); }
        IssueTemplate? template = null;
        if (!templates.IsEmpty)
        {
            (bool ok, template) = await IssueTemplateUi.ChooseAsync(_window, templates);
            if (!ok) return;
        }

        var d = new Dialog(template != null ? L($"Issue を作成 — {template.Name}") : L("Issue を作成"), L("作成"), template?.IsForm == true ? 720 : 660);
        d.AddText($"{gh.Repo.FullName}  ({gh.Repo.Host})" + (template != null ? L($"   テンプレート: {template.FileName}") : ""), dim: true);
        var title = d.AddTextBox(L("タイトル"), template?.Title ?? "", L("例: ログイン画面でエラーが出る"), s =>
            string.IsNullOrWhiteSpace(s) ? L("タイトルを入力してください。")
            : template is { Title.Length: > 0 } && s.Trim() == template.Title.Trim() ? L("タイトルの続きを入力してください。") : null);
        Func<string> compose;
        if (template?.Form is { } fields)
        {
            // Issue フォーム: 項目ごとの入力欄。本文は GitHub と同じ形式 (### 見出し + 入力) で組み立てる
            var form = new IssueFormEditor(fields);
            d.Add(form.Panel);
            d.AddLink(L("本文をプレビュー"), () => _ = IssueTemplateUi.ShowPreviewAsync(d, form.ComposeBody(), gh.Repo));
            d.AddValidator(form.Validate);
            compose = form.ComposeBody;
        }
        else
        {
            d.AddLabel(L("説明"));
            var body = d.AddMarkdown(gh.Repo, template?.Body ?? "", template != null ? 300 : 220, L("再現手順・期待する動作など (Markdown が使えます)"), document: true);
            compose = () => body.Text;
        }
        var labels = d.AddTextBox(L("ラベル (カンマ区切り・任意)"), string.Join(", ", template?.Labels ?? new()), L("例: bug, enhancement"));
        var assignees = d.AddTextBox(L("担当者 (GitHub のユーザー名、カンマ区切り・任意)"), string.Join(", ", template?.Assignees ?? new()), L("例: hanako"));
        if (!await d.ShowAsync(_window)) return;
        static List<string> Split(string? s) => (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.TrimStart('@')).ToList();
        try { await ShowCreatedAsync(await client.CreateIssueAsync(title.Text!.Trim(), compose(), Split(labels.Text), Split(assignees.Text))); }
        catch (GitHubException ex) { ReportGitHubError(L("Issue の作成"), ex); }
    }

    // ---- PR のブランチの取り出し・コンフリクトの解決

    /// <summary>プルリクエストのブランチを手元に取り出す (同じリポジトリならそのブランチ、フォークなら pr-番号)。</summary>
    internal async Task CheckoutPullRequestAsync(GhItem pr)
    {
        if (pr.Head?.Ref is not { } branch || _github is not { RemoteName: var remote }) return;
        bool ok;
        if (!IsSameRepo(pr))
        {
            var local = $"pr-{pr.Number}";
            ok = await RunOp(L("フェッチ"), () => _repo.ExecAsync("fetch", remote, $"+refs/pull/{pr.Number}/head:refs/edamichi/pr/{pr.Number}"))
                 && (_refs.Locals.Any(l => l.Name == local) ? await UpdateForkBranchAsync(pr, local) : await CheckoutWithConfirmAsync(local, "-b", local, $"refs/edamichi/pr/{pr.Number}"));
        }
        else if (_refs.Locals.Any(l => l.Name == branch)) ok = await CheckoutWithConfirmAsync(branch, branch);
        else ok = await RunOp(L("フェッチ"), () => _repo.ExecAsync("fetch", remote, $"+refs/heads/{branch}:refs/remotes/{remote}/{branch}"))
                  && await CheckoutWithConfirmAsync(branch, "-b", branch, "--track", $"{remote}/{branch}");
        if (ok && _refs.CurrentBranch != null) Notify(L($"✓ {pr.NumberText} のブランチ {_refs.CurrentBranch} をチェックアウトしました"));
    }

    /// <summary>前に取り出したフォークの PR: 切り替えて、手元で足したコミットがなければ最新にする。</summary>
    private async Task<bool> UpdateForkBranchAsync(GhItem pr, string local) =>
        await CheckoutWithConfirmAsync(local, local) && await RunOp(L("プル"), () => _repo.ExecAsync("merge", "--ff-only", $"refs/edamichi/pr/{pr.Number}"));

    /// <summary>コンフリクトを解決中のプルリクエスト (「マージをコミット」のあとにプッシュを案内する)。</summary>
    private GhItem? _prConflict;

    /// <summary>
    /// プルリクエストのコンフリクトを手元で解決する: head に切り替え → 最新の取り込み先を取り込む (マージ) →
    /// ぶつかったファイルを解決して「マージをコミット」→ プッシュ。最初に手順を見せてから始める。
    /// </summary>
    internal async Task ResolvePullConflictsAsync(GhItem pr)
    {
        if (pr.Head == null || pr.Base == null || _github is not { RemoteName: var remote }) return;
        var (head, @base) = (pr.Head.Ref, pr.Base.Ref);
        var title = Terms.T(L($"{pr.NumberText} のコンフリクトを解決"));
        if (!IsSameRepo(pr))
        {
            await Dialog.ShowMessageAsync(_window, title, Terms.T(L($"フォークからのプルリクエストのため、手元から {head} にプッシュできません。作成者に、{@base} を取り込んでコンフリクトを解決してもらってください。")));
            return;
        }
        if (_state != RepoState.Normal)
        {
            await Dialog.ShowMessageAsync(_window, title, Terms.T(L("ほかのマージやリベースが進行中です。先に完了するか中止してください。")));
            ShowView(NavKind.Changes);
            return;
        }
        var d = new Dialog(title, L("始める"), 560);
        d.AddText(Terms.T(L($"{@base} に入った変更と、このプルリクエストの変更が同じ箇所でぶつかっています。手元で次の順に進めると、GitHub でマージできるようになります。")));
        var steps = new[]
        {
            L($"{head} に切り替える"), L($"最新の {remote}/{@base} を取り込む (マージ)"),
            L("ぶつかったファイルごとに使う内容を選んで解決し、「マージをコミット」"), L("プッシュして、プルリクエストを更新する"),
        };
        for (int i = 0; i < steps.Length; i++) d.AddText($"{i + 1}.  {Terms.T(steps[i])}").Margin = new Thickness(8, 0, 0, 6);
        d.AddText(Terms.T(L("1 と 2 は「始める」で自動で行います。途中でやめたくなったら、上部の「中止」で取り込む前の状態に戻せます。")), dim: true).Margin = new Thickness(0, 8, 0, 0);
        if (!await d.ShowAsync(_window)) return;

        if (!await RunOp(L("フェッチ"), () => _repo.ExecAsync("fetch", remote))) return;
        if (_refs.CurrentBranch != head)
        {
            await CheckoutPullRequestAsync(pr);
            if (_refs.CurrentBranch != head) return;   // 切り替えなかった (未コミットの変更で止めた など)
        }
        // 手元のブランチが GitHub より古ければ先に最新にする (古いまま取り込むとプッシュで拒否される)
        if (_refs.Current is { Upstream: not null, Behind: > 0 } && !await RunOp(L("プル"), () => _repo.PullAsync(false, PullFastForward.Only))) return;
        _prConflict = pr;
        bool merged = await RunOp(L("マージ"), () => _repo.MergeAsync($"{remote}/{@base}", MergeMode.Default));
        ShowView(NavKind.Changes);
        if (merged) OfferPullConflictPush(L("手元ではコンフリクトなく取り込めました"));
    }

    /// <summary>コンフリクトを解決したあと: プッシュしてプルリクエストを更新するよう案内する。</summary>
    private void OfferPullConflictPush(string what)
    {
        if (_prConflict is not { } pr || _state != RepoState.Normal) return;
        _prConflict = null;
        if (_refs.CurrentBranch == pr.Head?.Ref)
            ShowNotice(L($"✓ {what}。プッシュすると {pr.NumberText} が更新され、マージできるようになります"), (L("プッシュ"), () => PushAsync(null)));
    }

    // ---- マージのあと

    /// <summary>手元にそのブランチがあるか、今そのブランチにいるか、ほかのワークツリーでチェックアウト中ならその名前とメインかどうか。</summary>
    internal (bool Exists, bool IsCurrent, string? Worktree, bool WorktreeIsMain) LocalBranchState(string name)
    {
        var w = _refs.WorktreeOf(name);
        return (_refs.Locals.Any(l => l.Name == name), _refs.CurrentBranch == name, w?.Name, w?.IsMain == true);
    }

    /// <summary>
    /// プルリクエストをマージしたあと: リモートの状態を取り込み (fetch --prune)、選んだ後片付けをする
    /// (取り込み先に切り替えて最新にする・手元のブランチを削除する)。選んでいなければ、ボタンで提案する。
    /// </summary>
    internal async Task AfterPullRequestMergedAsync(GhItem pr, string methodLabel, string? deleteNote, bool checkoutBase, bool deleteLocal)
    {
        await RunOp(L("フェッチ"), () => _repo.ExecAsync("fetch", "--prune", _github!.RemoteName));
        ReloadPullBadges();
        var (head, @base) = (pr.Head?.Ref, pr.Base?.Ref);
        bool same = IsSameRepo(pr) && head != null;
        deleteLocal &= same;
        if (deleteLocal && _refs.CurrentBranch == head) checkoutBase = true;   // 今いるブランチは消せない
        var done = L($"✓ {pr.NumberText} を {@base} にマージしました ({methodLabel})") + (deleteNote != null ? L(" ・ ") + deleteNote : "");
        if (checkoutBase && @base != null && !await SwitchToBaseAsync(@base)) return;
        if (deleteLocal && await DeleteMergedLocalAsync(pr) is { } note) done += L(" ・ ") + note;
        if (checkoutBase || deleteLocal) { ShowNotice(done); return; }
        if (same && _refs.CurrentBranch == head && @base != null)
            ShowNotice(done, (L($"{@base} に切り替えて最新にする"), async () => { if (await SwitchToBaseAsync(@base)) ShowNotice(L($"✓ {@base} に切り替えて最新にしました"), DeleteMergedAction(pr)); }));
        else ShowNotice(done, DeleteMergedAction(pr));
    }

    /// <summary>「手元の … を削除」のボタン (消しても失うものがないときだけ)。</summary>
    private (string, Func<Task>)[] DeleteMergedAction(GhItem pr)
    {
        if (!IsSameRepo(pr) || pr.Head?.Ref is not { } head || _refs.CurrentBranch == head || _refs.Locals.FirstOrDefault(l => l.Name == head)?.Sha != pr.Head.Sha) return Array.Empty<(string, Func<Task>)>();
        var label = _refs.WorktreeOf(head) is { IsMain: false } wt ? L($"手元の {head} とワークツリー {wt.Name} を削除") : L($"手元の {head} を削除");
        return new[] { (label, (Func<Task>)(async () => { if (await DeleteMergedLocalAsync(pr) is { } note) ShowNotice(note); })) };
    }

    private async Task<bool> SwitchToBaseAsync(string name)
    {
        if (_refs.CurrentBranch != name && !(_refs.Locals.Any(l => l.Name == name)
                ? await CheckoutWithConfirmAsync(name, name)
                : await CheckoutWithConfirmAsync(name, "-b", name, "--track", $"{_github!.RemoteName}/{name}"))) return false;
        return _refs.Current?.Upstream == null || await RunOp(L("プル"), () => _repo.PullAsync(false, PullFastForward.Only));
    }

    /// <summary>
    /// マージした PR の手元のブランチを削除する (スカッシュでは -d が通らないので -D)。ほかのワークツリーでチェックアウト中なら、そのワークツリーも削除する。
    /// 手元にだけあるコミットや、ワークツリーにコミットしていない変更があれば、失わないように残す。結果の一言を返す。
    /// </summary>
    private async Task<string?> DeleteMergedLocalAsync(GhItem pr)
    {
        if (pr.Head?.Ref is not { } h || _refs.Locals.FirstOrDefault(l => l.Name == h) is not { } local) return null;
        if (_refs.CurrentBranch == h) return L($"手元の {h} は今いるブランチのため残しました");
        if (!await GitRepo.IsContainedInAsync(_repo.Root, local.Sha, pr.Head.Sha)) return L($"手元の {h} にはプルリクエストにないコミットがあるため残しました");
        if (_refs.WorktreeOf(h) is not { } wt)
            return await RunOp(L("ブランチを削除"), () => _repo.DeleteBranchAsync(h, force: true)) ? L($"手元の {h} を削除しました") : null;
        if (wt.IsMain) return L($"手元の {h} はメインのワークツリーでチェックアウト中のため残しました");
        if (wt.IsLocked) return L($"ワークツリー {wt.Name} はロックされているため、{h} とワークツリーを残しました");
        bool exists = !wt.IsPrunable && Directory.Exists(wt.Path);
        if (exists)
        {
            var st = await GitRunner.RunAsync(wt.Path, new[] { "status", "--porcelain" });
            if (!st.Ok || st.Stdout.Trim().Length > 0) return L($"ワークツリー {wt.Name} にコミットしていない変更 (未追跡のファイルを含む) があるため、{h} とワークツリーを残しました");
        }
        _window.CloseRepo(wt.Path);
        return await RunOp(L("ワークツリーを削除"), async () =>
        {
            if (exists) await _repo.RemoveWorktreeAsync(wt.Path, false);
            else await _repo.PruneWorktreesAsync();
            await _repo.DeleteBranchAsync(h, force: true);
        }) ? L($"手元の {h} とワークツリー {wt.Name} を削除しました") : null;
    }

    // ---- コミットのファイルのページ・リポジトリのページ

    private IEnumerable<Control> GitHubFileItems(FileItem f)
    {
        if (_github == null || _detail is not { } detail || detail.Files.All(x => x.Path != f.Path)) yield break;
        yield return Item(L("GitHub の URL をコピー"), () => GitHubFileAsync(detail, f, open: false));
        yield return Item(L("GitHub で開く"), () => GitHubFileAsync(detail, f, open: true));
    }

    private async Task GitHubFileAsync(CommitDetail detail, FileItem f, bool open)
    {
        // 削除されたファイルは、親のコミットの内容
        var sha = f.Status == 'D' && detail.Parents.Length > 0 ? detail.Parents[0] : detail.Sha;
        var url = _github!.Repo.FileUrl(sha, f.Status == 'D' ? f.OrigPath ?? f.Path : f.Path);
        if (open) await _window.OpenUrlAsync(url);
        else await CopyAsync(url);
        if (!await _repo.IsOnRemoteAsync(sha)) ShowNotice(L("このコミットはまだプッシュされていないため、GitHub では表示できません (プッシュ後に開けます)") + (open ? "" : L("。URL はコピーしました")));
        else if (!open) ShowNotice(L("✓ GitHub の URL をコピーしました: ") + url);
    }

    /// <summary>リモートの URL からリポジトリのページを開く。リモートが複数あれば選んでもらう (origin が先頭)。</summary>
    private async Task OpenRemoteWebAsync()
    {
        var pages = new List<(string Remote, string Url)>();
        foreach (var r in (await _repo.RemoteUrlsAsync()).OrderBy(r => r.Name == "origin" ? 0 : 1).ThenBy(r => r.Name, StringComparer.Ordinal))
            if (RemoteUrl.ToWebUrl(r.FetchUrl) is { } url) pages.Add((r.Name, url));
        if (pages.Count == 0)
        {
            ShowNotice(_refs.RemoteNames.Count == 0 ? L("リモートが設定されていません") : L("リモートの URL から、ブラウザで開くページが分かりません"), (L("リモートを設定…"), () => SetupRemoteAsync()));
            return;
        }
        if (pages.Count == 1) { await _window.OpenUrlAsync(pages[0].Url); return; }
        var menu = Menu(pages.Select(p => (Control)Item($"{p.Remote}  —  {p.Url}", () => _window.OpenUrlAsync(p.Url))).ToArray());
        LastMenu = menu;
        menu.Open(_webBtn);
    }
}
