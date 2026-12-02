using System.Diagnostics;
using System.IO;
using System.Windows;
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
    private List<SubmoduleInfo> _submodules = new();
    private string _submoduleSig = "";
    /// <summary>サブモジュールのリポジトリ (パス → GitRepo)。コマンドの表示は親と同じステータスバーに出す。</summary>
    private readonly Dictionary<string, GitRepo> _innerRepos = new(StringComparer.Ordinal);
    /// <summary>いま差分を表示しているファイルのリポジトリ (ハンク・行の操作の対象)。</summary>
    private GitRepo? _diffRepo;

    /// <summary>テスト用: サブモジュール (と入れ子のリポジトリ) の一覧。</summary>
    public IReadOnlyList<SubmoduleInfo> SubmodulesForTest => _submodules;

    private async Task<GitRepo?> InnerRepoAsync(string path)
    {
        if (_innerRepos.TryGetValue(path, out var cached)) return cached;
        if (!Repo.IsRepoDir(path)) return null;
        var full = Repo.FullPathOf(path);
        var repo = await GitRepo.OpenAsync(full);
        // 中に .git があってもリポジトリとして開けなければ (壊れているなど)、親を返さないようにする
        if (repo == null || !string.Equals(Path.GetFullPath(repo.Root).TrimEnd('\\', '/'), Path.GetFullPath(full).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return null;
        WireRepoEvents(repo);
        _innerRepos[path] = repo;
        return repo;
    }

    /// <summary>
    /// 親の status から作った一覧に、サブモジュールの行を足す:
    /// 親の status にあるサブモジュールの行 (中の変更・コミットの違いを 1 行にまとめたもの) は、中の変更のファイルと「記録」の行に置き換える。
    /// </summary>
    private async Task<(List<FileItem> Unstaged, List<FileItem> Staged)> ApplySubmodulesAsync(
        List<StatusEntry> status, List<FileItem> unstaged, List<FileItem> staged)
    {
        List<SubmoduleInfo> subs;
        try { subs = await Repo.GetSubmodulesAsync(status); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { subs = new(); }
        if (subs.Count == 0)
        {
            SetSubmodules(subs);
            return (unstaged, staged);
        }
        var replaced = subs.Where(s => s.HasRepo || s.IsNested).Select(s => s.Path).ToHashSet(StringComparer.Ordinal);
        var u = unstaged.Where(f => !replaced.Contains(f.Path.TrimEnd('/'))).ToList();
        var st = staged.Where(f => !replaced.Contains(f.Path.TrimEnd('/'))).ToList();
        foreach (var s in subs)
        {
            if (s.IsNested)
            {
                u.Add(new FileItem
                {
                    Path = s.Path + "/", Status = '?', Special = "nested",
                    Chip = L("Git リポジトリ"),
                    ChipTip = L("中に .git がある、別の Git リポジトリです。親のリポジトリは中のファイルを追跡しません。\n右クリックで、サブモジュールとして登録 / .gitignore に追加 / タブで開く を選べます"),
                    Note = L("未登録"),
                });
                continue;
            }
            if (!s.HasRepo) continue;
            // 親の記録との違い: 未ステージ = 中のコミット ≠ インデックスの記録、ステージ済み = インデックスの記録 ≠ HEAD の記録
            if (s.InnerHead != null && s.IndexSha != null && s.InnerHead != s.IndexSha)
                u.Add(PointerRow(s, staged: false, s.IndexSha, s.InnerHead));
            if (s.IndexSha != null && s.IndexSha != s.HeadSha)
                st.Add(PointerRow(s, staged: true, s.HeadSha, s.IndexSha));
            var inner = await InnerRepoAsync(s.Path);
            if (inner == null) continue;
            var innerStatus = await inner.GetStatusAsync();
            s.InnerChanges = innerStatus.Count;
            foreach (var e in innerStatus)
            {
                if (e.HasUnstaged) u.Add(ModuleRow(FileItem.FromStatus(e, staged: false), s));
                if (e.HasStaged) st.Add(ModuleRow(FileItem.FromStatus(e, staged: true), s));
            }
        }
        SetSubmodules(subs);
        return (u, st);
    }

    private static FileItem ModuleRow(FileItem f, SubmoduleInfo s) => new()
    {
        Path = s.Path + "/" + f.Path,
        OrigPath = f.OrigPath != null ? s.Path + "/" + f.OrigPath : null,
        Status = f.Status, Staged = f.Staged, ConflictCode = f.ConflictCode,
        Module = s.Path,
        Chip = s.DisplayName,
        ChipTip = L($"サブモジュール {s.DisplayName} の中の変更です。ステージ・コミットは {s.DisplayName} のリポジトリに対して行います"),
    };

    private static FileItem PointerRow(SubmoduleInfo s, bool staged, string? from, string? to) => new()
    {
        Path = s.Path, Status = from == null ? 'A' : 'M', Staged = staged, Special = "pointer",
        Chip = L("サブモジュール"),
        ChipTip = staged
            ? L("親のリポジトリに記録する、サブモジュールのコミットです。コミットすると確定します")
            : L("サブモジュールの中のコミットが、親のリポジトリの記録と違います。ステージしてコミットすると、親に新しいコミットを記録します"),
        Note = from == null ? "→ " + SubmoduleInfo.Short(to) : $"{SubmoduleInfo.Short(from)} → {SubmoduleInfo.Short(to)}",
    };

    private void SetSubmodules(List<SubmoduleInfo> subs)
    {
        _submodules = subs;
        foreach (var gone in _innerRepos.Keys.Where(k => !subs.Any(s => s.Path == k)).ToList()) _innerRepos.Remove(gone);
        var sig = string.Join("|", subs.Select(s => $"{s.Path}:{s.State}:{s.InnerChanges}:{s.InnerHead}:{s.InnerBranch}:{s.IndexSha}"));
        if (sig == _submoduleSig) return;
        _submoduleSig = sig;
        BuildSidebar();
    }

    // ================================================================== 差分の欄

    /// <summary>サブモジュールの記録の行・入れ子のリポジトリの行を選んだときの説明。</summary>
    private async Task<string> SubmoduleRowTextAsync(FileItem f)
    {
        var path = f.Path.TrimEnd('/');
        var s = _submodules.FirstOrDefault(x => x.Path == path);
        if (f.IsNested)
            return L($"{path} は別の Git リポジトリです (中に .git があります)。\n親のリポジトリは、このフォルダの中のファイルを追跡しません。\n\n右クリックで次から選べます:\n・サブモジュールとして登録 — 親には「どのリポジトリの、どのコミットを使うか」だけを記録します\n・.gitignore に追加 — 親とは別に管理します\n・タブで開く\n\n「すべてステージ」ではステージしません。");
        if (s == null) return path;
        var (from, to) = f.Staged ? (s.HeadSha, s.IndexSha) : (s.IndexSha, s.InnerHead);
        var fromText = from == null ? L("なし (新しく追加)") : SubmoduleInfo.Short(from);
        var toText = SubmoduleInfo.Short(to) + (!f.Staged && s.InnerBranch != null ? " (" + s.InnerBranch + ")" : "");
        var text = f.Staged
            ? L($"サブモジュール {path} の記録をステージしています。\n親の記録: {fromText} → {toText}")
            : L($"サブモジュール {path} の中のコミットが、親の記録と違います。\n親の記録: {fromText} → 中のコミット: {toText}");
        if (from != null && to != null && await InnerRepoAsync(path) is { } inner)
        {
            var ahead = await inner.LogRangeAsync(from, to);
            var behind = await inner.LogRangeAsync(to, from);
            if (ahead is { Count: > 0 }) text += "\n\n" + L($"増えたコミット ({ahead.Count}):") + "\n" + string.Join("\n", ahead.Select(l => "  " + l));
            if (behind is { Count: > 0 }) text += "\n\n" + L($"記録より前に戻したコミット ({behind.Count}):") + "\n" + string.Join("\n", behind.Select(l => "  " + l));
        }
        text += "\n\n" + (f.Staged
            ? L("コミットすると、親のリポジトリにこのコミットを記録します。")
            : L("ステージしてコミットすると、親のリポジトリにこのコミットを記録します。"));
        return text;
    }

    /// <summary>そのファイルを扱うリポジトリと、そこからのパス (サブモジュールの中ならサブモジュールのリポジトリ)。</summary>
    private async Task<(GitRepo Repo, FileItem File)> RepoForAsync(FileItem f) =>
        f.Module != null && await InnerRepoAsync(f.Module) is { } inner ? (inner, f.ForInner()) : (Repo, f);

    /// <summary>サブモジュールの中のファイルを、サブモジュールごとにまとめて処理する。</summary>
    private async Task ForModulesAsync(IEnumerable<FileItem> files, Func<GitRepo, List<FileItem>, Task> action)
    {
        foreach (var g in files.Where(f => f.Module != null).GroupBy(f => f.Module!))
            if (await InnerRepoAsync(g.Key) is { } r) await action(r, g.Select(f => f.ForInner()).ToList());
    }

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

    private void OpenSubmoduleTab(string path) => OpenRepoRequested?.Invoke(Repo.FullPathOf(path));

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
        Add(menu, L("エクスプローラーで開く"), () => { try { Process.Start("explorer.exe", Repo.FullPathOf(s.Path)); } catch { } return Task.CompletedTask; }, Directory.Exists(Repo.FullPathOf(s.Path)));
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
        var missing = new List<string>();
        foreach (var s in _submodules.Where(s => s.IsRegistered && s.HasRepo && s.HeadSha != null))
            if (await InnerRepoAsync(s.Path) is { } r && !await r.IsOnRemoteAsync(s.HeadSha!))
                missing.Add(L("・") + $"{s.Path} ({SubmoduleInfo.Short(s.HeadSha)})");
        if (missing.Count == 0) return true;
        var list = string.Join("\n", missing);
        return PromptDialog.Confirm(Owner, L("プッシュ"),
            L($"次のサブモジュールで、親に記録したコミットがまだプッシュされていません。\nこのまま親をプッシュすると、ほかの人やほかの PC ではサブモジュールの中身を取得できません。\n先にサブモジュールをタブで開いてプッシュするのがおすすめです。\n\n{list}"),
            L("このままプッシュ"));
    }
}
