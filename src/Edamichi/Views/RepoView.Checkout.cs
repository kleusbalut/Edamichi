using System.Windows;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// チェックアウト (ブランチの切り替え)。ローカルの変更が切り替え先と重なって切り替えられないときは、
/// エラーにせずにどうするか (スタッシュして切り替え / スタッシュして切り替え先で戻す / 破棄して切り替え) を確認する。
/// </summary>
public partial class RepoView
{
    /// <summary>git の出力が「ローカルの変更があるので切り替えられない」か。</summary>
    public static bool IsBlockedByLocalChanges(string output) =>
        output.Contains("would be overwritten by checkout", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("commit your changes or stash them", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Please move or remove them before you switch branches", StringComparison.OrdinalIgnoreCase);

    /// <summary>出力から、切り替えを止めたファイルの一覧を取り出す (タブで字下げされた行)。</summary>
    public static List<string> BlockingFiles(string output) =>
        output.Replace("\r\n", "\n").Split('\n').Where(l => l.StartsWith('\t')).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct().ToList();

    /// <summary>
    /// チェックアウトする。args は checkout の後ろの引数 (例: ["feature/x"] / ["-b", "x", "--track", "origin/x"])。
    /// ローカルの変更で止められたら、ユーザーに確認してから続ける。
    /// </summary>
    public async Task<bool> CheckoutWithConfirmAsync(string target, params string[] args)
    {
        if (_busy) return false;
        // ほかのワークツリーでチェックアウト中のブランチは切り替えられないので、そのワークツリーを開く
        if (args.Length == 1 && WorktreeOf(args[0]) is { } wt) return OfferOpenWorktree(args[0], wt);
        string? blocked = null;
        bool ok = await RunOp(L("チェックアウト"), async () =>
        {
            try { await Repo.ExecAsync(new[] { "checkout" }.Concat(args).ToArray()); }
            catch (GitException ex) when (IsBlockedByLocalChanges(ex.Result.Message))
            {
                blocked = ex.Result.Message;   // エラーにはしない (下で確認する)
            }
        });
        if (blocked == null) return ok;
        ClearError();
        SetStatus(L($"ローカルの変更があるため '{target}' に切り替えられませんでした"), busy: false);
        return await ResolveBlockedCheckoutAsync(target, args, blocked);
    }

    private async Task<bool> ResolveBlockedCheckoutAsync(string target, string[] args, string output)
    {
        var files = BlockingFiles(output);
        var d = new PromptDialog(Owner, L("チェックアウト"), L("切り替える"), width: 600);
        d.AddText(L($"ローカルの変更が '{target}' の内容と重なるため、このままでは切り替えられません。"));
        if (files.Count > 0)
        {
            var list = d.AddText(string.Join("\n", files.Take(12)) + (files.Count > 12 ? L($"\n… ほか {files.Count - 12} ファイル") : ""), dim: true, mono: true);
            CopyMenu.AttachText(list);
        }
        var choice = d.AddRadios(new (string, string)[]
        {
            (L("スタッシュしてから切り替える"), L("変更をスタッシュに退避してから切り替えます。あとで「スタッシュ適用」で戻せます (おすすめ)")),
            (L("スタッシュして切り替え、切り替え先で戻す"), L("切り替えたあとにスタッシュを取り出します (git stash pop)。重なる部分はコンフリクトになることがあります")),
            (L("変更を破棄して切り替える"), L("ローカルの変更を捨てて切り替えます (git checkout --force)。元に戻せません")),
        }, 0);
        var warn = d.AddText("", dim: false);
        warn.Foreground = (Brush)FindResource("St.Deleted");
        void Update(int m) => warn.Text = m == 2 ? L("⚠ 変更は元に戻せません。必要なものがないか確認してください。") : "";
        foreach (var r in d.LastRadios) { r.Checked += (_, _) => Update(choice()); }
        var cmd = d.AddText("", dim: true, mono: true);
        if (!PromptDialog.ShowCommandPreview) cmd.Visibility = Visibility.Collapsed;   // 実行するコマンドは表示しない
        void UpdateCmd()
        {
            var co = GitRunner.Display(new[] { "checkout" }.Concat(choice() == 2 ? new[] { "--force" } : Array.Empty<string>()).Concat(args).ToList());
            cmd.Text = choice() switch
            {
                0 => "$ git stash push\n$ " + co,
                1 => "$ git stash push\n$ " + co + "\n$ git stash pop",
                _ => "$ " + co,
            };
        }
        foreach (var r in d.LastRadios) { r.Checked += (_, _) => UpdateCmd(); }
        UpdateCmd();
        if (!await ShowDialogAsync(d)) return false;

        int m = choice();
        if (m == 2)
        {
            if (!PromptDialog.Confirm(Owner, L("変更を破棄して切り替える"), L($"ローカルの変更を破棄して '{target}' に切り替えます。元に戻せません。"), L("破棄して切り替える"), danger: true))
                return false;
            return await RunOp(L("チェックアウト"), () => Repo.ExecAsync(new[] { "checkout", "--force" }.Concat(args).ToArray()));
        }
        var from = _refs.CurrentBranch ?? "HEAD";
        // 退避するのは追跡中のファイルの変更と、切り替えを止めている未追跡のファイルだけ (ビルドの出力などは巻き込まない)
        var stashed = await StashBeforeAsync(L($"Edamichi: {from} から {target} への切り替え前の変更"), GitRepo.UntrackedBlockingFiles(output));
        if (stashed == null) return false;
        if (!await RunOp(L("チェックアウト"), () => Repo.ExecAsync(new[] { "checkout" }.Concat(args).ToArray()))) return false;
        if (stashed == false) return true;
        if (m == 1) return await RunOp(L("スタッシュをポップ"), () => Repo.StashPopAsync("stash@{0}"));
        ShowNotice(L($"✓ 変更をスタッシュして '{target}' に切り替えました。戻すときはサイドバーのスタッシュから「適用」"), new());
        return true;
    }

    /// <summary>
    /// 切り替え・プルの前に退避する (追跡中のファイルの変更と、untracked に挙げた未追跡のファイルだけ)。
    /// 戻り値: 作った = true / 退避するものがなかった = false / 失敗した = null。
    /// 失敗してもスタッシュができていたら (使用中のファイルを消せずに途中で止まったなど)、その状態と戻し方を知らせる。
    /// </summary>
    private async Task<bool?> StashBeforeAsync(string message, IReadOnlyCollection<string>? untracked)
    {
        var before = await Repo.StashTopAsync();
        bool created = false;
        if (await RunOp(L("スタッシュ"), async () => created = await Repo.StashForSwitchAsync(message, untracked), full: false))
            return created;
        var after = await Repo.StashTopAsync();
        if (after != null && after != before)
        {
            await RefreshAllAsync();
            MessageDialog.Show(Owner, L("スタッシュ"), L("スタッシュは作成されましたが、途中で止まりました (使用中で消せなかったファイルがあります。実行中のアプリなど)。\n切り替え・プルは行っていません。\n\n退避した内容はサイドバーの「スタッシュ」に残っています。手元のファイルの一部はすでに退避されて、フォルダから消えていることがあります。\nファイルを使っているアプリを閉じてから、スタッシュの中身を確認して戻してください。"));
        }
        return null;
    }

    /// <summary>
    /// コミットのダブルクリック: そのコミットに付いているブランチに切り替える。
    /// ローカルブランチ (複数なら選ぶ) → なければリモートブランチ (追跡するローカルブランチを作る)。ブランチがなければ案内だけ。
    /// </summary>
    private async Task CheckoutCommitBranchAsync(CommitInfo c)
    {
        var locals = c.Refs.Where(r => r.Kind == RefKind.LocalBranch).ToList();
        if (locals.Any(l => l.IsCurrent)) return;   // すでにそのブランチ
        string? name = null;
        if (locals.Count == 1) name = locals[0].Name;
        else if (locals.Count > 1)
        {
            var d = new PromptDialog(Owner, L("チェックアウト"), L("チェックアウト"));
            d.AddText(L("このコミットには複数のブランチがあります。切り替えるブランチを選んでください。"));
            var pick = d.AddRadios(locals.Select(l => (l.Name, "")).ToList(), 0, translate: false);
            if (!await ShowDialogAsync(d)) return;
            name = locals[pick()].Name;
        }
        if (name != null) { await CheckoutWithConfirmAsync(name, name); return; }

        var remote = c.Refs.Where(r => r.Kind == RefKind.RemoteBranch).Select(r => _refs.Remotes.FirstOrDefault(x => x.Name == r.Name)).FirstOrDefault(b => b != null);
        if (remote != null) { await CheckoutRemoteAsync(remote); return; }
        SetStatus(L("このコミットにはブランチがありません (右クリック →「このコミットをチェックアウト (切り離し)」で取り出せます)"), busy: false);
    }
}
