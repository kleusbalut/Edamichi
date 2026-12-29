using System.Diagnostics;
using System.Windows.Controls;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// サブモジュールと、入れ子のリポジトリ (親に登録していない、中に .git があるフォルダ):
/// ・ローカル変更の一覧に、サブモジュールの中の変更をそのリポジトリの変更として並べる (ステージ・解除・破棄・コミットはサブモジュールのリポジトリに対して行う)
/// ・中のコミットが親の記録と違えば「サブモジュール」の行を出す (ステージしてコミットすると親に記録する)
/// ・入れ子のリポジトリは「すべてステージ」から外し、サブモジュールとして登録 / .gitignore に追加 / タブで開く を選べる
/// ・サイドバーの「サブモジュール」(状態の一覧)、プッシュの前に、記録したコミットがプッシュ済みかを確かめる
/// </summary>
public partial class RepoView
{
    private SubmoduleChanges? _subs;
    /// <summary>サブモジュールの一覧と、その中の変更の取り込み (Core)。コマンドの表示は親と同じステータスバーに出す。</summary>
    private SubmoduleChanges SubmodulesOf => _subs ??= new SubmoduleChanges(Repo, WireRepoEvents);
    private IReadOnlyList<SubmoduleInfo> _submodules => SubmodulesOf.All;
    /// <summary>いま表示している差分の、リポジトリ (サブモジュールの中のファイルなら、サブモジュール)・ファイル・中身 (ハンク・行の操作の対象)。</summary>
    private (GitRepo Repo, FileItem File, byte[] Bytes)? _shownDiff;

    /// <summary>テスト用: サブモジュール (と入れ子のリポジトリ) の一覧。</summary>
    public IReadOnlyList<SubmoduleInfo> SubmodulesForTest => _submodules;

    private Task<GitRepo?> InnerRepoAsync(string path) => SubmodulesOf.InnerRepoAsync(path);

    /// <summary>親の status から作った一覧に、サブモジュールの行を足す。</summary>
    private async Task<(List<FileItem> Unstaged, List<FileItem> Staged)> ApplySubmodulesAsync(
        List<StatusEntry> status, List<FileItem> unstaged, List<FileItem> staged)
    {
        var r = await SubmodulesOf.ApplyAsync(status, unstaged, staged);
        if (r.Changed) BuildSidebar();
        return (r.Unstaged, r.Staged);
    }

    private Task<string> SubmoduleRowTextAsync(FileItem f) => SubmodulesOf.RowTextAsync(f);
    private Task<(GitRepo Repo, FileItem File)> RepoForAsync(FileItem f) => SubmodulesOf.RepoForAsync(f);
    private Task ForModulesAsync(IEnumerable<FileItem> files, Func<GitRepo, List<FileItem>, Task> action) => SubmodulesOf.ForModulesAsync(files, action);


    /// <summary>サブモジュールの中のコミットを、親の記録としてステージする。</summary>
    private Task StagePointersAsync(IEnumerable<string> paths) =>
        RunOp(L("ステージ"), () => Repo.StageAsync(paths), full: false);

    // ================================================================== 登録・メニュー

    /// <summary>入れ子のリポジトリ、または .gitmodules に登録のないサブモジュールを、サブモジュールとして登録する。</summary>
    public async Task RegisterSubmoduleAsync(string path)
    {
        var s = _submodules.FirstOrDefault(x => x.Path == path);
        if (s == null) return;
        if (s.InnerHead == null)
        {
            MessageDialog.Show(Owner, L("サブモジュールとして登録"), L($"{path} にはまだコミットがありません。\nタブで開いて最初のコミットをしてから登録してください。"));
            return;
        }
        var inner = await InnerRepoAsync(path);
        var remotes = inner != null ? await inner.RemoteUrlsAsync() : new();
        var origin = remotes.FirstOrDefault(r => r.Name == "origin").FetchUrl ?? remotes.FirstOrDefault().FetchUrl;
        var d = new PromptDialog(Owner, L("サブモジュールとして登録"), L("登録"), width: 560);
        d.AddText(L($"{path} を、このリポジトリのサブモジュールとして登録します。\n親のリポジトリには中のファイルではなく「どのリポジトリの、どのコミットを使うか」だけを記録します。.gitmodules と記録をステージするので、コミットすると確定します。"));
        if (origin == null)
            d.AddText(L("このリポジトリにはリモートがありません。ほかの人やほかの PC から中身を取得できるよう、先に GitHub などにプッシュしてから、その URL を入力するのがおすすめです。"), dim: true);
        var url = d.AddTextBox(L("取得先の URL"), origin ?? "", L("例: https://github.com/user/repo"),
            v => string.IsNullOrWhiteSpace(v) ? L("URL を入力してください") : null);
        if (!await ShowDialogAsync(d)) return;
        var u = url.Text.Trim();
        if (await RunOp(L("サブモジュールとして登録"), () => s.IsNested ? Repo.AddSubmoduleAsync(u, path) : Repo.RegisterSubmoduleAsync(path, u), full: false))
            Notify(L($"{path} をサブモジュールとして登録しました。.gitmodules と記録をステージしたので、コミットすると確定します"));
    }

