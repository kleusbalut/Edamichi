using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Edamichi.GitHub;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>
/// フォークの同期 (GitHub のページの「Sync fork」と同じ)。フォーク元の更新を、GitHub 上でこのフォークのブランチに取り込む。
/// 手元のブランチは変えず、終わったらフェッチしてプルを案内する。
/// </summary>
public sealed partial class RepoView
{
    private readonly StackPanel _forkRow = new() { Orientation = Orientation.Horizontal, IsVisible = false };
    private Button _forkParent = null!, _syncFork = null!;
    /// <summary>同期ボタンで比べたブランチ (いまのブランチが変わったら比べ直す)。</summary>
    private string? _forkBranch;
    private int _forkGen;

    private void BuildForkRow()
    {
        _forkParent = Palette.LinkButton("", () => { if (_ghRepoInfo?.Parent is { HtmlUrl.Length: > 0 } p) _ = _window.OpenUrlAsync(p.HtmlUrl); });
        _syncFork = Palette.LinkButton("", async () => await SyncForkAsync(null));
        foreach (var b in new[] { _forkParent, _syncFork }) { b.Padding = new Thickness(0, 0, 8, 0); ((TextBlock)b.Content!).FontSize = 11; }
        ((TextBlock)_forkParent.Content!).Foreground = Palette.TextDim;
        ((TextBlock)_forkParent.Content!).MaxWidth = 140;
        ((TextBlock)_forkParent.Content!).TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        _forkRow.Children.Add(new Border { Margin = new Thickness(0, 0, 5, 0), Child = Icons.Create("fork", 10, Palette.TextDim) });
        _forkRow.Children.Add(_forkParent);
        _forkRow.Children.Add(_syncFork);
    }

    private bool IsGitHubFork => _github != null && _ghRepoInfo is { Fork: true, Parent: not null };

    /// <summary>リモートブランチの、同期の対象になる名前 (remote/xxx → xxx。フォークのリモートのものだけ)。</summary>
    private string? ForkBranchOf(string? remoteBranch) =>
        _github != null && remoteBranch?.StartsWith(_github.RemoteName + "/", StringComparison.Ordinal) == true ? remoteBranch[(_github.RemoteName.Length + 1)..] : null;

    /// <summary>同期の対象のブランチ: いまのブランチの上流 (このフォークのもの)、なければ既定のブランチ。</summary>
    private string DefaultSyncBranch(GhRepo info) => ForkBranchOf(_refs.Current?.Upstream) ?? info.DefaultBranch;

    /// <summary>比べるフォーク元のブランチ: 既定のブランチはフォーク元の既定のブランチと、それ以外は同じ名前のブランチ (GitHub のページと同じ)。</summary>
    private static string ParentBranchFor(GhRepo info, string branch) => branch == info.DefaultBranch ? info.Parent!.DefaultBranch : branch;

    /// <summary>フォーク元の表示と同期ボタン (遅れているコミットの数) を更新する。フォークでなければ隠す。</summary>
    private async Task UpdateForkBarAsync(bool force = false)
    {
        _forkRow.IsVisible = IsGitHubFork;
        if (!IsGitHubFork) { _forkBranch = null; return; }
        var (info, parent) = (_ghRepoInfo!, _ghRepoInfo!.Parent!);
        ((TextBlock)_forkParent.Content!).Text = parent.FullName;
        ToolTip.SetTip(_forkParent, L($"フォーク元: {parent.FullName}\nクリックでブラウザで開く"));
        var branch = DefaultSyncBranch(info);
        if (!force && branch == _forkBranch) return;
        _forkBranch = branch;
        int gen = ++_forkGen;
        GhCompare? cmp = null;
        try { cmp = await (await _github!.GetClientAsync()).CompareWithParentAsync(parent.Owner, ParentBranchFor(info, branch), branch); }
        catch (Exception ex) when (ex is GitHubException or HttpRequestException) { /* 比べられなければ数を出さない */ }
        if (gen == _forkGen) SetSyncFork(cmp, parent, branch, ParentBranchFor(info, branch));   // 待つ間にブランチが変わっていなければ
    }

    private void SetSyncFork(GhCompare? cmp, GhRepo parent, string branch, string parentBranch)
    {
        var text = (TextBlock)_syncFork.Content!;
        text.Text = cmp is { BehindBy: > 0 } ? L($"同期 ↓{cmp.BehindBy}") : L("同期");
        text.Foreground = cmp is { BehindBy: 0 } ? Palette.TextDim : Palette.Accent;
        ToolTip.SetTip(_syncFork, Terms.T(cmp switch
        {
            null => L($"フォーク元 {parent.FullName} の {parentBranch} の更新を、このフォークの {branch} に取り込みます (Sync fork)"),
            { BehindBy: 0 } => L($"✓ {branch} には、フォーク元 {parent.FullName} の {parentBranch} の更新がすべて入っています"),
            { AheadBy: 0 } => L($"フォーク元 {parent.FullName} の {parentBranch} に、{branch} にないコミットが {cmp.BehindBy} 件あります。クリックで取り込みます (Sync fork)"),
            _ => L($"フォーク元 {parent.FullName} の {parentBranch} にないコミットが {branch} に {cmp.AheadBy} 件、{branch} にないコミットがフォーク元に {cmp.BehindBy} 件あります。クリックで取り込みます (Sync fork)"),
        }));
    }

    /// <summary>右クリックメニューの「フォーク元と同期…」(フォークで、対象のブランチがあるときだけ)。</summary>
    private IEnumerable<Control> SyncForkItems(string? branch)
    {
        if (IsGitHubFork && branch != null) yield return Item(L($"フォーク元 ({_ghRepoInfo!.Parent!.FullName}) と同期…"), () => SyncForkAsync(branch));
    }

