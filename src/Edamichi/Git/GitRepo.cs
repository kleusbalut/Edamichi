using System.Globalization;
using System.Text;

namespace Edamichi.Git;

/// <summary>1つのリポジトリに対する git 操作。すべて git CLI 経由。</summary>
public sealed partial class GitRepo
{
    public const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";
    private const char US = '\x1f';
    private const char RS = '\x1e';

    private GitRepo(string root, string gitDir)
    {
        Root = root;
        GitDir = gitDir;
    }

    public string Root { get; }
    public string GitDir { get; }

    /// <summary>このリポジトリの git に毎回付ける設定 (-c key=value …)。Edamichi の既定の GitHub のアカウントを git の認証に使うため。</summary>
    public IReadOnlyList<string> ConfigArgs { get; set; } = Array.Empty<string>();
    private string[] WithConfig(string[] args) => ConfigArgs.Count == 0 ? args : ConfigArgs.Concat(args).ToArray();

    /// <summary>
    /// 既定のアカウント (ホスト → ユーザー) を git の認証に使う -c の並び。
    /// リポジトリの git の設定でユーザー名を決めているホストは除く (-c はリポジトリの設定より強いので、上書きしないように)。
    /// </summary>
    public static async Task<string[]> DefaultCredentialArgsAsync(string root, IReadOnlyDictionary<string, string> defaults)
    {
        if (defaults.Count == 0) return Array.Empty<string>();
        var r = await GitRunner.RunAsync(root, new[] { "config", "--local", "--get-regexp", @"^credential\.https://.*\.username$" });
        var local = r.Ok
            ? r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.Split(' ', 2)[0]).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return GitRunner.CredentialArgs(defaults.Where(kv => !local.Contains($"credential.https://{kv.Key}.username")));
    }
    /// <summary>
    /// コミットの名前とメールを git に渡す -c の並び (コミット・マージ・リベース・チェリーピック・スタッシュ・タグなど、Edamichi が動かすすべての git に効く)。
    /// overrideLocal = false (既定のアカウント) のときは、このリポジトリの git の設定に user.email があればそちらを使う (空の並びを返す)。
    /// </summary>
    public static async Task<string[]> IdentityArgsAsync(string root, CommitIdentity? id, bool overrideLocal)
    {
        if (id is not { IsComplete: true }) return Array.Empty<string>();
        if (!overrideLocal && await LocalConfigAsync(root, "user.email") != null) return Array.Empty<string>();
        return id.ConfigArgs();
    }

    /// <summary>手元のコミット localSha が、PR の最後のコミット headSha とその祖先に含まれるか (消しても失うものがないか)。headSha が手元になければ false。</summary>
    public static async Task<bool> IsContainedInAsync(string root, string localSha, string? headSha) =>
        localSha == headSha ||
        (headSha is { Length: > 0 } && (await GitRunner.RunAsync(root, new[] { "merge-base", "--is-ancestor", localSha, headSha })).Ok);

    /// <summary>このリポジトリの git の設定 (--local) の値 (なければ null)。</summary>
    public static async Task<string?> LocalConfigAsync(string root, string key)
    {
        var r = await GitRunner.RunAsync(root, new[] { "config", "--local", "--get", key });
        var v = r.Ok ? r.Stdout.Trim() : "";
        return v.Length > 0 ? v : null;
    }

    /// <summary>git が実際に使う値 (Edamichi が渡す -c を含む。例: user.name)。</summary>
    public async Task<string?> EffectiveConfigAsync(string key)
    {
        var r = await GitRunner.RunAsync(Root, WithConfig(new[] { "config", "--get", key }));
        var v = r.Ok ? r.Stdout.Trim() : "";
        return v.Length > 0 ? v : null;
    }

    public string Name => System.IO.Path.GetFileName(Root.TrimEnd('\\', '/'));

    /// <summary>コマンド開始 (表示用文字列)。</summary>
    public event Action<string>? CommandStarted;
    /// <summary>コマンド終了 (表示用文字列, 結果)。</summary>
    public event Action<string, GitResult>? CommandFinished;

    public static async Task<GitRepo?> OpenAsync(string path)
    {
        path = WslPath.ResolveDrive(path);
        if (!await Task.Run(() => Directory.Exists(path))) return null;   // WSL が止まっていると起動を待つので、UI のスレッドで調べない
        // safe.bareRepository: 中のフォルダが bare リポジトリの形をしていても、そこをリポジトリとして開かない (その設定に書かれたコマンドが動くため)
        var r = await GitRunner.RunAsync(path, new[] { "-c", "safe.bareRepository=explicit", "rev-parse", "--show-toplevel", "--absolute-git-dir" });
        if (!r.Ok) return null;
        var lines = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2) return null;
        var root = WslPath.FromGit(lines[0], path);
        // この設定のない git (2.38 より前) では、見つけた場所の名前が .git でなく、ルートにも .git がなければ、そういうフォルダとみなす
        // (.git という名前のものは、クローンでは届かない。場所を GIT_DIR で渡されているときは、なくてよい)
        if (Environment.GetEnvironmentVariable("GIT_DIR") == null && System.IO.Path.GetFileName(lines[1]) != ".git" && !await Task.Run(() => System.IO.Path.Exists(System.IO.Path.Combine(root, ".git")))) return null;
        return new GitRepo(root, WslPath.FromGit(lines[1], path));
    }

    /// <summary>
    /// WSL の中のフォルダを開けなかった理由。リポジトリではないだけ (初期化を提案してよい) なら null。
    /// WSL の中に git がない・所有者が違うなどのときは、初期化しても直らないので、その説明を返す。
    /// </summary>
    public static async Task<string?> WslOpenErrorAsync(string path)
    {
        path = WslPath.ResolveDrive(path);
        if (WslPath.Parse(path) is not { } wsl) return null;
        var r = await GitRunner.RunAsync(path, new[] { "-c", "safe.bareRepository=explicit", "rev-parse", "--absolute-git-dir" });
        if (CanOfferInit(r)) return null;
        return r.ExitCode == WslGit.NotInstalled
            ? L($"WSL ({wsl.Distro}) の中に git がありません。WSL の中のリポジトリは WSL の git で扱うので、WSL の中にインストールしてください (Ubuntu なら sudo apt install git)。")
            : r.Message;
    }

    /// <summary>
    /// 開けなかったフォルダが、リポジトリではない (か、作業フォルダのない bare リポジトリ) だけか。初期化を提案してよい。
    /// r は rev-parse --absolute-git-dir の結果。
    /// </summary>
    public static bool CanOfferInit(GitResult r) =>
        r.Ok || r.Stderr.Contains("not a git repository (or any", StringComparison.Ordinal)
        || r.Stderr.Contains("cannot use bare repository", StringComparison.Ordinal);

    // ------------------------------------------------------------------ 実行

    public async Task<GitResult> RunAsync(params string[] args) => await RunCoreAsync(args, null, quiet: false);
    private Task<GitResult> QueryAsync(params string[] args) => RunCoreAsync(args, null, quiet: true);

    /// <summary>
    /// コミットの差分用: .gitattributes を、作業フォルダではなくコミット rev から読ませる (git 2.41 から。古い git は無視する)。
    /// Windows では、コミットの中のフォルダの名前が共有フォルダの形 (\\server\share) だと、作業フォルダを探すだけで接続するため。
    /// </summary>
    public static IReadOnlyDictionary<string, string> AttributesFrom(string rev) => new Dictionary<string, string> { ["GIT_ATTR_SOURCE"] = rev };

    /// <summary>
    /// 終了コードで答えが返るコマンド (失敗としてステータスバーに出さない)。
    /// 例: rev-parse --verify (なければ 1)、merge-tree (コンフリクトがあれば 1)、diff --no-index (差分があれば 1)。
    /// </summary>
    private async Task<GitResult> ProbeAsync(params string[] args) => await GitRunner.RunAsync(Root, WithConfig(args));

    /// <summary>コミットがどれかのリモート追跡ブランチに含まれているか (= プッシュ済みか)。</summary>
    /// <summary>リモートの一覧と URL (git remote -v)。PushUrl はフェッチと同じなら同じ値。</summary>
    public async Task<List<(string Name, string FetchUrl, string PushUrl)>> RemoteUrlsAsync()
    {
        var r = await QueryAsync("remote", "-v");
        var map = new Dictionary<string, (string Fetch, string Push)>();
        var order = new List<string>();
        foreach (var line in r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // origin\thttps://github.com/a/b.git (fetch)
            var tab = line.IndexOf('\t');
            var sp = line.LastIndexOf(" (", StringComparison.Ordinal);
            if (tab < 0 || sp < tab) continue;
            var name = line[..tab];
            var url = line[(tab + 1)..sp];
            if (!map.ContainsKey(name)) { map[name] = ("", ""); order.Add(name); }
            var cur = map[name];
            map[name] = line.EndsWith("(push)", StringComparison.Ordinal) ? (cur.Fetch, url) : (url, cur.Push);
        }
        return order.Select(n => (n, map[n].Fetch, map[n].Push.Length > 0 ? map[n].Push : map[n].Fetch)).ToList();
    }

    /// <summary>URL のパスワード・トークン部分を伏せる (https://user:xxxx@host → https://user:••••@host)。表示用。</summary>
    public static string MaskUrl(string url) =>
        System.Text.RegularExpressions.Regex.Replace(url, @"^(\w+://[^/:@]+:)[^@/]+@", "$1••••@");

    public async Task<bool> IsOnRemoteAsync(string sha)
    {
        var r = await QueryAsync("branch", "-r", "--contains", sha);
        return r.Ok && r.Stdout.Trim().Length > 0;
    }

    private async Task<GitResult> RunCoreAsync(string[] args, byte[]? stdin, bool quiet, IReadOnlyDictionary<string, string>? env = null)
    {
        var display = GitRunner.Display(args);
        if (!quiet) CommandStarted?.Invoke(display);
        var r = await GitRunner.RunAsync(Root, WithConfig(args), stdin, env: env);
        if (!quiet || !r.Ok) CommandFinished?.Invoke(display, r);
        return r;
    }

    /// <summary>変更系コマンド。失敗したら GitException。</summary>
    public async Task<GitResult> ExecAsync(params string[] args)
    {
        var r = await RunCoreAsync(args, null, quiet: false);
        if (!r.Ok) throw new GitException(GitRunner.Display(args), r);
        return r;
    }

    private async Task<GitResult> ExecWithInputAsync(byte[] stdin, params string[] args)
    {
        var r = await RunCoreAsync(args, stdin, quiet: false);
        if (!r.Ok) throw new GitException(GitRunner.Display(args), r);
        return r;
    }

    // ------------------------------------------------------------------ 参照

    public async Task<RefsSnapshot> GetRefsAsync()
    {
        var snap = new RefsSnapshot();

        var remotesTask = QueryAsync("remote");
        var refsTask = QueryAsync("for-each-ref",
            "--format=%(refname)%1f%(objectname)%1f%(*objectname)%1f%(upstream:short)%1f%(upstream:track)%1f%(HEAD)",
            "refs/heads", "refs/remotes", "refs/tags");
        var stashTask = QueryAsync("stash", "list", "--format=%gd%x1f%H%x1f%gs%x1f%P");
        var headTask = ProbeAsync("rev-parse", "-q", "--verify", "HEAD");
        var worktreeTask = QueryAsync("worktree", "list", "--porcelain");

        await Task.WhenAll(remotesTask, refsTask, stashTask, headTask, worktreeTask);
        if (worktreeTask.Result.Ok) snap.Worktrees.AddRange(ParseWorktrees(worktreeTask.Result.Stdout, Root));

        foreach (var line in remotesTask.Result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            snap.RemoteNames.Add(line);

        if (headTask.Result.Ok) snap.HeadSha = headTask.Result.Stdout.Trim();

        foreach (var line in refsTask.Result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split(US);
            if (f.Length < 6) continue;
            var refname = f[0];
            var sha = string.IsNullOrEmpty(f[2]) ? f[1] : f[2];
            if (refname.StartsWith("refs/heads/", StringComparison.Ordinal))
            {
                ParseTrack(f[4], out var ahead, out var behind);
                var b = new BranchInfo
                {
                    Name = refname["refs/heads/".Length..],
                    FullRef = refname,
                    Sha = sha,
                    Kind = RefKind.LocalBranch,
                    Upstream = string.IsNullOrEmpty(f[3]) ? null : f[3],
                    Ahead = ahead,
                    Behind = behind,
                    IsCurrent = f[5].Trim() == "*",
                };
                snap.Locals.Add(b);
                if (b.IsCurrent) snap.CurrentBranch = b.Name;
            }
            else if (refname.StartsWith("refs/remotes/", StringComparison.Ordinal))
            {
                var name = refname["refs/remotes/".Length..];
                if (name.EndsWith("/HEAD", StringComparison.Ordinal)) continue;
                var remote = snap.RemoteNames.Where(rn => name.StartsWith(rn + "/", StringComparison.Ordinal)).OrderByDescending(rn => rn.Length).FirstOrDefault()
                             ?? name.Split('/')[0];
                snap.Remotes.Add(new BranchInfo { Name = name, FullRef = refname, Sha = sha, Kind = RefKind.RemoteBranch, Remote = remote });
            }
            else if (refname.StartsWith("refs/tags/", StringComparison.Ordinal))
            {
                snap.Tags.Add(new BranchInfo { Name = refname["refs/tags/".Length..], FullRef = refname, Sha = sha, Kind = RefKind.Tag });
            }
        }

        foreach (var line in stashTask.Result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split(US);
            if (f.Length < 3) continue;
            snap.Stashes.Add(new StashInfo
            {
                Name = f[0], Sha = f[1], Message = f[2],
                BaseSha = f.Length > 3 ? f[3].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() : null,
            });
        }

        // タグはバージョン順っぽく新しいものを上に
        snap.Tags.Reverse();
        return snap;
    }

    private static void ParseTrack(string track, out int ahead, out int behind)
    {
        ahead = behind = 0;
        if (string.IsNullOrEmpty(track)) return;
        var t = track.Trim('[', ']');
        foreach (var part in t.Split(',', StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("ahead ", StringComparison.Ordinal)) int.TryParse(part[6..], out ahead);
            else if (part.StartsWith("behind ", StringComparison.Ordinal)) int.TryParse(part[7..], out behind);
        }
    }

    // ------------------------------------------------------------------ ワークツリー

    /// <summary>
    /// git worktree list --porcelain を読む。ブロックは空行区切りで、先頭のブロックがメインのワークツリー。
    /// 例: "worktree C:/src/app\nHEAD 1234…\nbranch refs/heads/main\n\nworktree C:/src/app-fix\nHEAD …\ndetached\n"
    /// </summary>
    public static List<WorktreeInfo> ParseWorktrees(string porcelain, string currentRoot)
    {
        var list = new List<WorktreeInfo>();
        var blocks = porcelain.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        foreach (var block in blocks)
        {
            string? path = null, head = null, branch = null;
            bool bare = false, detached = false, locked = false, prunable = false;
            foreach (var raw in block.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.TrimEnd();
                if (line.StartsWith("worktree ", StringComparison.Ordinal)) path = line[9..];
                else if (line.StartsWith("HEAD ", StringComparison.Ordinal)) head = line[5..];
                else if (line.StartsWith("branch ", StringComparison.Ordinal)) branch = line[7..].StartsWith("refs/heads/", StringComparison.Ordinal) ? line[(7 + "refs/heads/".Length)..] : line[7..];
                else if (line == "bare") bare = true;
                else if (line == "detached") detached = true;
                else if (line == "locked" || line.StartsWith("locked ", StringComparison.Ordinal)) locked = true;
                else if (line == "prunable" || line.StartsWith("prunable ", StringComparison.Ordinal)) prunable = true;
            }
            if (path == null) continue;
            string full;
            try { full = WslPath.FromGit(path, currentRoot); } catch { full = path; }
            list.Add(new WorktreeInfo
            {
                Path = full,
                Head = head,
                Branch = branch,
                IsMain = list.Count == 0,
                IsCurrent = string.Equals(full.TrimEnd('\\', '/'), currentRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase),
                IsBare = bare,
                IsDetached = detached,
                IsLocked = locked,
                IsPrunable = prunable,
            });
        }
        return list;
    }

    /// <summary>このフォルダがメインではない (git worktree add で作った) ワークツリーか。</summary>
    public bool IsLinkedWorktree =>
        GitDir.Replace('\\', '/').Contains("/worktrees/", StringComparison.OrdinalIgnoreCase);

    /// <summary>git worktree add の引数。newBranch を渡すと、commitish から新しいブランチを作ってチェックアウトする。</summary>
    public static string[] AddWorktreeArgs(string path, string commitish, string? newBranch) =>
        newBranch != null
            ? new[] { "worktree", "add", "-b", newBranch, path, commitish }
            : new[] { "worktree", "add", path, commitish };

    public Task AddWorktreeAsync(string path, string commitish, string? newBranch) =>
        ExecAsync(AddWorktreeArgs(path, commitish, newBranch));

    /// <summary>ワークツリーを削除する (フォルダも消える)。force: 未コミットの変更があっても削除する。</summary>
    public Task RemoveWorktreeAsync(string path, bool force) =>
        ExecAsync(force ? new[] { "worktree", "remove", "--force", path } : new[] { "worktree", "remove", path });

    /// <summary>フォルダがなくなったワークツリーの記録を消す。</summary>
    public Task PruneWorktreesAsync() => ExecAsync("worktree", "prune", "--verbose");

    public Task UnlockWorktreeAsync(string path) => ExecAsync("worktree", "unlock", path);

    public RepoState GetState()
    {
        if (File.Exists(System.IO.Path.Combine(GitDir, "MERGE_HEAD"))) return RepoState.Merging;
        if (Directory.Exists(System.IO.Path.Combine(GitDir, "rebase-merge")) ||
            Directory.Exists(System.IO.Path.Combine(GitDir, "rebase-apply"))) return RepoState.Rebasing;
        if (File.Exists(System.IO.Path.Combine(GitDir, "CHERRY_PICK_HEAD"))) return RepoState.CherryPicking;
        if (File.Exists(System.IO.Path.Combine(GitDir, "REVERT_HEAD"))) return RepoState.Reverting;
        return RepoState.Normal;
    }

    // ------------------------------------------------------------------ 履歴

    public async Task<List<CommitInfo>> GetLogAsync(int max, RefsSnapshot refs)
    {
        // --decorate=short: log.decorate=full の設定だと、装飾が refs/heads/main の形になって見分けられない
        var r = await QueryAsync("log", "--decorate=short", "--exclude=refs/stash", "--exclude=refs/edamichi/*", "--all", "--date-order", $"-n{max}",
            "--format=%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%D%x1f%s%x1e");
        if (!r.Ok) return new List<CommitInfo>();

        var text = r.Stdout;
        return await Task.Run(() => ParseLog(text, refs));
    }

    private static List<CommitInfo> ParseLog(string text, RefsSnapshot refs)
    {
        var list = new List<CommitInfo>(4096);
        foreach (var rec in text.Split(RS))
        {
            var s = rec.TrimStart('\n', '\r');
            if (s.Length == 0) continue;
            var f = s.Split(US);
            if (f.Length < 7) continue;
            var c = new CommitInfo
            {
                Sha = f[0],
                Parents = f[1].Length == 0 ? Array.Empty<string>() : f[1].Split(' '),
                Author = f[2],
                AuthorEmail = f[3],
                Date = ParseUnixTime(f[4]),
                Refs = ParseDecorations(f[5], refs),
                Subject = f[6],
            };
            c.IsHead = c.Sha == refs.HeadSha;
            list.Add(c);
        }
        return list;
    }

    /// <summary>
    /// git の Unix 時刻 (%at・%ct) を日時にする。範囲の外は端の値、数字でなければ 1970-01-01。
    /// コミットにはどんな値でも記録でき、git はそのまま出すので、例外にするとそのリポジトリを開けなくなる。
    /// </summary>
    public static DateTimeOffset ParseUnixTime(string seconds) =>
        double.TryParse(seconds, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var s)   // long に収まらない桁数でも読める
            ? DateTimeOffset.FromUnixTimeSeconds((long)Math.Clamp(s, DateTimeOffset.MinValue.ToUnixTimeSeconds(), DateTimeOffset.MaxValue.ToUnixTimeSeconds()))
            : DateTimeOffset.UnixEpoch;

    private static List<RefBadge> ParseDecorations(string d, RefsSnapshot refs)
    {
        var list = new List<RefBadge>();
        if (string.IsNullOrWhiteSpace(d)) return list;
        foreach (var raw in d.Split(", "))
        {
            var p = raw.Trim();
            if (p.StartsWith("HEAD -> ", StringComparison.Ordinal))
            {
                list.Add(new RefBadge(p[8..], RefKind.LocalBranch, isCurrent: true));
            }
            else if (p == "HEAD")
            {
                list.Add(new RefBadge("HEAD", RefKind.Head, isCurrent: true));
            }
            else if (p.StartsWith("tag: ", StringComparison.Ordinal))
            {
                list.Add(new RefBadge(p[5..], RefKind.Tag));
            }
            else if (p.EndsWith("/HEAD", StringComparison.Ordinal))
            {
                // origin/HEAD は表示しない
            }
            else if (p.StartsWith("refs/", StringComparison.Ordinal) && !refs.Locals.Any(l => l.Name == p))
            {
                // ブランチでもタグでもない参照 (refs/edamichi/… など) は表示しない
            }
            else if (refs.RemoteNames.Any(rn => p.StartsWith(rn + "/", StringComparison.Ordinal)) && !refs.Locals.Any(l => l.Name == p))
            {
                list.Add(new RefBadge(p, RefKind.RemoteBranch));
            }
            else
            {
                list.Add(new RefBadge(p, RefKind.LocalBranch));
            }
        }
        // 現在 → ローカル → リモート → タグ の順
        return list.OrderBy(b => b.IsCurrent ? 0 : b.Kind switch { RefKind.LocalBranch => 1, RefKind.RemoteBranch => 2, _ => 3 }).ToList();
    }

    public async Task<CommitDetail?> GetCommitDetailAsync(string sha)
    {
        var r = await QueryAsync("show", "-s", "--format=%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%cn%x1f%ct%x1f%B", sha);
        if (!r.Ok) return null;
        var f = r.Stdout.Split(US);
        if (f.Length < 8) return null;
        var parents = f[1].Length == 0 ? Array.Empty<string>() : f[1].Split(' ');
        var baseRev = parents.Length > 0 ? parents[0] : EmptyTree;

        var files = await GetDiffFilesAsync(baseRev, sha);
        return new CommitDetail
        {
            Sha = f[0],
            Parents = parents,
            Author = f[2],
            AuthorEmail = f[3],
            AuthorDate = ParseUnixTime(f[4]),
            Committer = f[5],
            CommitDate = ParseUnixTime(f[6]),
            Message = f[7].TrimEnd(),
            Files = files,
        };
    }

    private async Task<List<FileItem>> GetDiffFilesAsync(string from, string to)
    {
        var r = await RunCoreAsync(new[] { "diff", "--name-status", "-z", "-M", from, to }, null, quiet: true, AttributesFrom(to));
        var list = new List<FileItem>();
        if (!r.Ok) return list;
        var parts = r.Stdout.Split('\0');
        for (int i = 0; i < parts.Length; i++)
        {
            var st = parts[i];
            if (st.Length == 0) continue;
            var code = st[0];
            if ((code == 'R' || code == 'C') && i + 2 < parts.Length)
            {
                list.Add(new FileItem { Status = code, OrigPath = parts[i + 1], Path = parts[i + 2] });
                i += 2;
            }
            else if (i + 1 < parts.Length)
            {
                list.Add(new FileItem { Status = code, Path = parts[i + 1] });
                i += 1;
            }
        }
        return list;
    }

    public async Task<byte[]> GetCommitFileDiffAsync(string sha, string? parent, FileItem file)
    {
        var args = new List<string> { "diff", "--no-color", "--no-ext-diff", "-M", "-U3", parent ?? EmptyTree, sha, "--" };
        if (file.OrigPath != null) args.Add(Lit(file.OrigPath));
        args.Add(Lit(file.Path));
        // ふつうの名前なら、これまでどおり作業フォルダの .gitattributes (あとから足した -diff や textconv も) に従う
        var r = await RunCoreAsync(args.ToArray(), null, quiet: true, MayBeShare(file) ? AttributesFrom(sha) : null);
        return r.StdoutBytes;
    }

    /// <summary>名前が、Windows では共有フォルダの形 (\\server\share・//server/share) になりうるか。</summary>
    private static bool MayBeShare(FileItem file) => new[] { file.Path, file.OrigPath }.Any(p => p != null && (p.Contains('\\') || p.StartsWith('/')));

    public async Task<string> GetCommitMessageAsync(string rev)
    {
        var r = await QueryAsync("log", "-1", "--format=%B", rev);
        return r.Ok ? r.Stdout.TrimEnd() : "";
    }

    // ------------------------------------------------------------------ 作業ツリー

    /// <summary>
    /// ファイルブラウザ用のファイルの一覧 (リポジトリのルートからのパス、"/" 区切り)。
    /// rev が null なら作業フォルダ (追跡中 + 無視されていない未追跡)、あればそのコミットのツリー。
    /// </summary>
    public async Task<List<string>> ListFilesAsync(string? rev)
    {
        var r = rev == null
            ? await QueryAsync("-c", "core.quotepath=false", "ls-files", "-z", "--cached", "--others", "--exclude-standard")
            : await QueryAsync("-c", "core.quotepath=false", "ls-tree", "-r", "-z", "--name-only", rev);
        if (!r.Ok) return new List<string>();
        var files = r.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
        if (rev == null) files.RemoveAll(f => !File.Exists(PathInside(Root, f)));   // 削除してまだコミットしていないもの (と、リポジトリの外を指す名前)
        return files;
    }

    /// <summary>リポジトリの中のファイルのフルパス。外を指すもの (絶対パス・共有フォルダ・.. で外に出るもの) は null。外のパスには触らない。</summary>
    public static string? PathInside(string root, string path)
    {
        if (System.IO.Path.IsPathRooted(path)) return null;   // Windows の GetFullPath は、~ を含むパスを実際に調べることがあるので先に除く
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, path));
        return full.StartsWith(RootPrefix(root), PathComparison) ? full : null;
    }

    private static readonly char[] Separators = { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar };
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static string RootPrefix(string root) => System.IO.Path.GetFullPath(root).TrimEnd(Separators) + System.IO.Path.DirectorySeparatorChar;

    /// <summary>
    /// リンク (シンボリックリンクなど) をたどった先のフルパス。途中で一度でもリポジトリの外を指せば null。
    /// 共有フォルダを指すリンクは、たどるだけで Windows が接続するので、上の階層から 1 つずつ、リンク先を文字列で確かめて進む。
    /// </summary>
    private static string? ResolveInside(string root, string path)
    {
        if (System.IO.Path.IsPathRooted(path)) return null;
        var prefix = RootPrefix(root);
        var rest = path.Split(Separators).ToList();
        var done = new List<string>();
        int links = 0;
        while (rest.Count > 0)
        {
            var name = rest[0];
            rest.RemoveAt(0);
            if (name is "" or ".") continue;
            if (name == "..")
            {
                if (done.Count == 0) return null;
                done.RemoveAt(done.Count - 1);
                continue;
            }
            if (new FileInfo(prefix + string.Join(System.IO.Path.DirectorySeparatorChar, done.Append(name))).LinkTarget is not { } target)
            {
                done.Add(name);
                continue;
            }
            if (++links > 40) return null;   // 循環するリンク (上限は Linux と同じ)
            if (System.IO.Path.IsPathRooted(target))
            {
                if (!target.StartsWith(prefix, PathComparison)) return null;
                target = target[prefix.Length..];
                done.Clear();
            }
            rest.InsertRange(0, target.Split(Separators));
        }
        return PathInside(root, string.Join(System.IO.Path.DirectorySeparatorChar, done));
    }

    /// <summary>
    /// ファイルの中身 (rev が null なら作業フォルダのファイル)。読めなければ null。大きすぎるものは先頭の maxBytes だけ。
    /// プレビューするページが指すパスも来るので、リポジトリの外は読まない。
    /// </summary>
    public async Task<(byte[] Bytes, long Size)?> ReadFileAsync(string? rev, string path, int maxBytes = 2 * 1024 * 1024)
    {
        if (rev == null)
        {
            try
            {
                if (ResolveInside(Root, path) is not { } full) return null;
                var size = new FileInfo(full).Length;
                await using var fs = File.OpenRead(full);
                var buf = new byte[(int)Math.Min(size, maxBytes)];
                int read = 0;
                while (read < buf.Length) { int n = await fs.ReadAsync(buf.AsMemory(read)); if (n == 0) break; read += n; }
                return (buf[..read], size);
            }
            catch { return null; }
        }
        // git show は、コミットにないパスがディスクにあるかを調べる。Windows では、共有フォルダの形だとそれだけで接続するので渡さない
        if (path.StartsWith(System.IO.Path.DirectorySeparatorChar) || path.StartsWith(System.IO.Path.AltDirectorySeparatorChar)) return null;
        // プレビューが存在しないファイル (favicon.ico や壊れたリンク) を読みに来ることがあるので、失敗してもエラー表示しない
        var r = await ProbeAsync("show", $"{rev}:{path}");
        if (!r.Ok) return null;
        var bytes = r.StdoutBytes;
        return (bytes.Length > maxBytes ? bytes[..maxBytes] : bytes, bytes.Length);
    }

    public async Task<List<StatusEntry>> GetStatusAsync()
    {
        var r = await QueryAsync("status", "--porcelain=v1", "-z", "-uall");
        var list = new List<StatusEntry>();
        if (!r.Ok) return list;
        var parts = r.Stdout.Split('\0');
        for (int i = 0; i < parts.Length; i++)
        {
            var e = parts[i];
            if (e.Length < 4) continue;
            char x = e[0], y = e[1];
            var path = e[3..];
            string? orig = null;
            if ((x == 'R' || x == 'C') && i + 1 < parts.Length)
            {
                orig = parts[i + 1];
                i++;
            }
            list.Add(new StatusEntry { Path = path, OrigPath = orig, Index = x, Work = y });
        }
        return list;
    }

    /// <summary>作業中のファイルの差分。ハンク・行の操作では、パッチとしてそのまま当てる。</summary>
    public async Task<byte[]> GetWorkingDiffAsync(FileItem file)
    {
        // 利用者の設定 (diff.noprefix・diff.suppressBlankEmpty など) で形が変わると、別のファイルに当たったり、当てられなかったりする。
        // --full-index: 短い SHA の桁数はオブジェクトが増えると変わり、中身が同じでも「変わった」ことになる
        Task<GitResult> Diff(IEnumerable<string> args, IReadOnlyDictionary<string, string>? env = null) => GitRunner.RunAsync(Root, WithConfig(
            new[] { "-c", "diff.suppressBlankEmpty=false", "diff", "--src-prefix=a/", "--dst-prefix=b/", "--full-index", "--no-color", "--no-ext-diff" }.Concat(args).ToArray()), env: env);
        GitResult r;
        if (file.Untracked)
        {
            // 未追跡のファイル: 空のファイルとの差分。--no-index は差分があると終了コード 1 を返す (diff コマンドと同じ) ので失敗ではない。
            // core.autocrlf のときの「LF will be replaced by CRLF」も警告なので、差分が取れていれば表示する
            r = await Diff(new[] { "--no-index", "--", "/dev/null", file.Path });
            if (r.ExitCode > 1) CommandFinished?.Invoke(GitRunner.Display(new[] { "diff", "--no-index", "--", "/dev/null", file.Path }), r);
        }
        else
        {
            var args = file.Staged ? new List<string> { "--cached", "-M", "-U3", "--" } : new List<string> { "-U3", "--" };
            if (file.Staged && file.OrigPath != null) args.Add(Lit(file.OrigPath));
            args.Add(Lit(file.Path));
            // Windows では、共有フォルダの形の名前は作業フォルダに書けず、クローンしただけでステージ済みの削除として一覧に出る。
            // コミットの差分と同じく、作業フォルダの .gitattributes を探させない
            bool share = file.Staged && MayBeShare(file) && (await ProbeAsync("rev-parse", "-q", "--verify", "HEAD")).Ok;
            r = await Diff(args, share ? AttributesFrom("HEAD") : null);
            if (!r.Ok) CommandFinished?.Invoke(GitRunner.Display(args.Prepend("diff").ToArray()), r);
        }
        return r.StdoutBytes;
    }

    public Task StageAsync(IEnumerable<string> paths) => ExecAsync(Concat(new[] { "add", "-A", "--" }, Lit(paths)));

    public async Task UnstageAsync(IEnumerable<string> paths)
    {
        var hasHead = (await ProbeAsync("rev-parse", "-q", "--verify", "HEAD")).Ok;
        if (hasHead) await ExecAsync(Concat(new[] { "reset", "-q", "HEAD", "--" }, Lit(paths)));
        else await ExecAsync(Concat(new[] { "rm", "--cached", "-r", "-q", "--" }, Lit(paths)));
    }

    /// <summary>
    /// すべてステージ (git add -A)。親に登録していない入れ子のリポジトリ (中に .git があるフォルダ) は除く
    /// (含めると、中にコミットがなければ add 全体が失敗し、コミットがあれば .gitmodules のない壊れたサブモジュールとして登録されるため)。
    /// </summary>
    public async Task StageAllAsync()
    {
        var nested = NestedRepoPaths(await GetStatusAsync());
        if (nested.Count == 0) { await ExecAsync("add", "-A"); return; }
        await ExecAsync(Concat(new[] { "add", "-A", "--", "." }, nested.Select(p => ":(exclude,literal)" + p)));
    }

    /// <summary>paths のうち、属性 filter=lfs (Git LFS で管理) のファイル。git check-attr を 1 回だけ実行する。</summary>
    public async Task<HashSet<string>> GetLfsPathsAsync(IEnumerable<string> paths)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var list = paths.Where(p => FullPathOf(p) != null).ToList();   // リポジトリの外を指す名前があると、git はディスクを調べたうえで、全体が失敗する
        if (list.Count == 0) return set;
        var input = System.Text.Encoding.UTF8.GetBytes(string.Join("\0", list) + "\0");
        var r = await RunCoreAsync(new[] { "check-attr", "-z", "--stdin", "filter" }, input, quiet: true);
        if (!r.Ok) return set;
        foreach (var (path, value) in ParseCheckAttr(r.Stdout))
            if (value == "lfs") set.Add(path);
        return set;
    }

    /// <summary>git check-attr -z の出力 (パス NUL 属性 NUL 値 NUL の繰り返し) を読む。</summary>
    public static IEnumerable<(string Path, string Value)> ParseCheckAttr(string stdout)
    {
        var p = stdout.Split('\0');
        for (int i = 0; i + 2 < p.Length; i += 3) yield return (p[i], p[i + 2]);
    }

    /// <summary>Git LFS (git lfs) が使えるか。</summary>
    public async Task<bool> HasLfsAsync() => (await ProbeAsync("lfs", "version")).Ok;

    /// <summary>
    /// パターンを Git LFS で管理する (.gitattributes に書く)。
    /// フィルターの設定 (git lfs install) がまだなら、このリポジトリにだけ設定する。
    /// </summary>
    public async Task LfsTrackAsync(IEnumerable<string> patterns)
    {
        if (!(await ProbeAsync("config", "--get", "filter.lfs.clean")).Ok)
            await ExecAsync("lfs", "install", "--local");
        await ExecAsync(Concat(new[] { "lfs", "track", "--" }, patterns));
    }

    /// <summary>追跡しているファイルのうち、.gitignore のパターン patterns に一致するもの (無視するつもりでも追跡が続くファイル)。</summary>
    public async Task<List<string>> ListTrackedIgnoredAsync(IEnumerable<string> patterns)
    {
        var args = new List<string> { "ls-files", "-z", "-c", "-i" };
        args.AddRange(patterns.Select(p => "--exclude=" + p));
        if (args.Count == 4) return new List<string>();
        var r = await QueryAsync(args.ToArray());
        return r.Ok ? r.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList() : new List<string>();
    }

    /// <summary>リポジトリの中の .gitignore (追跡中 + 未追跡。無視されているものは除く)。ルートからのパス。</summary>
    public async Task<List<string>> ListGitIgnoreFilesAsync()
    {
        var r = await QueryAsync("ls-files", "-z", "-c", "-o", "--exclude-standard", "--", ":(glob)**/.gitignore");
        return r.Ok ? r.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct().Where(p => PathInside(Root, p) != null).OrderBy(p => p.Count(c => c == '/')).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList() : new List<string>();
    }

    /// <summary>.git の中のファイルのフルパス (git rev-parse --git-path。例: info/exclude)。</summary>
    public async Task<string?> GitPathAsync(string name)
    {
        var r = await QueryAsync("rev-parse", "--git-path", name);
        if (!r.Ok) return null;
        var p = r.Stdout.Trim();
        if (p.Length == 0) return null;
        return p.StartsWith('/') ? WslPath.FromGit(p, Root) : System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, p));
    }

    /// <summary>
    /// dir で動かす git に、リポジトリの場所を渡す引数 (いちばん近い .git。サブモジュールの中ならサブモジュールのもの)。
    /// git に探させると、途中に bare リポジトリの形をしたフォルダがあるときに、それを使ってしまう (<see cref="OpenAsync"/> と同じ理由)。
    /// 場所を渡すと git は所有者を確かめないので、ルート以外は先に開いてみて、開けなければ null (ほかの利用者が置いたものなど)。
    /// </summary>
    private async Task<string[]?> RepositoryArgsAsync(string dir)
    {
        for (var d = dir; d != null; d = d == Root ? null : System.IO.Path.GetDirectoryName(d))
        {
            var git = System.IO.Path.Combine(d, ".git");
            if (System.IO.Path.Exists(git)) return d != Root && await OpenAsync(d) == null ? null : new[] { "--git-dir", OperatingSystem.IsWindows() && !WslPath.IsWsl(git) ? git.Replace('\\', '/') : git, "--work-tree", d };
        }
        return new[] { "--git-dir", GitDir, "--work-tree", Root };
    }

    /// <summary>
    /// baseDir (フルパス) から見たパターン 1 つに一致するもの。
    /// Untracked: 無視される未追跡のファイル・フォルダ (無視されたフォルダは "dir/" の 1 件にまとめる)。Tracked: 一致するが追跡中のファイル。
    /// パスは baseDir からの相対パス。
    /// </summary>
    public async Task<(List<string> Untracked, List<string> Tracked)> MatchPatternAsync(string baseDir, string pattern)
    {
        var dir = Directory.Exists(baseDir) ? baseDir : Root;
        if (await RepositoryArgsAsync(dir) is not { } at) return (new(), new());
        var u = await GitRunner.RunAsync(dir, WithConfig(Concat(at, new[] { "ls-files", "-z", "-o", "-i", "--directory", "--exclude=" + pattern })));
        var t = await GitRunner.RunAsync(dir, WithConfig(Concat(at, new[] { "ls-files", "-z", "-c", "-i", "--exclude=" + pattern })));
        static List<string> Split(GitResult r) => r.Ok ? r.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList() : new List<string>();
        return (Split(u), Split(t));
    }

    /// <summary>paths (baseDir からの相対パス) のうち、今の設定で無視されるもの (git check-ignore)。</summary>
    public async Task<HashSet<string>> CheckIgnoredAsync(string baseDir, IEnumerable<string> paths)
    {
        var list = paths.ToList();
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (list.Count == 0) return set;
        var input = System.Text.Encoding.UTF8.GetBytes(string.Join("\0", list) + "\0");
        var dir = Directory.Exists(baseDir) ? baseDir : Root;
        if (await RepositoryArgsAsync(dir) is not { } at) return set;
        var r = await GitRunner.RunAsync(dir, WithConfig(Concat(at, new[] { "check-ignore", "-z", "--stdin" })), input);
        if (r.ExitCode is 0 or 1)
            foreach (var p in r.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries)) set.Add(p);
        return set;
    }

    /// <summary>追跡をやめる (作業ツリーのファイルは残す)。</summary>
    public Task RemoveCachedAsync(IEnumerable<string> paths) => ExecAsync(Concat(new[] { "rm", "--cached", "-r", "-q", "--" }, Lit(paths)));

    public async Task UnstageAllAsync()
    {
        var hasHead = (await ProbeAsync("rev-parse", "-q", "--verify", "HEAD")).Ok;
        if (hasHead) await ExecAsync("reset", "-q");
        else await ExecAsync("rm", "--cached", "-r", "-q", ".");
    }

    public async Task DiscardAsync(IEnumerable<FileItem> files)
    {
        var list = files.ToList();
        var untracked = list.Where(f => f.Untracked).Select(f => f.Path).ToList();
        var tracked = list.Where(f => !f.Untracked).Select(f => f.Path).ToList();
        if (tracked.Count > 0) await ExecAsync(Concat(new[] { "checkout", "--" }, Lit(tracked)));
        if (untracked.Count > 0) await ExecAsync(Concat(new[] { "clean", "-f", "-q", "--" }, Lit(untracked)));
    }

    public Task ApplyPatchAsync(byte[] patch, bool cached, bool reverse, bool recount = false)
    {
        var args = new List<string> { "apply", "--whitespace=nowarn" };
        if (recount) args.Add("--recount");
        if (cached) args.Add("--cached");
        if (reverse) args.Add("--reverse");
        args.Add("-");
        return ExecWithInputAsync(patch, args.ToArray());
    }

    /// <summary>
    /// 表示中の差分 shown (file の GetWorkingDiffAsync の結果) から作ったパッチを当てる。
    /// 表示したあとに中身が変わっていると、行番号がずれて同じ並びの別の場所に当たることがあるので、何もせずに止める。
    /// </summary>
    public async Task ApplyShownDiffAsync(FileItem file, byte[] shown, byte[] patch, HunkAction action, bool recount = false)
    {
        if (!(await GetWorkingDiffAsync(file)).AsSpan().SequenceEqual(shown))
            throw new InvalidOperationException(L("差分を表示したあとに変更されたため、何もせずに中止しました。新しい差分を確かめてから、やり直してください"));
        await ApplyPatchAsync(patch, cached: action != HunkAction.Discard, reverse: action != HunkAction.Stage, recount);
    }

    /// <param name="author">このコミットだけ別のアカウントの名前とメールで作る (null = いつもの設定)。アメンドでは作成者もそれに変える</param>
    public async Task CommitAsync(string message, bool amend, CommitIdentity? author = null)
    {
        var args = new List<string>();
        if (author is { IsComplete: true }) args.AddRange(author.ConfigArgs());   // ConfigArgs より後ろなので、こちらが優先される
        // メッセージは標準入力で渡す (WSL の中の git からは、Windows の一時ファイルが見えないことがある)
        // strip にしない: # で始まる行 (「#42 を修正」など) がコメントとして消えてしまう
        args.AddRange(new[] { "commit", "-F", "-", "--cleanup=whitespace" });
        if (amend) args.Add("--amend");
        if (amend && author is { IsComplete: true }) args.Add("--reset-author");
        await ExecWithInputAsync(new UTF8Encoding(false).GetBytes(message), args.ToArray());
    }

    // ------------------------------------------------------------------ ブランチ等

    public Task CheckoutAsync(string name) => ExecAsync("checkout", name);

    /// <summary>リモートブランチから同名のローカル追跡ブランチを作成してチェックアウト。</summary>
    public Task CheckoutTrackingAsync(string remoteBranch, string localName) =>
        ExecAsync("checkout", "-b", localName, "--track", remoteBranch);

    public Task CreateBranchAsync(string name, string startPoint, bool checkout) =>
        checkout ? ExecAsync("checkout", "-b", name, startPoint) : ExecAsync("branch", name, startPoint);

    public Task DeleteBranchAsync(string name, bool force) => ExecAsync("branch", force ? "-D" : "-d", name);
    public Task DeleteRemoteBranchAsync(string remote, string branch) => ExecAsync("push", remote, "--delete", branch);
    public Task RenameBranchAsync(string oldName, string newName) => ExecAsync("branch", "-m", oldName, newName);

    public Task MergeAsync(string rev, bool noFf) => MergeAsync(rev, noFf ? MergeMode.NoFf : MergeMode.Default);

    public Task MergeAsync(string rev, MergeMode mode) => ExecAsync(MergeArgs(rev, mode));

    public static string[] MergeArgs(string rev, MergeMode mode) => mode switch
    {
        MergeMode.NoFf => new[] { "merge", "--no-ff", "--no-edit", rev },
        MergeMode.Squash => new[] { "merge", "--squash", rev },
        _ => new[] { "merge", "--no-edit", rev },
    };

    // ------------------------------------------------------------------ コンフリクト

    /// <summary>
    /// マージした場合にコンフリクトするファイルを予測する (git merge-tree --write-tree, git 2.38 以降)。
    /// Supported=false なら予測できない (古い git)。
    /// </summary>
    public async Task<(bool Supported, List<string> Files)> PredictConflictsAsync(string ours, string theirs)
    {
        var r = await GitRunner.RunAsync(Root, WithConfig(new[] { "merge-tree", "--write-tree", "--name-only", "--no-messages", ours, theirs }), env: AttributesFrom(ours));
        if (r.ExitCode == 0) return (true, new List<string>());
        if (r.ExitCode != 1) return (false, new List<string>());
        // 1 行目はツリーの ID、続いてコンフリクトしたファイル名 (空行まで)
        var files = r.Stdout.Split('\n').Skip(1).TakeWhile(l => l.Trim().Length > 0).Select(l => l.Trim()).Distinct().ToList();
        return (true, files);
    }

    public async Task<int> CountCommitsAsync(params string[] revs)
    {
        var r = await QueryAsync(new[] { "rev-list", "--count" }.Concat(revs).ToArray());
        return r.Ok && int.TryParse(r.Stdout.Trim(), out var n) ? n : 0;
    }

    /// <summary>範囲のコミット (新しい順、最大 max 件)。例: ListCommitsAsync(5, "main..HEAD")。取り込みのプレビュー用。</summary>
    public async Task<List<(string Sha, string Subject)>> ListCommitsAsync(int max, params string[] revs)
    {
        var r = await QueryAsync(new[] { "log", $"--max-count={max}", "--format=%H%x1f%s" }.Concat(revs).Append("--").ToArray());
        var list = new List<(string, string)>();
        if (!r.Ok) return list;
        foreach (var line in r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.TrimEnd('\r').Split(US, 2);
            if (f.Length == 2) list.Add((f[0], f[1]));
        }
        return list;
    }

    /// <summary>ancestor が descendant の祖先 (またはそのもの) か (git merge-base --is-ancestor)。</summary>
    public async Task<bool> IsAncestorAsync(string ancestor, string descendant) =>
        (await ProbeAsync("merge-base", "--is-ancestor", ancestor, descendant)).ExitCode == 0;

    /// <summary>コミットの変更の量 (追加した行・削除した行)。マージコミットは第 1 親との差。</summary>
    public async Task<(int Added, int Deleted)> ShortStatAsync(string sha)
    {
        var r = await RunCoreAsync(new[] { "diff", "--shortstat", sha + "^1", sha }, null, quiet: true, AttributesFrom(sha));
        if (!r.Ok) r = await RunCoreAsync(new[] { "show", "--shortstat", "--format=", sha }, null, quiet: true, AttributesFrom(sha));
        int Num(string word)
        {
            var m = System.Text.RegularExpressions.Regex.Match(r.Stdout, @"(\d+) " + word);
            return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }
        return (Num("insertion"), Num("deletion"));
    }

    /// <summary>2 つのコミットの共通の祖先 (なければ null)。</summary>
    public async Task<(string Sha, string Subject)?> MergeBaseAsync(string a, string b)
    {
        var r = await ProbeAsync("merge-base", a, b);
        var sha = r.Ok ? r.Stdout.Trim() : "";
        if (sha.Length == 0) return null;
        var c = await ListCommitsAsync(1, sha);
        return c.Count > 0 ? c[0] : (sha, "");
    }

    public async Task<int> CountChangedFilesAsync(string from, string to)
    {
        var r = await RunCoreAsync(new[] { "diff", "--name-only", $"{from}...{to}" }, null, quiet: true, AttributesFrom(from));
        return r.Ok ? r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length : 0;
    }

    /// <summary>ファイル全体を自分側 (ours) / 相手側 (theirs) の内容にして解決済みにする。</summary>
    public async Task TakeSideAsync(string path, bool ours)
    {
        await ExecAsync("checkout", ours ? "--ours" : "--theirs", "--", Lit(path));
        await ExecAsync("add", "--", Lit(path));
    }

    /// <summary>変更/削除のコンフリクト: ファイルを残す (add) か削除する (rm)。</summary>
    public Task KeepFileAsync(string path) => ExecAsync("add", "--", Lit(path));
    public Task RemoveFileAsync(string path) => ExecAsync("rm", "-q", "--", Lit(path));

    /// <summary>マージ中なら取り込むブランチ名、リベース中なら元のブランチ名など、コンフリクト相手の名前。</summary>
    public string? GetIncomingName()
    {
        try
        {
            var mergeMsg = System.IO.Path.Combine(GitDir, "MERGE_MSG");
            if (File.Exists(mergeMsg))
            {
                var first = File.ReadLines(mergeMsg).FirstOrDefault() ?? "";
                var m = System.Text.RegularExpressions.Regex.Match(first, @"Merge (?:remote-tracking )?branch(?:es)? '([^']+)'");
                if (m.Success) return m.Groups[1].Value;
            }
            return RebasingBranch();
        }
        catch { }
        return null;
    }

    /// <summary>リベースしているブランチ (リベース中は HEAD が切り離されている)。</summary>
    private string? RebasingBranch()
    {
        foreach (var dir in new[] { "rebase-merge", "rebase-apply" })
        {
            var head = System.IO.Path.Combine(GitDir, dir, "head-name");
            if (File.Exists(head)) return File.ReadAllText(head).Trim().Replace("refs/heads/", "");
        }
        return null;
    }

    public Task RebaseAsync(string onto) => ExecAsync("rebase", onto);
    public Task CherryPickAsync(string sha) => ExecAsync("cherry-pick", sha);
    public Task RevertAsync(string sha, bool isMerge) =>
        isMerge ? ExecAsync("revert", "--no-edit", "-m", "1", sha) : ExecAsync("revert", "--no-edit", sha);
    public Task ResetAsync(string sha, string mode) => ExecAsync("reset", "--" + mode, sha);
    /// <summary>インデックスを読み直す。reset --keep は、更新時刻だけ変わったファイルも「変更あり」とみなして止まるため。</summary>
    public Task RefreshIndexAsync() => ProbeAsync("update-index", "-q", "--refresh");

    public Task CreateTagAsync(string name, string sha, string? message) =>
        string.IsNullOrWhiteSpace(message) ? ExecAsync("tag", name, sha) : ExecAsync("tag", "-a", name, "-m", message, sha);
    public Task DeleteTagAsync(string name) => ExecAsync("tag", "-d", name);

    public Task AbortAsync(RepoState state)
    {
        // submodule.recurse が有効だと、サブモジュールの中のコミットしていない変更まで消す (rebase は消さない)
        Task Abort(string command) => ExecAsync("-c", "submodule.recurse=false", command, "--abort");
        return state switch
        {
            RepoState.Merging => Abort("merge"),
            RepoState.Rebasing => ExecAsync("rebase", "--abort"),
            RepoState.CherryPicking => Abort("cherry-pick"),
            RepoState.Reverting => Abort("revert"),
            _ => Task.CompletedTask,
        };
    }

    public Task ContinueAsync(RepoState state) => state switch
    {
        RepoState.Rebasing => ExecAsync("rebase", "--continue"),
        RepoState.CherryPicking => ExecAsync("cherry-pick", "--continue"),
        RepoState.Reverting => ExecAsync("revert", "--continue"),
        RepoState.Merging => ExecAsync("commit", "--no-edit"),
        _ => Task.CompletedTask,
    };

    // ------------------------------------------------------------------ リモート / スタッシュ

    public Task FetchAsync() => ExecAsync("fetch", "--all", "--prune", "--tags");

    /// <summary>ブランチのプルの取り込み元: リモート (branch.名前.remote) と、取り込むブランチ (branch.名前.merge。複数あることがある)。</summary>
    public async Task<(string Remote, List<string> MergeRefs)> GetPullSourcesAsync(string branch)
    {
        var m = await GitRunner.RunAsync(Root, new[] { "config", "--get-all", $"branch.{branch}.merge" });
        var r = await GitRunner.RunAsync(Root, new[] { "config", "--get", $"branch.{branch}.remote" });
        var refs = m.Ok ? m.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList() : new List<string>();
        return (r.Ok ? r.Stdout.Trim() : "", refs);
    }

    /// <summary>プルで取り込むブランチを 1 つにする (複数の値をまとめて置き換える。git branch -u では値が増えるだけなので使わない)。</summary>
    public Task SetSinglePullSourceAsync(string branch, string mergeRef) =>
        ExecAsync("config", "--replace-all", $"branch.{branch}.merge", mergeRef);

    public Task PullAsync(bool rebase, PullFastForward ff = PullFastForward.Allow)
    {
        if (rebase) return ExecAsync("pull", "--rebase");
        return ff switch
        {
            PullFastForward.Never => ExecAsync("pull", "--no-rebase", "--no-ff"),
            PullFastForward.Only => ExecAsync("pull", "--no-rebase", "--ff-only"),
            _ => ExecAsync("pull", "--no-rebase", "--ff"),
        };
    }

    /// <summary>プルリクエストのコミットを取ってくる (refs/pull/番号/head。FETCH_HEAD にだけ入れ、ブランチは作らない)。失敗しても例外にしない。</summary>
    public Task<GitResult> FetchPullHeadQuietAsync(string remote, int number) =>
        GitRunner.RunAsync(Root, WithConfig(new[] { "fetch", "--no-tags", remote, $"+refs/pull/{number}/head" }), env: GitRunner.NonInteractiveEnv);

    /// <summary>フォークのプルリクエストの先端の置き場所。ブランチに直接取ると手元で足したコミットが外れるので、いったんここに取る。</summary>
    public static string PullRef(int number) => $"refs/edamichi/pr/{number}";

    /// <summary>プルリクエストの先端を <see cref="PullRef"/> に取ってくる。</summary>
    public Task FetchPullRefAsync(string remote, int number) =>
        ExecAsync("fetch", remote, $"+refs/pull/{number}/head:{PullRef(number)}");

    /// <summary>チェックアウト中の local を、取ってきたプルリクエストの先端まで進める。進められなければ、local を変えずに理由を例外で知らせる。</summary>
    public async Task FastForwardToPullRefAsync(int number, string local)
    {
        // 切り替えたあとに別のブランチへ移っていると、そのブランチを進めてしまう (--short は、同じ名前のタグがあると heads/… を返すので使わない)
        if ((await ProbeAsync("symbolic-ref", "-q", "HEAD")).Stdout.Trim() != "refs/heads/" + local)
            throw new InvalidOperationException(L($"いまのブランチが {local} ではなくなったため、最新の内容の取り込みを中止しました (どのブランチも変えていません)。もう一度チェックアウトしてください"));
        try { await ExecAsync("merge", "--ff-only", PullRef(number)); }
        catch (GitException ex) when (ex.Result.Message.Contains("Not possible to fast-forward", StringComparison.OrdinalIgnoreCase))
        {
            // git の出力のままでは、追跡先のない local に使えない「分岐を解決」をすすめてしまう
            throw new GitException(ex.Command, new GitResult(ex.Result.ExitCode, Array.Empty<byte>(),
                L($"手元の {local} は変えていません。プルリクエストが作り直された (強制プッシュ) か、手元で足したコミットがあるため、最新の内容まで進められませんでした。最新の内容を取り出すには、{local} の名前を変えてから、もう一度チェックアウトしてください")));
        }
    }

    /// <summary>手元にそのコミット (または参照) があるか。</summary>
    public async Task<bool> HasCommitAsync(string rev) => (await ProbeAsync("rev-parse", "--verify", "--quiet", rev + "^{commit}")).Ok;

    /// <summary>手元のタグが指すコミット (なければ null)。</summary>
    public async Task<string?> TagCommitAsync(string tag)
    {
        var r = await ProbeAsync("rev-parse", "--verify", "--quiet", $"refs/tags/{tag}^{{commit}}");
        return r.Ok ? r.Stdout.Trim() : null;
    }

    /// <summary>コミットの件名 (手元にないコミットなら null)。</summary>
    public async Task<string?> CommitSubjectAsync(string sha)
    {
        var r = await ProbeAsync("log", "-1", "--format=%s", sha, "--");
        return r.Ok ? r.Stdout.Trim() : null;
    }

    /// <summary>リモート (名前か URL) のタグが指すコミット (ls-remote。取得できなければ null)。</summary>
    public async Task<string?> RemoteTagCommitAsync(string source, string tag)
    {
        var r = await GitRunner.RunAsync(Root, WithConfig(new[] { "ls-remote", "--tags", source, $"refs/tags/{tag}", $"refs/tags/{tag}^{{}}" }),
            env: GitRunner.NonInteractiveEnv);
        return r.Ok ? TagClobber.CommitFromLsRemote(r.Stdout, tag) : null;
    }

    /// <summary>手元のタグを、リモート (名前か URL) の同じ名前のタグで置き換える (そのタグだけを強制的にフェッチ)。</summary>
    public Task ReplaceTagFromRemoteAsync(string source, string tag) =>
        ExecAsync("fetch", "--no-tags", source, $"+refs/tags/{tag}:refs/tags/{tag}");

    /// <summary>自動フェッチ用: 現在のブランチの追跡先だけを非対話でフェッチする (失敗しても例外にしない)。</summary>
    public Task<GitResult> FetchBranchQuietAsync(string remote, string remoteBranch) =>
        GitRunner.RunAsync(Root, WithConfig(new[] { "fetch", "--no-tags", remote, remoteBranch }), env: GitRunner.NonInteractiveEnv);

    public Task PushAsync(string remote, string branch, bool setUpstream, bool force) =>
        ExecAsync(PushArgs(remote, branch, branch, setUpstream, force, followTags: false));

    public Task PushAsync(string remote, string branch, string remoteBranch, bool setUpstream, bool force, bool followTags) =>
        ExecAsync(PushArgs(remote, branch, remoteBranch, setUpstream, force, followTags));

    public static string[] PushArgs(string remote, string branch, string remoteBranch, bool setUpstream, bool force, bool followTags)
    {
        var args = new List<string> { "push" };
        if (setUpstream) args.Add("-u");
        if (force) args.Add("--force-with-lease");
        if (followTags) args.Add("--follow-tags");
        args.Add(remote);
        args.Add($"{branch}:{remoteBranch}");
        return args.ToArray();
    }

    public static string[] PullArgs(bool rebase, PullFastForward ff) =>
        rebase ? new[] { "pull", "--rebase" }
        : ff switch
        {
            PullFastForward.Never => new[] { "pull", "--no-rebase", "--no-ff" },
            PullFastForward.Only => new[] { "pull", "--no-rebase", "--ff-only" },
            _ => new[] { "pull", "--no-rebase", "--ff" },
        };

    public Task PushTagAsync(string remote, string tag) => ExecAsync("push", remote, "refs/tags/" + tag);

    // ------------------------------------------------------------------ 分岐の解決

    public Task<DivergenceInfo?> AnalyzeDivergenceAsync(string local, string upstream, string remote) =>
        DivergenceAnalyzer.AnalyzeAsync(Root, local, upstream, remote);

    /// <summary>スタッシュ一覧で「退避」を見分ける目印。</summary>
    public static string BackupPrefix => L("Edamichi 退避:");
    /// <summary>退避として扱う目印 (日本語・英語の表示で作ったもの、旧名のときのもの)。</summary>
    public static readonly string[] AllBackupPrefixes = { "Edamichi 退避:", "Edamichi backup:", "Sprig 退避:" };

    /// <summary>
    /// ブランチの先端を「Edamichi 退避」としてスタッシュに記録する (ブランチは増やさない・作業ツリーには触れない)。
    /// 記録した先端は stash の 1 番目の親 (^1) になり、そこへ reset すれば元に戻せる。戻り値は退避コミットの SHA。
    /// </summary>
    public async Task<string> CreateBackupStashAsync(string branch, string tipSha, string reason)
    {
        var tree = (await ExecAsync("rev-parse", tipSha + "^{tree}")).Stdout.Trim();
        var msg = $"{BackupPrefix} {branch} @ {tipSha[..8]} ({reason}) {DateTime.Now:yyyy-MM-dd HH:mm}";
        var index = (await ExecAsync("commit-tree", tree, "-p", tipSha, "-m", $"index on {branch}: {tipSha[..8]}")).Stdout.Trim();
        var w = (await ExecAsync("commit-tree", tree, "-p", tipSha, "-p", index, "-m", msg)).Stdout.Trim();
        await ExecAsync("stash", "store", "-m", msg, w);
        return w;
    }

    /// <summary>いまの状態。確認画面を出したときから変わっていないかを、実行の直前に比べる (分岐の解決・元に戻す)。</summary>
    public async Task<HeadStatus> GetHeadStatusAsync()
    {
        var refs = await GetRefsAsync();
        return new(refs.CurrentBranch ?? RebasingBranch(), refs.HeadSha, GetState(), (await QueryAsync("ls-files", "--unmerged")).Stdout.Length > 0);
    }

    /// <summary>
    /// 「Edamichi 退避」に記録したコミット tip に、いまのブランチを戻す。途中の操作は中止する。
    /// コミットしていない変更は先にスタッシュするので、戻ったら呼び出し側で取り出す (StashPopByShaAsync)。
    /// 未解決のコンフリクトがあるとスタッシュできないので、そのときの変更は捨てる。
    /// </summary>
    /// <param name="seen">確認画面に出した状態。いまと違えば、何もせずに中止する。</param>
    /// <param name="stashed">スタッシュしたら、その SHA を渡す (そのあとで失敗しても、変更の場所が分かるように)。</param>
    /// <param name="pending">分岐の解決で一時的にスタッシュし、まだ戻していない変更の SHA。</param>
    public async Task UndoToBackupAsync(string tip, HeadStatus seen, Action<string> stashed, string? pending = null)
    {
        if (await GetHeadStatusAsync() != seen)
            throw new InvalidOperationException(Terms.T(L("確認したあとにブランチの状態が変わったため、何もせずに中止しました。スタッシュの「Edamichi 退避」を右クリックして、もう一度戻してください")));
        if (seen.State != RepoState.Normal) await AbortAsync(seen.State);
        // コミットしていない変更とぶつかって止まると、CHERRY_PICK_HEAD がないまま記録だけが残り、次のチェリーピックを始められない
        else if (Directory.Exists(System.IO.Path.Combine(GitDir, "sequencer"))) await ExecAsync("cherry-pick", "--quit");

        bool conflicts = (await ExecAsync("ls-files", "--unmerged")).Stdout.Length > 0;
        if (!conflicts)
        {
            var before = await StashTopAsync();
            try { await StashForSwitchAsync(L("Edamichi: 元に戻す前の変更"), await UntrackedLostByResetAsync(tip)); }
            finally { if (await StashTopAsync() is { } sha && sha != before) stashed(sha); }   // 作ったあとで止まることもある (使用中のファイルなど)
        }
        // submodule.recurse が有効だと、サブモジュールの中のコミットしていない変更まで消す
        await ExecAsync("reset", "--hard", "--no-recurse-submodules", tip);
        if (conflicts && pending != null) await ClearRestoredUntrackedAsync(pending);
    }

    /// <summary>スタッシュを取り出す。stash@{n} の番号は、ほかで積み降ろしすると別のものを指すので、SHA で指定する。</summary>
    public async Task StashPopByShaAsync(string sha)
    {
        // GetRefsAsync は全ブランチの ↑↓ も数えるので遅く、待つ間に番号がずれやすい
        var args = new[] { "stash", "list", "--format=%gd%x1f%H" };
        var r = await QueryAsync(args);
        if (!r.Ok) throw new GitException(GitRunner.Display(args), r);
        await StashPopAsync(r.Stdout.Split('\n').Select(l => l.Split(US)).FirstOrDefault(f => f.Length == 2 && f[1] == sha)?[0]
            ?? throw new InvalidOperationException(Terms.T(L("スタッシュはありません。"))));
    }

    /// <summary>
    /// 未追跡のファイル (無視されるものも) のうち、reset --hard で rev に合わせると失われるもの。git は rev にだけあるファイルを書くとき、
    /// 同じ名前のファイルを確認なしに上書きし、同じ名前のフォルダは中身ごと消す。
    /// </summary>
    private async Task<List<string>> UntrackedLostByResetAsync(string rev)
    {
        var files = (await ExecAsync("diff", "--name-only", "-z", "--no-renames", "--diff-filter=A", "HEAD", rev)).Stdout
            .Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);   // 大文字と小文字を区別しないディスクもある
        if (files.Count == 0) return new();
        var folders = files.SelectMany(ParentsOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 末尾が / のものは別のリポジトリのフォルダ (サブモジュールなど) で、git は消さない
        return (await UntrackedFilesAsync()).Where(p => !p.EndsWith('/') && (files.Contains(p) || folders.Contains(p) || ParentsOf(p).Any(files.Contains))).ToList();
    }

    /// <summary>
    /// 追跡中のファイルをフォルダに、またはフォルダをファイルに置き換えた変更の、置き換えた側の未追跡のファイル
    /// (無視されるものも)。git stash push は、これを退避せずに消す。
    /// </summary>
    private async Task<List<string>> ReplacingPathsAsync()
    {
        var r = await QueryAsync("diff", "--name-only", "-z", "--no-renames", "--diff-filter=D", "HEAD");
        var gone = r.Ok ? r.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>();
        var replaced = gone.Where(p => Directory.Exists(FullPathOf(p))).Concat(gone.SelectMany(ParentsOf).Distinct().Where(p => File.Exists(FullPathOf(p)))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (replaced.Count == 0) return new();
        return (await UntrackedFilesAsync()).Where(p => replaced.Contains(p) || ParentsOf(p).Any(replaced.Contains)).ToList();
    }

    /// <summary>上のフォルダを、近い順に (a/b/c → a/b, a)。</summary>
    private static IEnumerable<string> ParentsOf(string path)
    {
        for (int i = path.LastIndexOf('/'); i > 0; i = path.LastIndexOf('/', i - 1)) yield return path[..i];
    }

    /// <summary>
    /// 戻しかけて止まったスタッシュの未追跡のファイルを片付ける (reset --hard では消えず、残っていると次に戻すときに git が止まる)。
    /// 書き換えてあれば、別のスタッシュとして残す。
    /// </summary>
    private async Task ClearRestoredUntrackedAsync(string stash)
    {
        if ((await GetRefsAsync()).Stashes.All(s => s.Sha != stash)) return;   // もうなければ、作業ツリーのファイルが最後の 1 つ
        var tree = await ProbeAsync("rev-parse", "-q", "--verify", stash + "^3^{tree}");
        if (!tree.Ok) return;   // 未追跡のファイルは入っていない
        var inStash = (await ExecAsync("ls-tree", "-r", "--name-only", "-z", stash + "^3")).Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var left = (await UntrackedFilesAsync()).Where(inStash.Contains).ToList();
        if (left.Count == 0 || !await StashForSwitchAsync(L("Edamichi: 元に戻す前の変更"), left)) return;
        if ((await ExecAsync("rev-parse", "stash@{0}^3^{tree}")).Stdout.Trim() == tree.Stdout.Trim()) await StashDropAsync("stash@{0}");
    }

    /// <summary>未追跡のファイル (無視されるものも)。</summary>
    private async Task<string[]> UntrackedFilesAsync() =>
        (await ExecAsync("ls-files", "--others", "-z")).Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>複数のコミットを古い順にチェリーピックする。</summary>
    public Task CherryPickManyAsync(IReadOnlyList<string> shasOldestFirst) =>
        ExecAsync(new[] { "cherry-pick" }.Concat(shasOldestFirst).ToArray());

    /// <summary>
    /// 強制プッシュ。リモートのブランチが expectedRemoteSha のままの時だけ上書きする
    /// (確認した後に他の人がプッシュしていたら止まる)。
    /// </summary>
    public Task ForcePushWithLeaseAsync(string remote, string local, string remoteBranch, string expectedRemoteSha) =>
        ExecAsync(ForcePushArgs(remote, local, remoteBranch, expectedRemoteSha));

    public static string[] ForcePushArgs(string remote, string local, string remoteBranch, string expectedRemoteSha) =>
        new[] { "push", $"--force-with-lease={remoteBranch}:{expectedRemoteSha}", remote, $"{local}:{remoteBranch}" };

    public Task StashAsync(string? message, bool includeUntracked)
    {
        var args = new List<string> { "stash", "push" };
        if (includeUntracked) args.Add("-u");
        if (!string.IsNullOrWhiteSpace(message)) { args.Add("-m"); args.Add(message); }
        return ExecAsync(args.ToArray());
    }

    /// <summary>いちばん新しいスタッシュのコミット (なければ null)。</summary>
    public async Task<string?> StashTopAsync()
    {
        var r = await ProbeAsync("rev-parse", "-q", "--verify", "refs/stash");
        return r.Ok ? r.Stdout.Trim() : null;
    }

    /// <summary>
    /// 切り替え・プルの前の退避。追跡中のファイルの変更だけを退避し、未追跡のファイルは untracked に挙げたもの
    /// (切り替えを止めているもの) と、追跡中のものを置き換えたものだけを退避する。ビルドの出力など大量の未追跡のファイルを巻き込まないため
    /// (使用中で消せないファイルがあると、git stash -u は途中で止まって半端な状態になる)。
    /// 戻り値: スタッシュを作ったか (退避するものがなければ false)。失敗したら GitException。
    /// </summary>
    public async Task<bool> StashForSwitchAsync(string message, IReadOnlyCollection<string>? untracked = null)
    {
        var before = await StashTopAsync();
        var args = new List<string> { "stash", "push" };
        byte[]? stdin = null;
        var others = await ReplacingPathsAsync();
        if (untracked != null) others.AddRange(untracked);
        if (others.Count > 0)
        {
            static byte[] Pathspecs(IEnumerable<string> paths) => System.Text.Encoding.UTF8.GetBytes(string.Join("\0", Lit(paths.Distinct())));
            var paths = await TrackedChangedPathsAsync();
            // ステージ済みの削除は、渡しても一致するものがなく git が止まるので、ステージを外す。
            // 同じ名前のフォルダに置き換えてあれば中のファイルと一致し、外すと逆に取り出せなくなる
            var folders = paths.SelectMany(ParentsOf).ToHashSet(StringComparer.Ordinal);
            var deleted = (await QueryAsync("diff", "--cached", "--name-only", "-z", "--no-renames", "--diff-filter=D")).Stdout
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(p => !folders.Contains(p)).ToList();
            if (deleted.Count > 0) await ExecWithInputAsync(Pathspecs(deleted), "reset", "-q", "--pathspec-from-file=-", "--pathspec-file-nul");
            args.Add("-a");   // -u だと、無視されるファイルを渡したときに止まる。退避するのは渡したパスだけ
            args.Add("--pathspec-from-file=-");
            args.Add("--pathspec-file-nul");
            stdin = Pathspecs(paths.Concat(others));
        }
        args.Add("-m"); args.Add(message);
        var r = await RunCoreAsync(args.ToArray(), stdin, quiet: false);
        if (!r.Ok) throw new GitException(GitRunner.Display(args), r);
        return await StashTopAsync() != before;
    }

    /// <summary>
    /// プルで取り込むファイルと同じ名前の未追跡のファイル (プルを止めるので、プルの前の退避に含める)。
    /// 取り込むファイルは、最後のフェッチの時点の上流までに変わったもの (git diff HEAD...@{u})。
    /// </summary>
    public async Task<List<string>> UntrackedIncomingAsync()
    {
        var inc = await QueryAsync("diff", "--name-only", "-z", "--no-renames", "HEAD...@{u}");
        if (!inc.Ok) return new();
        var set = new HashSet<string>(inc.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
        if (set.Count == 0) return new();
        var others = await QueryAsync("ls-files", "--others", "--exclude-standard", "-z");
        return others.Ok ? others.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(set.Contains).ToList() : new();
    }

    /// <summary>追跡中のファイルのうち、変更のあるもの (ステージ済み・未ステージの両方。名前の変更は元と先の両方)。</summary>
    private async Task<List<string>> TrackedChangedPathsAsync()
    {
        var list = new List<string>();
        foreach (var cached in new[] { true, false })
        {
            var a = new List<string> { "diff", "--name-only", "-z", "--no-renames" };
            if (cached) a.Add("--cached");
            var r = await QueryAsync(a.ToArray());
            if (r.Ok) list.AddRange(r.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries));
        }
        return list.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// checkout / merge の「未追跡のファイルが上書きされる」の出力から、そのファイルの一覧
    /// ("The following untracked working tree files would be overwritten by ..." の下のタブで字下げされた行)。
    /// </summary>
    public static List<string> UntrackedBlockingFiles(string output)
    {
        var list = new List<string>();
        bool inUntracked = false;
        foreach (var line in output.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith('\t')) { if (inUntracked && line.Trim().Length > 0) list.Add(line.Trim()); continue; }
            inUntracked = line.Contains("untracked working tree files would be", StringComparison.OrdinalIgnoreCase);
        }
        return list.Distinct().ToList();
    }

    /// <summary>
    /// 一覧で選んだスタッシュの、いまの名前 (stash@{n})。もうなければ例外。
    /// 番号は、ほかで積み降ろしすると別のものを指すので、取り出す・削除する直前に SHA から引き直す。
    /// </summary>
    public async Task<string> StashNameAsync(StashInfo s)
    {
        // GetRefsAsync は全ブランチの ↑↓ も数えるので遅く、待つ間に番号がずれやすい
        var args = new[] { "stash", "list", "--format=%gd%x1f%H" };
        var r = await QueryAsync(args);
        if (!r.Ok) throw new GitException(GitRunner.Display(args), r);
        return r.Stdout.Split('\n').Select(l => l.Split(US)).FirstOrDefault(f => f.Length == 2 && f[1] == s.Sha)?[0]
               ?? throw new InvalidOperationException(L("選んだスタッシュは、もうありません (ほかで取り出したか、削除されました)"));
    }

    public Task StashPopAsync(string name) => ExecAsync("stash", "pop", name);
    public Task StashApplyAsync(string name) => ExecAsync("stash", "apply", name);
    public Task StashDropAsync(string name) => ExecAsync("stash", "drop", name);

    public static async Task<GitResult> CloneAsync(string url, string dest, IReadOnlyList<string>? configArgs = null)
    {
        var parent = System.IO.Path.GetDirectoryName(dest) ?? dest;
        Directory.CreateDirectory(parent);
        return await GitRunner.RunAsync(parent, (configArgs ?? Array.Empty<string>()).Concat(new[] { "clone", "--progress", url, dest }).ToArray());
    }

    private static string[] Concat(string[] head, IEnumerable<string> tail) => head.Concat(tail).ToArray();

    /// <summary>
    /// パスを、書いてあるとおりの名前として git に渡す。そのまま渡すと [ ] * ? がワイルドカードになり、
    /// 「a[1].txt」の破棄が「a1.txt」まで巻き込む (先頭が : の名前も、特別な指定として読まれる)。
    /// top: ルートからのパスとして読ませる。ないと、絶対パスの形の名前がリポジトリの中かをディスクで調べる (Windows では共有フォルダに接続する)。
    /// </summary>
    private static string Lit(string path) => ":(top,literal)" + path;
    private static IEnumerable<string> Lit(IEnumerable<string> paths) => paths.Select(Lit);
}
