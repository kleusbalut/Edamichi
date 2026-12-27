using Edamichi.Graph;
using System.Globalization;

namespace Edamichi.Git;

public enum RefKind { Head, LocalBranch, RemoteBranch, Tag, Stash, PullRequest }

public sealed class RefBadge
{
    public RefBadge(string name, RefKind kind, bool isCurrent = false)
    {
        Name = name;
        Kind = kind;
        IsCurrent = isCurrent;
    }

    public string Name { get; }
    public RefKind Kind { get; }
    public bool IsCurrent { get; }
    public string Display => Kind switch
    {
        RefKind.Tag => "🏷 " + Name,
        RefKind.PullRequest => "PR " + Name,
        _ => IsCurrent ? "✓ " + Name : Name,
    };
    /// <summary>PR バッジの番号 (RefKind.PullRequest のとき)。</summary>
    public int Number { get; init; }
    public string? ToolTipText { get; init; }
}

public sealed class CommitInfo
{
    public required string Sha { get; init; }
    public required string[] Parents { get; init; }
    public required string Author { get; init; }
    public required string AuthorEmail { get; init; }
    public required DateTimeOffset Date { get; init; }
    public required string Subject { get; init; }
    public List<RefBadge> Refs { get; init; } = new();
    public GraphRow? Graph { get; set; }
    public bool IsHead { get; set; }

    public string ShortSha => Sha.Length > 8 ? Sha[..8] : Sha;
    public string DateText => Date.LocalDateTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
    public bool IsMerge => Parents.Length > 1;
    public bool HasRefs => Refs.Count > 0;
}

public sealed class BranchInfo
{
    public required string Name { get; init; }        // main, feature/x, origin/main
    public required string FullRef { get; init; }     // refs/heads/main
    public required string Sha { get; init; }
    public RefKind Kind { get; init; }
    public string? Upstream { get; init; }
    public int Ahead { get; init; }
    public int Behind { get; init; }
    public bool IsCurrent { get; init; }
    public string? Remote { get; init; }               // リモートブランチのみ
    /// <summary>リモート名を除いた名前 (origin/feature/x → feature/x)。</summary>
    public string ShortName => Remote != null && Name.StartsWith(Remote + "/", StringComparison.Ordinal) ? Name[(Remote.Length + 1)..] : Name;
}

public sealed class StashInfo
{
    public required string Name { get; init; }   // stash@{0}
    public required string Sha { get; init; }
    public required string Message { get; init; }
    /// <summary>スタッシュした時点の HEAD (1 番目の親)。「Edamichi 退避」ではブランチの先端。</summary>
    public string? BaseSha { get; init; }
    /// <summary>分岐の解決などで作った「Edamichi 退避」(変更ではなく、ブランチの状態の記録)。</summary>
    public bool IsBackup => GitRepo.AllBackupPrefixes.Any(Message.Contains);
}

/// <summary>いまのブランチ (リベース中は、リベースしているブランチ)・HEAD・途中の操作・未解決のコンフリクトの有無。</summary>
public sealed record HeadStatus(string? Branch, string? Sha, RepoState State, bool HasConflicts);

public sealed class RefsSnapshot
{
    public List<BranchInfo> Locals { get; } = new();
    public List<BranchInfo> Remotes { get; } = new();
    public List<BranchInfo> Tags { get; } = new();
    public List<string> RemoteNames { get; } = new();
    public List<StashInfo> Stashes { get; } = new();
    /// <summary>このリポジトリのワークツリー (git worktree list。先頭がメインのワークツリー)。</summary>
    public List<WorktreeInfo> Worktrees { get; } = new();
    public string? CurrentBranch { get; set; }
    public string? HeadSha { get; set; }

    public BranchInfo? Current => Locals.FirstOrDefault(b => b.IsCurrent);

    /// <summary>このブランチをチェックアウトしている、ほかのワークツリー (なければ null)。</summary>
    public WorktreeInfo? WorktreeOf(string branch) => Worktrees.FirstOrDefault(w => !w.IsCurrent && w.Branch == branch);