    /// <summary>フォークのブランチにフォーク元の更新を取り込む (branch が null なら、いまのブランチの上流、なければ既定のブランチ)。</summary>
    private async Task SyncForkAsync(string? branch)
    {
        if (_github is not { } gh) return;
        GitHubClient client;
        GhRepo info;
        try
        {
            client = await gh.GetClientAsync();
            info = _ghRepoInfo = await client.GetRepoAsync();
        }
        catch (GitHubException ex) { ReportGitHubError(L("フォークの同期"), ex); return; }
        Task Say(string text) => Dialog.ShowMessageAsync(_window, L("フォークを同期"), Terms.T(text));
        if (!info.Fork || info.Parent is not { } parent)
        {
            await Say(L($"{gh.Repo.FullName} はフォークではありません (フォーク元がないので、同期するものがありません)。"));
            return;
        }
        branch ??= DefaultSyncBranch(info);
        var parentBranch = ParentBranchFor(info, branch);
        GhCompare? cmp = null;
        try { cmp = await client.CompareWithParentAsync(parent.Owner, parentBranch, branch); }
        catch (GitHubException) { /* 比べられなくても同期は試せる (件数を出さないだけ) */ }
        if (cmp is { BehindBy: 0 })
        {
            if (branch == _forkBranch) SetSyncFork(cmp, parent, branch, parentBranch);
            await Say(L($"✓ {gh.Repo.FullName} の {branch} には、フォーク元 {parent.FullName} の {parentBranch} の更新がすべて入っています。"));
            return;
        }

        var remote = gh.RemoteName;
        var d = new Dialog(L("フォークを同期"), L("同期する"));
        d.AddText($"{parent.FullName}:{parentBranch}  →  {gh.Repo.FullName}:{branch}", mono: true);
        d.AddText(Terms.T(cmp switch
        {
            null => L($"フォーク元の {parentBranch} の更新を、GitHub 上でこのフォークの {branch} に取り込みます。"),
            { AheadBy: 0 } => L($"フォーク元の {cmp.BehindBy} 件のコミットを {branch} に取り込みます (fast-forward)。"),
            _ => L($"⚠ このフォークの {branch} にしかないコミットが {cmp.AheadBy} 件あります。フォーク元の {cmp.BehindBy} 件のコミットとあわせて、GitHub 上でマージコミットを作ります。"),
        }));
        d.AddText(Terms.T(L($"手元のブランチは変わりません。同期したあとで {remote} をフェッチします。")), dim: true);
        if (!await d.ShowAsync(_window)) return;

        GhSyncForkResult res;
        try { res = await client.SyncForkAsync(branch); }
        catch (GitHubException ex) when (ex.Status == System.Net.HttpStatusCode.Conflict)
        {
            await ShowFailureAsync(L("フォークの同期"), ex.Message, ex.Details ?? "", new[] { (L("フォーク元をリモートに追加して取り込む…"), (Func<Task>)(() => FetchParentForMergeAsync(parent, parentBranch))) });
            return;
        }
        catch (GitHubException ex) { ReportGitHubError(L("フォークの同期"), ex); return; }

        await RunOp(L("フェッチ"), () => _repo.ExecAsync("fetch", "--prune", remote));
        _ = UpdateForkBarAsync(force: true);
        if (res.MergeType == "none") { Notify(L($"✓ {branch} はすでにフォーク元と同じでした")); return; }
        var from = res.BaseBranch is { Length: > 0 } bb ? bb : $"{parent.Owner}:{parentBranch}";
        // いまのブランチがこのブランチを追跡していれば、プルで手元にも取り込める
        ShowNotice(L($"✓ フォーク元 {from} の更新を {remote}/{branch} に取り込みました"),
            _refs.Current is { Behind: > 0 } cur && cur.Upstream == $"{remote}/{branch}" ? new[] { (L("プル…"), (Func<Task>)PullAsync) } : Array.Empty<(string, Func<Task>)>());
    }

    /// <summary>
    /// GitHub 上で同期できないとき (コンフリクト): フォーク元をリモート (upstream) に追加してフェッチし、手元でマージできるようにする。
    /// すでにフォーク元を指すリモートがあれば、それをフェッチする。
    /// </summary>
    private async Task FetchParentForMergeAsync(GhRepo parent, string parentBranch)
    {
        var name = (await _repo.RemoteUrlsAsync()).Where(r => string.Equals(GitHubRepoRef.Parse(r.FetchUrl)?.FullName, parent.FullName, StringComparison.OrdinalIgnoreCase)).Select(r => r.Name).FirstOrDefault();
        if (name == null)
        {
            name = "upstream";
            for (int i = 2; _refs.RemoteNames.Contains(name); i++) name = $"upstream{i}";
            var url = parent.CloneUrl is { Length: > 0 } c ? c : parent.HtmlUrl + ".git";
            if (!await RunOp(L("リモートの設定"), () => _repo.ExecAsync("remote", "add", name, url))) return;
        }
        if (!await RunOp(L("フェッチ"), () => _repo.ExecAsync("fetch", name))) return;
        var rev = $"{name}/{parentBranch}";
        if (_refs.CurrentBranch is { } cur)
            ShowNotice(L($"✓ フォーク元を {name} としてフェッチしました。{rev} を {cur} にマージして、コンフリクトを解決してからプッシュしてください"), (L($"'{rev}' を '{cur}' にマージ…"), () => IntegrateAsync(rev, rebase: false)));
        else Notify(L($"✓ フォーク元を {name} としてフェッチしました"));
    }
}
