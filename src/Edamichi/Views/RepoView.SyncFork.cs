using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>
/// フォークの同期 (GitHub のページの「Sync fork」と同じ)。フォーク元の更新を、GitHub 上でこのフォークのブランチに取り込む。
/// GitHub 側で完結する操作なので、結果の図は出さない。手元のブランチは変えず、終わったらフェッチしてプルを案内する。
/// </summary>
public partial class RepoView
{
    /// <summary>GitHub のリポジトリの情報 (公開状態を出すときに取得したもの。フォークかどうかもここで分かる)。</summary>
    private GhRepo? _ghRepoInfo;

    /// <summary>このリポジトリが GitHub のフォークか (取得できていなければ false)。</summary>
    private bool IsGitHubFork => _github != null && _ghRepoInfo is { Fork: true, Parent: not null };

    /// <summary>リモート (origin など) がフォークを指しているとき、同期の対象になるブランチ名 (remote/xxx → xxx)。</summary>
    private string? ForkBranchOf(string? remoteBranch) =>
        _github != null && remoteBranch != null && remoteBranch.StartsWith(_github.RemoteName + "/", StringComparison.Ordinal)
            ? remoteBranch[(_github.RemoteName.Length + 1)..]
            : null;

    /// <summary>同期の対象のブランチ: いまのブランチの上流 (このフォークのもの)、なければ既定のブランチ。</summary>
    private string DefaultSyncBranch(GhRepo info) => ForkBranchOf(_refs.Current?.Upstream) ?? info.DefaultBranch;

    /// <summary>比べるフォーク元のブランチ: 既定のブランチはフォーク元の既定のブランチと、それ以外は同じ名前のブランチ (GitHub のページと同じ)。</summary>
    private static string ParentBranchFor(GhRepo info, string branch) => branch == info.DefaultBranch ? info.Parent!.DefaultBranch : branch;

    // ---- ツールバー: リポジトリ名の下にフォーク元と同期ボタン

    /// <summary>ツールバーの同期ボタンで比べたブランチ (いまのブランチが変わったら比べ直す)。</summary>
    private string? _forkBarBranch;
    private int _forkBarGen;

    /// <summary>
    /// ツールバーのフォーク元の表示と同期ボタンを更新する (フォークでなければ隠す)。
    /// フォーク元より遅れているコミットの数をボタンに出す。force: 同じブランチでも比べ直す (GitHub の情報を読み直したとき)。
    /// </summary>
    private async Task UpdateForkBarAsync(bool force = false)
    {
        if (!IsGitHubFork)
        {
            ForkRow.Visibility = Visibility.Collapsed;
            _forkBarBranch = null;
            return;
        }
        var info = _ghRepoInfo!;
        var parent = info.Parent!;
        ForkRow.Visibility = Visibility.Visible;
        ForkParentText.Text = parent.FullName;
        ForkParentText.ToolTip = L($"フォーク元: {parent.FullName}\nクリックでブラウザで開く");
        var branch = DefaultSyncBranch(info);
        if (!force && branch == _forkBarBranch) return;
        _forkBarBranch = branch;
        var parentBranch = ParentBranchFor(info, branch);
        int gen = ++_forkBarGen;
        if (force || SyncForkLabel.Text.Length == 0) SetSyncForkButton(null, branch, parentBranch);
        GhCompare? cmp = null;
        try { cmp = await (await _github!.GetClientAsync()).CompareWithParentAsync(parent.Owner, parentBranch, branch); }
        catch (GitHubException) { /* 比べられなければ数を出さない */ }
        catch (System.Net.Http.HttpRequestException) { }
        if (gen != _forkBarGen) return;   // 待つ間にブランチが変わった
        SetSyncForkButton(cmp, branch, parentBranch);
    }