    /// <summary>既定の作成先: メインのワークツリーの隣に「リポジトリ名-ブランチ名」。</summary>
    public string DefaultWorktreePath(string root, string branch)
    {
        var main = Worktrees.FirstOrDefault(w => w.IsMain)?.Path ?? root;
        var parent = System.IO.Path.GetDirectoryName(main.TrimEnd('\\', '/')) ?? main;
        var safe = new string(branch.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) || c is '/' or ':' ? '-' : c).ToArray()).Trim('-', '.');
        var baseName = System.IO.Path.GetFileName(main.TrimEnd('\\', '/')) + "-" + (safe.Length > 0 ? safe : "worktree");
        var path = System.IO.Path.Combine(parent, baseName);
        for (int i = 2; Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any(); i++) path = System.IO.Path.Combine(parent, $"{baseName}-{i}");
        return path;
    }
}

public enum RepoState { Normal, Merging, Rebasing, CherryPicking, Reverting }

/// <summary>ワークツリー 1 つ分 (git worktree list --porcelain)。</summary>
public sealed class WorktreeInfo
{
    public required string Path { get; init; }
    /// <summary>チェックアウト中のブランチ (refs/heads/ を除いたもの)。切り離しや bare なら null。</summary>
    public string? Branch { get; init; }
    public string? Head { get; init; }
    /// <summary>メインのワークツリー (リポジトリを作った場所。削除できない)。</summary>
    public bool IsMain { get; init; }
    /// <summary>いま開いているワークツリー。</summary>
    public bool IsCurrent { get; init; }
    public bool IsBare { get; init; }
    public bool IsDetached { get; init; }
    public bool IsLocked { get; init; }
    /// <summary>フォルダがなくなっている (git worktree prune で記録を消せる)。</summary>
    public bool IsPrunable { get; init; }
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/'));
    /// <summary>名前の後ろに出すもの (ブランチ、なければコミット)。</summary>
    public string Detail => IsPrunable ? L("フォルダなし") : Branch ?? (IsBare ? "bare" : Head is { Length: >= 7 } h ? h[..7] : "");
    /// <summary>一覧の行の説明。</summary>
    public string Tip => Name + (IsMain ? L(" (メイン)") : "") + (Detail.Length > 0 ? "  (" + Detail + ")" : "") + "\n" + Path
            + (IsMain ? L("\nメインのワークツリー") : "")
            + (IsCurrent ? L("\nいま開いているワークツリー") : L("\nダブルクリックでタブで開きます"))
            + (IsLocked ? L("\nロック中 (git worktree lock)") : "")
            + (IsPrunable ? L("\nフォルダが見つかりません。右クリック →「記録を整理」で消せます") : "");
}

/// <summary>プル (マージ) 時の fast-forward の扱い。Allow = 可能なら FF (--ff) / Never = 常にマージコミット (--no-ff) / Only = FF できなければ中止 (--ff-only)。</summary>
public enum PullFastForward { Allow, Never, Only }

/// <summary>マージの方法。Default = 可能なら fast-forward / NoFf = 常にマージコミット / Squash = 1 つの変更としてステージ (コミットは自分で)。</summary>
public enum MergeMode { Default, NoFf, Squash }

public sealed class StatusEntry
{
    public required string Path { get; init; }
    public string? OrigPath { get; init; }
    public char Index { get; init; }   // X
    public char Work { get; init; }    // Y

    public bool IsUntracked => Index == '?' && Work == '?';
    public bool IsConflict =>
        Index == 'U' || Work == 'U' || (Index == 'A' && Work == 'A') || (Index == 'D' && Work == 'D');
    public bool HasStaged => !IsUntracked && !IsConflict && Index != ' ';
    public bool HasUnstaged => IsUntracked || IsConflict || Work != ' ';
}

/// <summary>ファイル一覧に表示する1行。</summary>
public sealed class FileItem
{
    public required string Path { get; init; }
    public string? OrigPath { get; init; }
    public required char Status { get; init; }   // A M D R C U ?
    public bool Staged { get; init; }
    public bool Untracked => Status == '?';
    /// <summary>コンフリクト時の git status の 2 文字 (UU / UD / DU / AA など)。</summary>
    public string? ConflictCode { get; init; }
    public bool IsConflict => Status == 'U';
    /// <summary>Git LFS で管理しているファイル (属性 filter=lfs)。一覧に「LFS」の印を出す。</summary>
    public bool IsLfs { get; set; }

