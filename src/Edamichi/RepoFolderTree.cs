namespace Edamichi;

/// <summary>「リポジトリのフォルダ」のツリーの行 (登録したフォルダ / 途中のフォルダ / リポジトリ)。</summary>
public sealed record RepoFolderEntry(string Name, string Path, string Desc = "", bool IsRepo = false, bool IsRoot = false, int Depth = 0)
{
    public List<RepoFolderEntry> Children { get; } = new();

    /// <summary>
    /// 登録したフォルダの行を作る。絞り込みなし: フォルダの階層どおりのツリー / 絞り込みあり: 名前に一致したリポジトリだけを平らに並べる。
    /// </summary>
    public static RepoFolderEntry Build(string root, IReadOnlyList<string> repos, string filter)
    {
        root = root.TrimEnd('\\', '/');
        bool rootIsRepo = repos.Count == 1 && string.Equals(repos[0].TrimEnd('\\', '/'), root, StringComparison.OrdinalIgnoreCase);
        // 登録したフォルダは同じ名前 (C:\Repos と D:\Repos など) がありうるのでフルパスで出す
        var node = new RepoFolderEntry(rootIsRepo && System.IO.Path.GetFileName(root) is { Length: > 0 } n ? n : root, root,
            rootIsRepo ? root : L($"{repos.Count} 件"), IsRepo: rootIsRepo, IsRoot: true);
        if (rootIsRepo) return node;
        var sep = System.IO.Path.DirectorySeparatorChar;
        foreach (var repo in repos)
        {
            var rel = System.IO.Path.GetRelativePath(root, repo);
            var parts = rel.Split('\\', '/');
            if (filter.Length > 0)
            {
                if (!parts[^1].Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                node.Children.Add(new RepoFolderEntry(parts[^1], repo, parts.Length > 1 ? string.Join(sep, parts[..^1]) : "", IsRepo: true, Depth: 1));
                continue;
            }
            var parent = node;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                var dir = System.IO.Path.Combine(root, string.Join(sep, parts[..(i + 1)]));
                var next = parent.Children.FirstOrDefault(c => !c.IsRepo && string.Equals(c.Path, dir, StringComparison.OrdinalIgnoreCase));
                if (next == null) { next = new RepoFolderEntry(parts[i], dir, Depth: i + 1); parent.Children.Add(next); }
                parent = next;
            }
            parent.Children.Add(new RepoFolderEntry(parts[^1], repo, IsRepo: true, Depth: parts.Length));
        }
        Sort(node);
        return node;

        // 同じ階層ではフォルダを先に、名前の順
        static void Sort(RepoFolderEntry n)
        {
            var sorted = n.Children.OrderBy(c => c.IsRepo).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
            n.Children.Clear();
            n.Children.AddRange(sorted);
            foreach (var c in n.Children) Sort(c);
        }
    }
}
