namespace Edamichi.Git;

/// <summary>.gitignore のパターンを作る・追記する (画面に依存しない部分)。</summary>
public static class GitIgnore
{
    /// <summary>
    /// リポジトリのルートからのパスを、そのパスだけに一致するパターンにする ("/src/a b.txt"、フォルダは "/bin/")。
    /// 先頭の / でルートに固定する。* ? [ \ と先頭の # ! と末尾の空白は \ で打ち消す。
    /// </summary>
    public static string PatternFor(string path, bool folder)
    {
        var p = path.Replace('\\', '/').Trim('/');
        var sb = new System.Text.StringBuilder("/");
        foreach (var c in p)
        {
            if (c is '*' or '?' or '[' or '\\') sb.Append('\\');
            sb.Append(c);
        }
        // 末尾の空白は無視されるので打ち消す
        int end = sb.Length;
        while (end > 1 && sb[end - 1] == ' ') end--;
        if (end < sb.Length) { var tail = sb.Length - end; sb.Length = end; for (int i = 0; i < tail; i++) sb.Append("\\ "); }
        if (folder) sb.Append('/');
        return sb.ToString();
    }

    /// <summary>拡張子のパターン ("*.psd")。拡張子がなければ null。</summary>
    public static string? ExtensionPattern(string path)
    {
        var ext = System.IO.Path.GetExtension(path.TrimEnd('/'));
        if (string.IsNullOrEmpty(ext) || ext == ".") return null;
        if (ext.IndexOfAny(new[] { '*', '?', '[', '\\', ' ' }) >= 0) return null;
        return "*" + ext;
    }

    /// <summary>
    /// 選んだフォルダとファイルからパターンを作る。選んだフォルダの中のファイルは、フォルダのパターンでまとめる (重複させない)。
    /// </summary>
    public static List<string> PatternsFor(IEnumerable<string> folders, IEnumerable<string> files)
    {
        var dirs = folders.Select(d => d.Replace('\\', '/').Trim('/')).Where(d => d.Length > 0).Distinct().ToList();
        // 選んだフォルダの中のフォルダは外側でまとめる
        dirs = dirs.Where(d => !dirs.Any(o => o != d && d.StartsWith(o + "/", StringComparison.Ordinal))).ToList();
        var list = dirs.Select(d => PatternFor(d, folder: true)).ToList();
        foreach (var f in files.Select(f => f.Replace('\\', '/').Trim('/')).Distinct())
            if (!dirs.Any(d => f.StartsWith(d + "/", StringComparison.Ordinal))) list.Add(PatternFor(f, folder: false));
        return list;
    }

    /// <summary>
    /// 既にある .gitignore の内容に、まだない行だけを足した内容を返す (改行は元のファイルに合わせる)。added に足した行。
    /// </summary>
    public static string Append(string existing, IEnumerable<string> patterns, out List<string> added)
    {
        var nl = existing.Contains("\r\n") ? "\r\n" : "\n";
        var have = existing.Split('\n').Select(l => l.TrimEnd('\r').Trim()).ToHashSet(StringComparer.Ordinal);
        added = patterns.Where(p => have.Add(p)).ToList();
        if (added.Count == 0) return existing;
        var prefix = existing.Length > 0 && !existing.EndsWith('\n') ? nl : "";
        return existing + prefix + string.Join(nl, added) + nl;
    }

    /// <summary>パターンの種類 (エディタのアイコン用)。</summary>
    public static GitIgnoreKind KindOf(string pattern)
    {
        var p = pattern.Trim();
        if (p.StartsWith('!')) return GitIgnoreKind.Negate;
        if (p.EndsWith('/')) return GitIgnoreKind.Folder;
        if (p.Length > 2 && p.StartsWith("*.", StringComparison.Ordinal) && p.IndexOfAny(new[] { '*', '?', '[', '/' }, 2) < 0) return GitIgnoreKind.Extension;
        // \ で打ち消した記号は文字そのもの
        var unescaped = System.Text.RegularExpressions.Regex.Replace(p, @"\\.", "");
        if (unescaped.IndexOfAny(new[] { '*', '?', '[' }) >= 0) return GitIgnoreKind.Wildcard;
        return GitIgnoreKind.File;
    }

    /// <summary>GitHub がプッシュを拒むファイルの大きさ (100 MiB)。</summary>
    public const long GitHubLimit = 100L * 1024 * 1024;
    /// <summary>GitHub が警告を出すファイルの大きさ (50 MiB)。</summary>
    public const long GitHubWarn = 50L * 1024 * 1024;

    /// <summary>大きさの表示 ("12.3 MB")。</summary>
    public static string FormatSize(long bytes) =>
        bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024.0 * 1024 * 1024):0.0} GB"
        : bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024):0.0} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:0.0} KB" : $"{bytes} B";

    /// <summary>パターンの種類の名前。</summary>
    public static string KindLabel(GitIgnoreKind kind) => kind switch
    {
        GitIgnoreKind.Folder => L("フォルダ"),
        GitIgnoreKind.Extension => L("拡張子"),
        GitIgnoreKind.Wildcard => L("ワイルドカード"),
        GitIgnoreKind.Negate => L("除外 (無視しない)"),
        _ => L("ファイル"),
    };
}