    /// <summary>
    /// サブモジュールの中のファイルなら、そのサブモジュールのパス ("FlipImage")。Path はルートからのパスのまま ("FlipImage/src/a.cs")。
    /// ステージ・コミットなどはサブモジュールのリポジトリに対して行う。
    /// </summary>
    public string? Module { get; init; }
    /// <summary>サブモジュールのリポジトリからのパス (サブモジュールの中のファイルでなければ Path)。</summary>
    public string InnerPath => Module != null && Path.StartsWith(Module + "/", StringComparison.Ordinal) ? Path[(Module.Length + 1)..] : Path;
    /// <summary>行の種類。null = ファイル / "pointer" = サブモジュールのコミットの記録 / "nested" = 親に登録していない入れ子のリポジトリ。</summary>
    public string? Special { get; init; }
    public bool IsPointer => Special == "pointer";
    public bool IsNested => Special == "nested";
    /// <summary>名前の右に出す印 (サブモジュールの名前など)。</summary>
    public string? Chip { get; init; }
    public string? ChipTip { get; init; }
    /// <summary>名前の後ろに薄く出す補足 ("ee7f8a0 → 3a8ca03" など)。</summary>
    public string? Note { get; init; }

    /// <summary>サブモジュールのリポジトリで扱うための行 (パスをサブモジュールからのパスにする)。</summary>
    public FileItem ForInner() => Module == null ? this : new FileItem
    {
        Path = InnerPath,
        OrigPath = OrigPath != null && OrigPath.StartsWith(Module + "/", StringComparison.Ordinal) ? OrigPath[(Module.Length + 1)..] : OrigPath,
        Status = Status, Staged = Staged, ConflictCode = ConflictCode, IsLfs = IsLfs,
    };

    public string FileName => System.IO.Path.GetFileName(Path.TrimEnd('/'));
    /// <summary>フォルダの部分 ("src/Login")。ルート直下なら空。OS によらず "/" で区切る (Linux 版でも同じ結果にするため)。末尾の / (フォルダの行) は除いて考える。</summary>
    public string Directory
    {
        get
        {
            var p = Path.TrimEnd('/');
            int i = p.LastIndexOf('/');
            return i > 0 ? p[..i] : "";
        }
    }
    /// <summary>パスを含めて表示するときの前の部分 ("src/Login/")。ルート直下なら空。</summary>
    public string DirectoryPrefix => Directory.Length > 0 ? Directory + "/" : "";
    public string StatusLabel => Status switch
    {
        '?' => "+",
        _ => Status.ToString(),
    };
    public string ToolTip => OrigPath != null ? $"{OrigPath} → {Path}" : Path;
    /// <summary>ツリー表示での字下げ (ピクセル)。一覧の表示用。</summary>
    public double TreeIndent { get; set; }

    /// <summary>git status の 1 行から、未ステージ (staged = false) / ステージ済みの一覧の行を作る。</summary>
    public static FileItem FromStatus(StatusEntry e, bool staged) => staged
        ? new FileItem { Path = e.Path, OrigPath = e.OrigPath, Status = e.Index, Staged = true }
        : new FileItem
        {
            Path = e.Path,
            Status = e.IsUntracked ? '?' : e.IsConflict ? 'U' : e.Work,
            ConflictCode = e.IsConflict ? $"{e.Index}{e.Work}" : null,
            Staged = false,
        };
}

public sealed class CommitDetail
{
    public required string Sha { get; init; }
    public required string[] Parents { get; init; }
    public required string Author { get; init; }
    public required string AuthorEmail { get; init; }
    public required DateTimeOffset AuthorDate { get; init; }
    public required string Committer { get; init; }
    public required DateTimeOffset CommitDate { get; init; }
    public required string Message { get; init; }
    public List<FileItem> Files { get; init; } = new();
}
