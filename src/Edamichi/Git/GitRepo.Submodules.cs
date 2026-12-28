namespace Edamichi.Git;

/// <summary>サブモジュール (と、親に登録していない入れ子のリポジトリ) の状態。</summary>
public enum SubmoduleState
{
    /// <summary>親に登録していない入れ子のリポジトリ (未追跡のフォルダの中に .git がある)。</summary>
    Nested,
    /// <summary>親にコミットの記録はあるが、.gitmodules に登録がない (取得先が分からない、不完全な形)。</summary>
    Unregistered,
    /// <summary>登録はあるが、中身をまだ取得していない (git submodule update --init が必要)。</summary>
    NotCheckedOut,
    /// <summary>中のコミットが、親の記録と違う (中でコミット・チェックアウトした)。</summary>
    Moved,
    /// <summary>中に未コミットの変更がある。</summary>
    Dirty,
    /// <summary>親の記録と同じで、変更もない。</summary>
    Clean,
}

/// <summary>サブモジュール 1 つ (または入れ子のリポジトリ)。パスは親のルートからのパス ("/" 区切り、末尾の / なし)。</summary>
public sealed class SubmoduleInfo
{
    public required string Path { get; init; }
    /// <summary>.gitmodules での名前 (登録がなければ null)。</summary>
    public string? Name { get; init; }
    /// <summary>.gitmodules の URL (登録がなければ null)。</summary>
    public string? Url { get; init; }
    /// <summary>親のインデックスに記録しているコミット (ステージ済みの記録)。</summary>
    public string? IndexSha { get; init; }
    /// <summary>親の HEAD に記録しているコミット (まだコミットしていなければ null)。</summary>
    public string? HeadSha { get; init; }
    /// <summary>親に登録していない入れ子のリポジトリ。</summary>
    public bool IsNested { get; init; }
    /// <summary>中に .git がある (中身を取得済み)。</summary>
    public bool HasRepo { get; init; }
    /// <summary>中のリポジトリの今のコミット。</summary>
    public string? InnerHead { get; init; }
    /// <summary>中のリポジトリの今のブランチ (切り離されていれば null。サブモジュールではふつう)。</summary>
    public string? InnerBranch { get; init; }
    /// <summary>中の変更の数 (呼び出し側で数えて入れる)。</summary>
    public int InnerChanges { get; set; }

    public string DisplayName => System.IO.Path.GetFileName(Path);
    public bool IsRegistered => Name != null;

    public SubmoduleState State =>
        IsNested ? SubmoduleState.Nested
        : !IsRegistered ? SubmoduleState.Unregistered
        : !HasRepo ? SubmoduleState.NotCheckedOut
        : InnerHead != null && IndexSha != null && InnerHead != IndexSha ? SubmoduleState.Moved
        : InnerChanges > 0 ? SubmoduleState.Dirty
        : SubmoduleState.Clean;

    public static string Short(string? sha) => sha is { Length: >= 7 } s ? s[..7] : sha ?? "";

    /// <summary>一覧の行の右に出す状態。</summary>
    public string StateText => State switch
    {
        SubmoduleState.Nested => L("未登録"),
        SubmoduleState.Unregistered => L("登録が不完全"),
        SubmoduleState.NotCheckedOut => L("未取得"),
        SubmoduleState.Moved => L("記録と違うコミット"),
        SubmoduleState.Dirty => L($"変更 {InnerChanges}"),
        _ => "",
    };

    /// <summary>一覧の行の説明。</summary>
    public string Tip =>
        Path + (Url != null ? "\n" + Url : "")
        + "\n" + (State switch
        {
            SubmoduleState.Nested => L("親に登録していない、別の Git リポジトリです。右クリックでサブモジュールとして登録できます"),
            SubmoduleState.Unregistered => L("親にコミットの記録はありますが、.gitmodules に登録がありません (ほかの人は中身を取得できません)。右クリックで登録できます"),
            SubmoduleState.NotCheckedOut => L("中身をまだ取得していません。右クリックで取得できます"),
            SubmoduleState.Moved => L($"中のコミット ({Short(InnerHead)}) が、親の記録 ({Short(IndexSha)}) と違います"),
            SubmoduleState.Dirty => L($"中に未コミットの変更が {InnerChanges} 件あります"),
            _ => L("親の記録と同じコミットで、変更はありません"),
        })
        + (HasRepo ? (InnerBranch != null ? L($"\nブランチ: {InnerBranch}") : L("\nブランチなし (コミットを直接チェックアウト中。サブモジュールではふつうです)")) + L("\nダブルクリックでタブで開きます") : "");
}