    /// <summary>同期ボタンの文言と色: 遅れていれば「同期 ↓3」を強調、同じなら薄く。</summary>
    private void SetSyncForkButton(GhCompare? cmp, string branch, string parentBranch)
    {
        var parent = _ghRepoInfo?.Parent?.FullName ?? "";
        SyncForkLabel.Text = cmp is { BehindBy: > 0 } ? L($"同期 ↓{cmp.BehindBy}") : L("同期");
        SyncForkButton.Foreground = (Brush)FindResource(cmp is { BehindBy: 0 } ? "TextDim" : "Accent");
        SyncForkButton.ToolTip = Terms.T(cmp switch
        {
            null => L($"フォーク元 {parent} の {parentBranch} の更新を、このフォークの {branch} に取り込みます (Sync fork)"),
            { BehindBy: 0 } => L($"✓ {branch} には、フォーク元 {parent} の {parentBranch} の更新がすべて入っています"),
            { AheadBy: 0 } => L($"フォーク元 {parent} の {parentBranch} に、{branch} にないコミットが {cmp.BehindBy} 件あります。クリックで取り込みます (Sync fork)"),
            _ => L($"フォーク元 {parent} の {parentBranch} にないコミットが {branch} に {cmp.AheadBy} 件、{branch} にないコミットがフォーク元に {cmp.BehindBy} 件あります。クリックで取り込みます (Sync fork)"),
        });
    }

    private async void OnSyncForkClick(object sender, RoutedEventArgs e) => await SyncForkAsync(null);

    private void OnForkParentClick(object sender, MouseButtonEventArgs e)
    {
        if (_ghRepoInfo?.Parent is { HtmlUrl.Length: > 0 } p) GitHubView.OpenUrl(p.HtmlUrl);
    }

    /// <summary>右クリックメニューに「フォーク元と同期…」を足す (フォークで、対象のブランチがあるときだけ)。</summary>
    private void AddSyncForkItem(ContextMenu menu, string? branch)
    {
        if (!IsGitHubFork || branch == null) return;
        Add(menu, L($"フォーク元 ({_ghRepoInfo!.Parent!.FullName}) と同期…"), () => SyncForkAsync(branch));
    }