    private void OpenSubmoduleTab(string path)
    {
        if (Repo.FullPathOf(path) is { } full) OpenRepoRequested?.Invoke(full);
    }

    /// <summary>入れ子のリポジトリの行の右クリック。</summary>
    private void BuildNestedMenu(ContextMenu menu, string path)
    {
        Add(menu, L("サブモジュールとして登録…"), () => RegisterSubmoduleAsync(path));
        Add(menu, L(".gitignore に追加 (親とは別に管理)"), () => IgnorePatternsAsync(new() { "/" + path + "/" }, refresh: true));
        menu.Items.Add(new Separator());
        Add(menu, L("タブで開く"), () => { OpenSubmoduleTab(path); return Task.CompletedTask; });
        Add(menu, L("エクスプローラーで表示"), () => RevealInExplorer(path));
        Add(menu, L("パスをコピー"), () => Copy(path));
    }

    /// <summary>サブモジュールの中のファイル・記録の行の右クリックに足すもの。</summary>
    private void AddSubmoduleMenuItems(ContextMenu menu, List<FileItem> files)
    {
        var mods = files.Select(f => f.Module ?? (f.IsPointer ? f.Path : null)).OfType<string>().Distinct().ToList();
        if (mods.Count != 1) return;
        var m = mods[0];
        Add(menu, L($"サブモジュール {Path.GetFileName(m)} をタブで開く"), () => { OpenSubmoduleTab(m); return Task.CompletedTask; });
    }

    // ================================================================== サイドバー

    private SidebarNode? BuildSubmoduleSection(Func<string, bool> match)
    {
        if (_submodules.Count == 0) return null;
        var section = Section(Pick("サブモジュール", "Submodules"), "submodules");
        foreach (var s in _submodules.Where(s => match(s.Path)))
            section.Children.Add(new SidebarNode(s.Path, NodeKind.Submodule, 1, "submodules/" + s.Path) { Submodule = s });
        section.Count = _submodules.Count;
        return section;
    }

    private void AddSubmoduleNodeMenu(ContextMenu menu, SubmoduleInfo s)
    {
        Add(menu, L("タブで開く"), () => { OpenSubmoduleTab(s.Path); return Task.CompletedTask; }, s.HasRepo);
        if (s.State is SubmoduleState.Nested or SubmoduleState.Unregistered)
            Add(menu, L("サブモジュールとして登録…"), () => RegisterSubmoduleAsync(s.Path));
        if (s.State == SubmoduleState.NotCheckedOut)
            Add(menu, L("中身を取得 (submodule update --init)"), () => RunOp(L("サブモジュールの取得"), () => Repo.UpdateSubmoduleAsync(s.Path)));
        if (s.State == SubmoduleState.Moved)
            Add(menu, L("中のコミットを親の記録としてステージ"), () => StagePointersAsync(new[] { s.Path }));
        menu.Items.Add(new Separator());
        Add(menu, L("エクスプローラーで開く"), () => { try { if (Repo.FullPathOf(s.Path) is { } full) Process.Start(ToolPath.Explorer, full); } catch { } return Task.CompletedTask; }, Directory.Exists(Repo.FullPathOf(s.Path)));
        Add(menu, L("パスをコピー"), () => Copy(s.Path));
        if (s.Url != null) Add(menu, L("URL をコピー"), () => Copy(s.Url));
    }

    // ================================================================== プッシュ

    /// <summary>
    /// 親に記録したサブモジュールのコミットが、サブモジュールのリモートにあるか確かめる。
    /// なければ (中でコミットしてプッシュしていない)、ほかの人が取得できないので、このまま親をプッシュするか確かめる。
    /// </summary>
    private async Task<bool> ConfirmSubmodulesPushedAsync()
    {
        var missing = await SubmodulesOf.UnpushedAsync();
        if (missing.Count == 0) return true;
        var list = string.Join("\n", missing);
        return PromptDialog.Confirm(Owner, L("プッシュ"),
            L($"次のサブモジュールで、親に記録したコミットがまだプッシュされていません。\nこのまま親をプッシュすると、ほかの人やほかの PC ではサブモジュールの中身を取得できません。\n先にサブモジュールをタブで開いてプッシュするのがおすすめです。\n\n{list}"),
            L("このままプッシュ"));
    }
}
