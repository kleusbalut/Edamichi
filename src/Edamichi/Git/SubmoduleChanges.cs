namespace Edamichi.Git;

/// <summary>
/// サブモジュールと入れ子のリポジトリを、親のローカル変更の一覧に取り込む (画面に依存しない部分):
/// 中の変更はそのリポジトリの変更として並べ、中のコミットが親の記録と違えば「記録」の行を足す。
/// </summary>
public sealed class SubmoduleChanges
{
    private readonly GitRepo _repo;
    private readonly Action<GitRepo>? _opened;
    private List<SubmoduleInfo> _all = new();
    private string _signature = "";
    /// <summary>サブモジュールのリポジトリ (パス → GitRepo)。</summary>
    private readonly Dictionary<string, GitRepo> _innerRepos = new(StringComparer.Ordinal);

    /// <param name="opened">サブモジュールのリポジトリを初めて開いたとき (コマンドの表示をつなぐなど)。</param>
    public SubmoduleChanges(GitRepo repo, Action<GitRepo>? opened = null) => (_repo, _opened) = (repo, opened);

    /// <summary>サブモジュール (と入れ子のリポジトリ) の一覧。</summary>
    public IReadOnlyList<SubmoduleInfo> All => _all;

    public async Task<GitRepo?> InnerRepoAsync(string path)
    {
        if (_innerRepos.TryGetValue(path, out var cached)) return cached;
        if (!_repo.IsRepoDir(path)) return null;
        var full = _repo.FullPathOf(path);
        var repo = await GitRepo.OpenAsync(full);
        // 中に .git があってもリポジトリとして開けなければ (壊れているなど)、親を返さないようにする
        if (repo == null || !string.Equals(Path.GetFullPath(repo.Root).TrimEnd('\\', '/'), Path.GetFullPath(full).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return null;
        _opened?.Invoke(repo);
        _innerRepos[path] = repo;
        return repo;
    }

    /// <summary>
    /// 親の status から作った一覧に、サブモジュールの行を足す:
    /// 親の status にあるサブモジュールの行 (中の変更・コミットの違いを 1 行にまとめたもの) は、中の変更のファイルと「記録」の行に置き換える。
    /// </summary>
    public async Task<(List<FileItem> Unstaged, List<FileItem> Staged, bool Changed)> ApplyAsync(
        List<StatusEntry> status, List<FileItem> unstaged, List<FileItem> staged)
    {
        List<SubmoduleInfo> subs;
        try { subs = await _repo.GetSubmodulesAsync(status); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { subs = new(); }
        if (subs.Count == 0)
        {
            return (unstaged, staged, Set(subs));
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
        return (u, st, Set(subs));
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

    private bool Set(List<SubmoduleInfo> subs)
    {
        _all = subs;
        foreach (var gone in _innerRepos.Keys.Where(k => !subs.Any(s => s.Path == k)).ToList()) _innerRepos.Remove(gone);
        var sig = string.Join("|", subs.Select(s => $"{s.Path}:{s.State}:{s.InnerChanges}:{s.InnerHead}:{s.InnerBranch}:{s.IndexSha}"));
        if (sig == _signature) return false;
        _signature = sig;
        return true;
    }

    /// <summary>サブモジュールの記録の行・入れ子のリポジトリの行を選んだときの説明。</summary>
    public async Task<string> RowTextAsync(FileItem f)
    {
        var path = f.Path.TrimEnd('/');
        var s = _all.FirstOrDefault(x => x.Path == path);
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
    public async Task<(GitRepo Repo, FileItem File)> RepoForAsync(FileItem f) =>
        f.Module != null && await InnerRepoAsync(f.Module) is { } inner ? (inner, f.ForInner()) : (_repo, f);

    /// <summary>サブモジュールの中のファイルを、サブモジュールごとにまとめて処理する。</summary>
    public async Task ForModulesAsync(IEnumerable<FileItem> files, Func<GitRepo, List<FileItem>, Task> action)
    {
        foreach (var g in files.Where(f => f.Module != null).GroupBy(f => f.Module!))
            if (await InnerRepoAsync(g.Key) is { } r) await action(r, g.Select(f => f.ForInner()).ToList());
    }

    /// <summary>親に記録したのに、サブモジュールのリモートにまだないコミット (表示用の行)。</summary>
    public async Task<List<string>> UnpushedAsync()
    {
        var missing = new List<string>();
        foreach (var s in _all.Where(s => s.IsRegistered && s.HasRepo && s.HeadSha != null))
            if (await InnerRepoAsync(s.Path) is { } r && !await r.IsOnRemoteAsync(s.HeadSha!))
                missing.Add(L("・") + $"{s.Path} ({SubmoduleInfo.Short(s.HeadSha)})");
        return missing;
    }
}