    /// <summary>
    /// フォークのブランチにフォーク元の更新を取り込む。branch が null なら、いまのブランチの上流 (このフォークのもの)、なければ既定のブランチ。
    /// </summary>
    public async Task SyncForkAsync(string? branch)
    {
        if (_github == null) return;
        GitHubClient client;
        GhRepo info;
        try
        {
            client = await _github.GetClientAsync();
            info = _ghRepoInfo = await client.GetRepoAsync();
        }
        catch (GitHubException ex) { ReportGitHubError(L("フォークの同期"), ex); return; }
        if (!info.Fork || info.Parent == null)
        {
            MessageDialog.Show(Owner, L("フォークを同期"), L($"{_github.Repo.FullName} はフォークではありません (フォーク元がないので、同期するものがありません)。"));
            return;
        }

        var parent = info.Parent;
        branch ??= DefaultSyncBranch(info);
        var parentBranch = ParentBranchFor(info, branch);

        GhCompare? cmp = null;
        try { cmp = await client.CompareWithParentAsync(parent.Owner, parentBranch, branch); }
        catch (GitHubException) { /* 比べられなくても同期は試せる (件数を出さないだけ) */ }
        if (cmp != null && branch == _forkBarBranch)
        {
            _forkBarGen++;
            SetSyncForkButton(cmp, branch, parentBranch);
        }
        if (cmp is { BehindBy: 0 })
        {
            MessageDialog.Show(Owner, L("フォークを同期"), L($"✓ {_github.Repo.FullName} の {branch} には、フォーク元 {parent.FullName} の {parentBranch} の更新がすべて入っています。"));
            return;
        }

        var remote = _github.RemoteName;
        var d = new PromptDialog(Owner, L("フォークを同期"), L("同期する"), width: 560);
        d.AddText($"{_github.Repo.FullName}  ({_github.Repo.Host})", dim: true);
        d.AddText($"{parent.FullName}:{parentBranch}  →  {_github.Repo.FullName}:{branch}", mono: true);
        d.AddText(cmp switch
        {
            null => L($"フォーク元の {parentBranch} の更新を、GitHub 上でこのフォークの {branch} に取り込みます。"),
            { AheadBy: 0 } => L($"フォーク元の {cmp.BehindBy} 件のコミットを {branch} に取り込みます (fast-forward)。"),
            _ => L($"⚠ このフォークの {branch} にしかないコミットが {cmp.AheadBy} 件あります。フォーク元の {cmp.BehindBy} 件のコミットとあわせて、GitHub 上でマージコミットを作ります。"),
        });
        d.AddText(L($"手元のブランチは変わりません。同期したあとで {remote} をフェッチします。"), dim: true);
        if (!await ShowDialogAsync(d)) return;

        GhSyncForkResult res;
        try { res = await client.SyncForkAsync(branch); }
        catch (GitHubException ex)
        {
            var fixes = new List<(string, Func<Task>)>();
            if (ex.Status == System.Net.HttpStatusCode.Conflict)
                fixes.Add((L("フォーク元をリモートに追加して取り込む…"), () => FetchParentForMergeAsync(parent, parentBranch)));
            else if (ex.Status == System.Net.HttpStatusCode.Unauthorized)
                fixes.Add((L("ターミナルを開く (gh auth login)"), () => { OpenTerminal(); return Task.CompletedTask; }));
            ShowError(L("フォークの同期"), ex.Message, ex.Details, fixes);
            return;
        }

        await RunOp(L("フェッチ"), () => Repo.ExecAsync("fetch", "--prune", remote));
        _ = UpdateForkBarAsync(force: true);
        if (res.MergeType == "none")
        {
            Notify(L($"✓ {branch} はすでにフォーク元と同じでした"));
            return;
        }
        var from = res.BaseBranch is { Length: > 0 } bb ? bb : $"{parent.Owner}:{parentBranch}";
        var msg = L($"✓ フォーク元 {from} の更新を {remote}/{branch} に取り込みました");
        // いまのブランチがこのブランチを追跡していれば、プルで手元にも取り込める
        if (_refs.Current is { } cur && cur.Upstream == $"{remote}/{branch}" && cur.Behind > 0)
            ShowNotice(msg, new() { (L("プル…"), PullAsync) });
        else
            Notify(msg);
    }

    /// <summary>
    /// GitHub 上で同期できないとき (コンフリクト): フォーク元をリモート (upstream) に追加してフェッチし、手元でマージできるようにする。
    /// すでにフォーク元を指すリモートがあれば、それをフェッチする。
    /// </summary>
    private async Task FetchParentForMergeAsync(GhRepo parent, string parentBranch)
    {
        var url = parent.CloneUrl is { Length: > 0 } c ? c : parent.HtmlUrl + ".git";
        string? name = null;
        foreach (var r in await Repo.RemoteUrlsAsync())
            if (GitHubRepoRef.Parse(r.FetchUrl) is { } g && string.Equals(g.FullName, parent.FullName, StringComparison.OrdinalIgnoreCase)) { name = r.Name; break; }
        if (name == null)
        {
            name = "upstream";
            for (int i = 2; _refs.RemoteNames.Contains(name); i++) name = $"upstream{i}";
            if (!await RunOp(L("リモートの設定"), () => Repo.ExecAsync("remote", "add", name, url))) return;
        }
        if (!await RunOp(L("フェッチ"), () => Repo.ExecAsync("fetch", name))) return;
        var rev = $"{name}/{parentBranch}";
        if (_refs.CurrentBranch is { } cur)
            ShowNotice(L($"✓ フォーク元を {name} としてフェッチしました。{rev} を {cur} にマージして、コンフリクトを解決してからプッシュしてください"),
                new() { (L($"'{rev}' を '{cur}' にマージ…"), () => MergeAsync(rev)) });
        else
            Notify(L($"✓ フォーク元を {name} としてフェッチしました"));
    }
}
