using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>ツリー表示のフォルダの行 (ファイルのない 1 段だけのフォルダは「src/Views」のようにまとめる)。</summary>
public sealed class FolderRow
{
    /// <summary>表示名 (まとめたときは "src/Views")。</summary>
    public required string Name { get; init; }
    /// <summary>リポジトリのルートからのフォルダのパス ("src/Views")。</summary>
    public required string Path { get; init; }
    /// <summary>どの一覧の行か ("u" 未ステージ / "s" ステージ済み / "c" コミットの変更ファイル)。</summary>
    public required string List { get; init; }
    public double TreeIndent { get; init; }
    public bool IsExpanded { get; init; }
    /// <summary>このフォルダの下のすべてのファイル。</summary>
    public List<FileItem> Files { get; init; } = new();
    public string Key => List + ":" + Path;
    public string Chevron => IsExpanded ? "" : "";
    public string CountText => Files.Count.ToString(CultureInfo.InvariantCulture);
    public string ToolTip => L($"{Path}/  ({Files.Count} ファイル)\nクリックで選ぶとフォルダの中のファイルをまとめて操作、▸ で開く / 閉じる");
}

/// <summary>
/// 変更ファイルの並び順とツリー表示。
/// 並び順: フォルダごとに比べ、同じ階層ではフォルダを先に、名前は大文字小文字を区別せずに並べる (ツリーを上から読んだ順)。
/// </summary>
public static class FileTree
{
    public const double IndentStep = 14;

    /// <summary>並び順の比較 (フォルダが先) (src/a/x.cs → src/b.cs → README.md)。</summary>
    public sealed class PathComparer : IComparer<string>
    {
        public static readonly PathComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x == null) return -1;
            if (y == null) return 1;
            var a = x.Split('/');
            var b = y.Split('/');
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                bool aDir = i < a.Length - 1, bDir = i < b.Length - 1;
                if (aDir != bDir) return aDir ? -1 : 1;   // 同じ階層ではフォルダが先
                var c = string.Compare(a[i], b[i], StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = string.CompareOrdinal(a[i], b[i]);
                if (c != 0) return c;
            }
            return a.Length.CompareTo(b.Length);
        }
    }

    public static List<FileItem> Sort(IEnumerable<FileItem> files) =>
        files.OrderBy(f => f.Path, PathComparer.Instance).ToList();

    private sealed class Node
    {
        public string Name = "";
        public string Path = "";
        public SortedDictionary<string, Node> Dirs = new(StringComparer.OrdinalIgnoreCase);
        public List<FileItem> Files = new();
        public IEnumerable<FileItem> All() => Dirs.Values.SelectMany(d => d.All()).Concat(Files);
    }

    /// <summary>
    /// 一覧に並べる行を作る。mode が "tree" ならフォルダの行を挟んだツリー、それ以外は並べ替えたファイルだけ。
    /// collapsed: 閉じているフォルダ (FolderRow.Key)。
    /// </summary>
    public static List<object> Rows(List<FileItem> files, string mode, string list, ISet<string> collapsed)
    {
        var sorted = Sort(files);
        if (mode != "tree")
        {
            foreach (var f in sorted) f.TreeIndent = 0;
            return sorted.Cast<object>().ToList();
        }
        var root = new Node();
        foreach (var f in sorted)
        {
            var parts = f.Path.TrimEnd('/').Split('/');
            var n = root;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (!n.Dirs.TryGetValue(parts[i], out var c))
                {
                    c = new Node { Name = parts[i], Path = n.Path.Length == 0 ? parts[i] : n.Path + "/" + parts[i] };
                    n.Dirs[parts[i]] = c;
                }
                n = c;
            }
            n.Files.Add(f);
        }
        var rows = new List<object>();
        void Walk(Node n, int depth)
        {
            foreach (var d0 in n.Dirs.Values)
            {
                // ファイルがなく、フォルダが 1 つだけのフォルダはまとめる (src/Views)
                var d = d0;
                var name = d.Name;
                while (d.Files.Count == 0 && d.Dirs.Count == 1)
                {
                    d = d.Dirs.Values.First();
                    name += "/" + d.Name;
                }
                var row = new FolderRow
                {
                    Name = name, Path = d.Path, List = list, TreeIndent = depth * IndentStep,
                    IsExpanded = !collapsed.Contains(list + ":" + d.Path), Files = d.All().ToList(),
                };
                rows.Add(row);
                if (row.IsExpanded) Walk(d, depth + 1);
            }
            foreach (var f in n.Files)
            {
                f.TreeIndent = depth * IndentStep + (depth > 0 || n.Dirs.Count > 0 || root.Dirs.Count > 0 ? 16 : 0);
                rows.Add(f);
            }
        }
        Walk(root, 0);
        return rows;
    }

    /// <summary>選んだ行のファイル (フォルダはその中のすべてのファイル)。重複は除く。</summary>
    public static List<FileItem> Expand(System.Collections.IEnumerable selected)
    {
        var seen = new HashSet<string>();
        var list = new List<FileItem>();
        foreach (var o in selected)
        {
            IEnumerable<FileItem> fs = o switch
            {
                FileItem f => new[] { f },
                FolderRow r => r.Files,
                _ => Array.Empty<FileItem>(),
            };
            foreach (var f in fs) if (seen.Add(f.Path)) list.Add(f);
        }
        return list;
    }

    public static string KeyOf(object o) => o switch
    {
        FileItem f => "f:" + f.Path,
        FolderRow r => "d:" + r.Path,
        _ => "",
    };
}

/// <summary>ファイルの行とフォルダの行でテンプレートを切り替える。</summary>
public sealed class FileRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? FileTemplate { get; set; }
    public DataTemplate? FolderTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is FolderRow ? FolderTemplate : FileTemplate;
}
