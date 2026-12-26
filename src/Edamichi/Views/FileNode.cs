using System.ComponentModel;

namespace Edamichi.Views;

/// <summary>ファイルブラウザのツリーの行 (フォルダ / ファイル)。</summary>
public sealed class FileNode : INotifyPropertyChanged
{
    public required string Name { get; init; }
    /// <summary>リポジトリのルートからのパス ("/" 区切り)。</summary>
    public required string Path { get; init; }
    public bool IsDir { get; init; }
    /// <summary>絞り込み中に出すフォルダ ("src/Views")。</summary>
    public string Desc { get; init; } = "";
    /// <summary>作業フォルダでの変更 ("M" 変更 / "A" 追加 / "?" 未追跡 / "" なし)。</summary>
    public string Status { get; set; } = "";
    public List<FileNode> Children { get; } = new();
    /// <summary>行の字下げ (TreeViewItem のテンプレートが使う)。絞り込み中は 0。</summary>
    public int Depth { get; init; }
    public double Indent => Depth * 14;

    private bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set { _expanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Glyph))); }
    }

    private bool _selected;
    public bool IsSelected
    {
        get => _selected;
        set { _selected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
    }

    public string Glyph => IsDir ? (IsExpanded ? "" : "") : FileText.IsImage(Path) ? "" : "";
    public string StatusText => Status switch { "M" => "M", "A" => "A", "?" => "U", _ => "" };
    public string StatusTip => Status switch { "M" => L("変更あり (まだコミットしていない)"), "A" => L("追加 (まだコミットしていない)"), "?" => L("未追跡 (Git にまだ追加していない)"), _ => "" };
    /// <summary>WPF の Visibility の名前 (バインディングが変換する)。</summary>
    public string StatusVisibility => Status.Length > 0 ? "Visible" : "Collapsed";
    public int FileCount => IsDir ? Children.Sum(c => c.IsDir ? c.FileCount : 1) : 1;

    public event PropertyChangedEventHandler? PropertyChanged;

    // ---- 組み立て

    public const int FilterLimit = 500;

    /// <summary>フォルダの階層どおりのツリー (同じ階層ではフォルダを先に、名前の順)。</summary>
    public static List<FileNode> BuildTree(IEnumerable<string> files, IReadOnlyDictionary<string, string>? status = null, ISet<string>? expanded = null)
    {
        var root = new FileNode { Name = "", Path = "", IsDir = true };
        var dirs = new Dictionary<string, FileNode>(StringComparer.Ordinal) { [""] = root };
        foreach (var f in files.OrderBy(f => f, FileTree.PathComparer.Instance))
        {
            int slash = f.LastIndexOf('/');
            var parent = Dir(slash < 0 ? "" : f[..slash]);
            parent.Children.Add(new FileNode { Name = f[(slash + 1)..], Path = f, Depth = f.Count(ch => ch == '/'), Status = status != null && status.TryGetValue(f, out var s) ? s : "" });
        }
        // 変更のあるファイルを含むフォルダにも印を付ける
        if (status is { Count: > 0 }) Mark(root);
        return root.Children;

        FileNode Dir(string path)
        {
            if (dirs.TryGetValue(path, out var d)) return d;
            int slash = path.LastIndexOf('/');
            var parent = Dir(slash < 0 ? "" : path[..slash]);
            d = new FileNode { Name = path[(slash + 1)..], Path = path, IsDir = true, Depth = path.Count(ch => ch == '/'), IsExpanded = expanded?.Contains(path) == true };
            parent.Children.Add(d);
            dirs[path] = d;
            return d;
        }

        static bool Mark(FileNode n)
        {
            if (!n.IsDir) return n.Status.Length > 0;
            bool any = false;
            foreach (var c in n.Children) any |= Mark(c);
            if (any && n.Path.Length > 0) n.Status = "M";
            return any;
        }
    }

    /// <summary>絞り込み: ファイル名 (なければパス) に一致するファイルを平らに並べる (ファイル名に一致するものを先に)。</summary>
    public static List<FileNode> BuildFiltered(IEnumerable<string> files, string filter, IReadOnlyDictionary<string, string>? status = null)
    {
        static string NameOf(string f) => f[(f.LastIndexOf('/') + 1)..];
        return files
            .Select(f => (f, name: NameOf(f).Contains(filter, StringComparison.OrdinalIgnoreCase), path: f.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .Where(x => x.name || x.path)
            .OrderBy(x => x.name ? 0 : 1).ThenBy(x => x.f, FileTree.PathComparer.Instance)
            .Take(FilterLimit)
            .Select(x =>
            {
                int slash = x.f.LastIndexOf('/');
                return new FileNode
                {
                    Name = x.f[(slash + 1)..], Path = x.f, Desc = slash < 0 ? "" : x.f[..slash],
                    Status = status != null && status.TryGetValue(x.f, out var s) ? s : "",
                };
            })
            .ToList();
    }

    /// <summary>開いているフォルダ。</summary>
    public static HashSet<string> ExpandedPaths(IEnumerable<FileNode> nodes)
    {
        var set = new HashSet<string>();
        void Walk(IEnumerable<FileNode> ns) { foreach (var n in ns) if (n.IsDir) { if (n.IsExpanded) set.Add(n.Path); Walk(n.Children); } }
        Walk(nodes);
        return set;
    }
}