public sealed partial class GitRepo
{
    /// <summary>
    /// git config -f .gitmodules -z --get-regexp ^submodule\. の出力 ("キー\n値\0" の繰り返し) から、名前 → (パス, URL)。
    /// 名前に "." を含んでもよい (submodule.&lt;名前&gt;.path)。
    /// </summary>
    public static Dictionary<string, (string? Path, string? Url)> ParseGitModules(string output)
    {
        var map = new Dictionary<string, (string? Path, string? Url)>(StringComparer.Ordinal);
        foreach (var rec in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var nl = rec.IndexOf('\n');
            if (nl < 0) continue;
            var key = rec[..nl];
            var value = rec[(nl + 1)..];
            if (!key.StartsWith("submodule.", StringComparison.Ordinal)) continue;
            var dot = key.LastIndexOf('.');
            if (dot <= "submodule.".Length) continue;
            var name = key["submodule.".Length..dot];
            var field = key[(dot + 1)..];
            map.TryGetValue(name, out var cur);
            if (field == "path") map[name] = (value, cur.Url);
            else if (field == "url") map[name] = (cur.Path, value);
        }
        return map;
    }

    /// <summary>
    /// git ls-files -s -z / git ls-tree -z の出力から、サブモジュールの記録 (モード 160000) のパス → コミット。
    /// ls-files は "160000 SHA 0\tパス"、ls-tree は "160000 commit SHA\tパス"。
    /// </summary>
    public static Dictionary<string, string> ParseGitlinks(string output)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rec in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!rec.StartsWith("160000 ", StringComparison.Ordinal)) continue;
            var tab = rec.IndexOf('\t');
            if (tab < 0) continue;
            var meta = rec[..tab].Split(' ');
            var sha = meta.FirstOrDefault(m => m.Length >= 40 && m.All(Uri.IsHexDigit));
            if (sha != null) map[rec[(tab + 1)..]] = sha;
        }
        return map;
    }

    /// <summary>未追跡のフォルダ ("inner/") のうち、中に .git があるもの (入れ子のリポジトリ)。末尾の / を除いたパス。</summary>
    public List<string> NestedRepoPaths(IEnumerable<StatusEntry> status) =>
        status.Where(e => e.IsUntracked && e.Path.EndsWith('/') && IsRepoDir(e.Path))
              .Select(e => e.Path.TrimEnd('/')).ToList();

    /// <summary>ルートからのパスのフォルダに .git (フォルダ、またはサブモジュールの .git ファイル) があるか。リポジトリの外を指すなら、調べずに false。</summary>
    public bool IsRepoDir(string relPath)
    {
        if (FullPathOf(relPath) is not { } dir) return false;
        var git = System.IO.Path.Combine(dir, ".git");
        return Directory.Exists(git) || File.Exists(git);
    }

    /// <summary>ルートからのパスのフルパス。リポジトリの外を指すなら null (ルートで代用すると、親のリポジトリをサブモジュールとして操作してしまう)。</summary>
    public string? FullPathOf(string relPath) => PathInside(Root, relPath.TrimEnd('/'));

    // インデックスの記録 (ls-files -s) は、インデックスと .gitmodules が変わったときだけ読み直す (大きなリポジトリでも毎回の更新を軽くするため)
    private (DateTime Index, DateTime Modules, Dictionary<string, string> Links)? _gitlinkCache;

    private async Task<Dictionary<string, string>> IndexGitlinksAsync()
    {
        var index = System.IO.Path.Combine(GitDir, "index");
        var mods = System.IO.Path.Combine(Root, ".gitmodules");
        var key = (File.Exists(index) ? File.GetLastWriteTimeUtc(index) : DateTime.MinValue,
                   File.Exists(mods) ? File.GetLastWriteTimeUtc(mods) : DateTime.MinValue);
        if (_gitlinkCache is { } c && c.Index == key.Item1 && c.Modules == key.Item2) return c.Links;
        var r = await QueryAsync("ls-files", "-s", "-z");
        var links = r.Ok ? ParseGitlinks(r.Stdout) : new();
        _gitlinkCache = (key.Item1, key.Item2, links);
        return links;
    }

    /// <summary>
    /// サブモジュールの一覧 (親に記録のあるもの) と、status の未追跡のフォルダのうち入れ子のリポジトリ。
    /// 中のリポジトリの今のコミット・ブランチも読む (中の変更の数は呼び出し側で数える)。
    /// </summary>
    public async Task<List<SubmoduleInfo>> GetSubmodulesAsync(IEnumerable<StatusEntry> status)
    {
        var list = new List<SubmoduleInfo>();
        var links = await IndexGitlinksAsync();
        if (links.Count > 0)
        {
            var modules = File.Exists(System.IO.Path.Combine(Root, ".gitmodules"))
                ? ParseGitModules((await ProbeAsync("config", "-f", ".gitmodules", "-z", "--get-regexp", @"^submodule\.")).Stdout)
                : new();
            var head = new Dictionary<string, string>();
            if ((await ProbeAsync("rev-parse", "-q", "--verify", "HEAD")).Ok)
            {
                var t = await QueryAsync(Concat(new[] { "ls-tree", "-z", "HEAD", "--" }, links.Keys));
                if (t.Ok) head = ParseGitlinks(t.Stdout);
            }
            foreach (var (path, sha) in links.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                var mod = modules.FirstOrDefault(m => m.Value.Path == path);
                list.Add(await ReadInnerAsync(path, new SubmoduleInfo
                {
                    Path = path, Name = mod.Key, Url = mod.Value.Url, IndexSha = sha, HeadSha = head.GetValueOrDefault(path),
                }));
            }
        }
        foreach (var path in NestedRepoPaths(status))
            list.Add(await ReadInnerAsync(path, new SubmoduleInfo { Path = path, IsNested = true }));
        return list;
    }

    private async Task<SubmoduleInfo> ReadInnerAsync(string path, SubmoduleInfo s)
    {
        if (!IsRepoDir(path) || FullPathOf(path) is not { } dir) return s;
        var h = await GitRunner.RunAsync(dir, new[] { "rev-parse", "-q", "--verify", "HEAD" });
        var b = await GitRunner.RunAsync(dir, new[] { "branch", "--show-current" });
        return new SubmoduleInfo
        {
            Path = s.Path, Name = s.Name, Url = s.Url, IndexSha = s.IndexSha, HeadSha = s.HeadSha, IsNested = s.IsNested,
            HasRepo = true,
            InnerHead = h.Ok ? h.Stdout.Trim() : null,
            InnerBranch = b.Ok && b.Stdout.Trim().Length > 0 ? b.Stdout.Trim() : null,
        };
    }

    /// <summary>入れ子のリポジトリ (中身はそのまま) をサブモジュールとして登録する (.gitmodules と記録をステージ)。</summary>
    public Task AddSubmoduleAsync(string url, string path) => ExecAsync("submodule", "add", "--", url, path);

    /// <summary>
    /// 親にコミットの記録だけがあり .gitmodules に登録がないもの (git add で入れてしまった入れ子のリポジトリ) を、
    /// .gitmodules に登録して正しいサブモジュールにする (.gitmodules をステージ)。
    /// </summary>
    public async Task RegisterSubmoduleAsync(string path, string url)
    {
        await ExecAsync("config", "-f", ".gitmodules", $"submodule.{path}.path", path);
        await ExecAsync("config", "-f", ".gitmodules", $"submodule.{path}.url", url);
        await ExecAsync("add", "--", ".gitmodules");
    }

    /// <summary>from から to までのコミット (新しい順、"SHA7 概要")。from..to が空なら空。履歴にないコミットなら null。</summary>
    public async Task<List<string>?> LogRangeAsync(string from, string to, int max = 30)
    {
        var r = await ProbeAsync("log", "--no-decorate", $"--max-count={max}", "--format=%h %s", $"{from}..{to}");
        if (!r.Ok) return null;
        return r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    /// <summary>サブモジュールの中身を取得して、親の記録のコミットにする (git submodule update --init)。</summary>
    public Task UpdateSubmoduleAsync(string path) => ExecAsync("submodule", "update", "--init", "--", path);
}
