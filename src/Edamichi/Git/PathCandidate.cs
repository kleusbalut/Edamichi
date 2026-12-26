namespace Edamichi.Git;

/// <summary>.gitignore のパターンの入力で出すパスの候補。Rel: baseDir からのパス (フォルダは "/" で終わる)。</summary>
public sealed record PathCandidate(string Name, string Rel, bool IsDir, bool Ignored)
{
    /// <summary>
    /// 入力中のパスの候補 ("/build/o" → build フォルダの o で始まるもの)。
    /// ワイルドカードを含む・フォルダがないときは出さない。
    /// </summary>
    public static async Task<List<PathCandidate>> FindAsync(GitRepo? repo, string baseDir, string text)
    {
        var t = text.Trim().TrimStart('!');
        if (t.IndexOfAny(new[] { '*', '?', '[', '\\' }) >= 0) return new List<PathCandidate>();
        var rel = t.TrimStart('/');
        int slash = rel.LastIndexOf('/');
        var dirPart = slash >= 0 ? rel[..(slash + 1)] : "";
        var prefix = slash >= 0 ? rel[(slash + 1)..] : rel;
        var dir = System.IO.Path.Combine(baseDir, dirPart.Replace('/', System.IO.Path.DirectorySeparatorChar));
        if (!Directory.Exists(dir)) return new List<PathCandidate>();
        List<(string Name, bool IsDir)> entries;
        try
        {
            entries = new DirectoryInfo(dir).EnumerateFileSystemInfos()
                .Where(i => i.Name != ".git" && i.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(i => (i.Name, IsDir: i is DirectoryInfo))
                // 入力したのと同じ名前のファイルだけなら出さない (確定済み)
                .Where(i => !(i.Name == prefix && !i.IsDir))
                .OrderBy(i => i.IsDir ? 0 : 1).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .Take(60).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new List<PathCandidate>(); }
        var rels = entries.Select(e => dirPart + e.Name).ToList();
        // 「無視済み」の印は補助なので、調べられなくても候補は出す
        var ignored = new HashSet<string>();
        if (repo != null)
        {
            try { ignored = await repo.CheckIgnoredAsync(baseDir, rels); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return entries.Select((e, i) => new PathCandidate(e.Name, rels[i] + (e.IsDir ? "/" : ""), e.IsDir, ignored.Contains(rels[i]))).ToList();
    }

    /// <summary>候補を選んだあとの入力 (先頭の ! と / は入力どおり。記号は打ち消す)。</summary>
    public static string Complete(string text, PathCandidate c)
    {
        var t = text.Trim();
        var bang = t.StartsWith('!') ? "!" : "";
        t = t.TrimStart('!');
        // 先頭に / がなくても、途中に / がない 1 段目の名前ならルートに固定する
        var lead = t.StartsWith('/') || !t.Contains('/') ? "/" : "";
        var p = GitIgnore.PatternFor(c.Rel.TrimEnd('/'), c.IsDir);
        return bang + (lead.Length > 0 ? p : p.TrimStart('/'));
    }
}
