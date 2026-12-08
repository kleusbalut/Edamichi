using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// プルの取り込み元 (上流) が複数設定されているとき (Cannot fast-forward to multiple branches など)。
/// 原因を説明し、取り込むブランチを 1 つ選んでもらって設定を直し、プルし直す。
/// </summary>
public partial class RepoView
{
    /// <summary>いまのブランチの取り込み元を 1 つにするダイアログ。直したら (選べば) プルし直す。</summary>
    private async Task ResolveMultipleUpstreamAsync()
    {
        var branch = _refs.CurrentBranch;
        if (branch == null) return;
        var (remote, refs) = await Repo.GetPullSourcesAsync(branch);
        if (refs.Count < 2)
        {
            MessageDialog.Show(Owner, L("プルの取り込み元"), L("取り込み元はすでに 1 つになっています。もう一度プルしてください。"));
            return;
        }
        var d = BuildMultipleUpstreamDialog(branch, remote, refs, out var selected, out var pullAgain);
        if (!await ShowDialogAsync(d)) return;
        var chosen = refs[selected()];
        if (!await RunOp(L("上流の設定"), () => Repo.SetSinglePullSourceAsync(branch, chosen))) return;
        if (pullAgain()) await PullAsync();
    }

    private PromptDialog BuildMultipleUpstreamDialog(string branch, string remote, List<string> refs, out Func<int> selected, out Func<bool> pullAgain)
    {
        var d = new PromptDialog(Owner, L("プルの取り込み元が複数あります"), L("これを取り込み元にする"), width: 560);
        d.AddText(L($"ブランチ {branch} には、プルで取り込むリモートブランチ (上流) が {refs.Count} つ設定されているため、どれを取り込めばよいか決まらず、プルできません。"));
        d.AddText(L("ほかのツールや git config --add で設定を足したときに起こります。取り込むブランチを 1 つ選んでください。"), dim: true);
        int rec = MultipleUpstream.Recommended(branch, refs);
        var reason = refs[rec] == "refs/heads/" + branch ? L("おすすめ — ブランチと同じ名前です") : L("おすすめ — いま上流として表示しているものです");
        var options = refs.Select((r, i) => (MultipleUpstream.Display(remote, r), i == rec ? Terms.T(reason) : "")).ToList();
        selected = d.AddRadios(options, rec, translate: false);
        var again = d.AddCheckBox(L("設定したあと、もう一度プルする"), true);
        d.AddText(L($"選んだもの以外の取り込み元の設定を消します (git config --replace-all branch.{branch}.merge)。リモートのブランチは消えません。"), dim: true);
        pullAgain = () => again.IsChecked == true;
        return d;
    }

    /// <summary>テスト用: いまのブランチに取り込み元を足して (複数にして)、ダイアログを出す。</summary>
    public async Task ShowMultipleUpstreamForTestAsync(string extraRef)
    {
        var branch = _refs.CurrentBranch;
        if (branch == null) return;
        var (_, refs) = await Repo.GetPullSourcesAsync(branch);
        if (refs.Count == 0) await GitRunner.RunAsync(Repo.Root, new[] { "config", "branch." + branch + ".merge", "refs/heads/" + branch });
        await GitRunner.RunAsync(Repo.Root, new[] { "config", "--add", "branch." + branch + ".merge", extraRef });
        await ResolveMultipleUpstreamAsync();
    }
}
