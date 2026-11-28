namespace Edamichi.Git;

/// <summary>
/// 指定したフォルダの中の Git リポジトリを探す (「リポジトリのフォルダ」)。
/// .git (フォルダ、またはワークツリー・サブモジュールの .git ファイル) があるフォルダをリポジトリとし、その中へは降りない。
/// </summary>
public static class RepoScanner
{
    /// <summary>既定で降りる深さ (指定したフォルダの直下 = 1)。</summary>
    public const int DefaultDepth = 4;

    // 中にリポジトリがないことが分かっている、大きくなりがちなフォルダ
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "packages", "dist", "build", "target", "vendor", "__pycache__", "venv",
        "$RECYCLE.BIN", "System Volume Information", "Windows", "Program Files", "Program Files (x86)", "AppData",
    };

    public static bool IsRepo(string dir)
    {
        var git = Path.Combine(dir, ".git");
        return Directory.Exists(git) || File.Exists(git);
    }

    /// <summary>リポジトリのフォルダ (フルパス、並びはパスの順)。フォルダ自体がリポジトリならそれだけ。</summary>
    public static List<string> Scan(string root, int maxDepth = DefaultDepth, CancellationToken ct = default)
    {
        var found = new List<string>();
        root = root.TrimEnd('\\', '/');
        if (!Directory.Exists(root)) return found;
        if (IsRepo(root)) { found.Add(root); return found; }
        Walk(root, 1);
        // フォルダの区切りを先に並べる (work\api が worktree より前)
        found.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Replace('\\', '\u0001'), b.Replace('\\', '\u0001')));
        return found;

        void Walk(string dir, int depth)
        {
            if (depth > maxDepth || ct.IsCancellationRequested) return;
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(dir).ToList(); }
            catch { return; }   // アクセスできないフォルダ
            foreach (var sub in subs)
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') || Skip.Contains(name)) continue;
                try
                {
                    var attr = File.GetAttributes(sub);
                    if (attr.HasFlag(FileAttributes.Hidden) || attr.HasFlag(FileAttributes.System) || attr.HasFlag(FileAttributes.ReparsePoint)) continue;
                }
                catch { continue; }
                if (IsRepo(sub)) found.Add(sub);
                else Walk(sub, depth + 1);
            }
        }
    }

    public static Task<List<string>> ScanAsync(string root, int maxDepth = DefaultDepth, CancellationToken ct = default) =>
        Task.Run(() => Scan(root, maxDepth, ct), ct);
}
