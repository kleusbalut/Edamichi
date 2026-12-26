namespace Edamichi.Git;

public enum GitIgnoreKind { File, Folder, Extension, Wildcard, Negate }

/// <summary>.gitignore の 1 行の種類。Rule = パターン / Disabled = # で外したパターン / Comment = 見出し・説明 / Blank = 空行。</summary>
public enum GitIgnoreLineType { Rule, Disabled, Comment, Blank }

/// <summary>.gitignore の 1 行 (エディタの一覧の 1 行)。</summary>
public sealed class GitIgnoreLine
{
    public GitIgnoreLineType Type { get; set; }
    /// <summary>Rule / Disabled: パターン (# は含まない)。Comment: # の後の文 (先頭の空白は除く)。</summary>
    public string Text { get; set; } = "";
    /// <summary>読み込んだときの行そのもの (変えていなければそのまま書き戻す)。</summary>
    public string? Original { get; set; }

    public bool IsRule => Type is GitIgnoreLineType.Rule or GitIgnoreLineType.Disabled;
    public GitIgnoreKind Kind => GitIgnore.KindOf(Text);

    /// <summary>ファイルに書く行。</summary>
    public string Render()
    {
        var fresh = Type switch
        {
            GitIgnoreLineType.Rule => Text,
            GitIgnoreLineType.Disabled => "#" + Text,
            GitIgnoreLineType.Comment => Text.Length == 0 ? "#" : "# " + Text,
            _ => "",
        };
        // 読み込んだときと同じ意味なら元の行 (空白・# の数など) を残す
        return Original != null && Parse(Original) is { } o && o.Type == Type && o.Text == Text ? Original : fresh;
    }

    /// <summary>
    /// 1 行を読む。# の直後に空白がなく、パターンに見えるもの ("#/bin/"、"#*.log") は「外したパターン」、
    /// "# 説明" や "## 見出し" は説明として扱う。
    /// </summary>
    public static GitIgnoreLine Parse(string line)
    {
        var t = line.TrimEnd('\r');
        if (t.Trim().Length == 0) return new GitIgnoreLine { Type = GitIgnoreLineType.Blank, Original = line };
        if (t.StartsWith('#'))
        {
            var rest = t[1..];
            if (rest.Length > 0 && !char.IsWhiteSpace(rest[0]) && rest[0] != '#' && LooksLikePattern(rest))
                return new GitIgnoreLine { Type = GitIgnoreLineType.Disabled, Text = rest.TrimEnd(), Original = line };
            return new GitIgnoreLine { Type = GitIgnoreLineType.Comment, Text = rest.TrimStart('#').Trim(), Original = line };
        }
        return new GitIgnoreLine { Type = GitIgnoreLineType.Rule, Text = TrimTrailingSpaces(t), Original = line };
    }

    /// <summary>空白を含まず、パターンらしい文字だけ (日本語の説明などは説明として扱う)。</summary>
    private static bool LooksLikePattern(string s) =>
        !s.Contains(' ') && s.All(c => c < 128 && (char.IsLetterOrDigit(c) || "/*?.!_-[]\\~$@+=,".Contains(c)));

    /// <summary>末尾の空白は (\ で打ち消したもの以外) 無視されるので除く。</summary>
    private static string TrimTrailingSpaces(string s)
    {
        int end = s.Length;
        while (end > 0 && s[end - 1] == ' ' && !(end >= 2 && s[end - 2] == '\\')) end--;
        return s[..end];
    }
}

/// <summary>.gitignore のファイル 1 つ分。読み込み・書き出し (変えていない行・改行の種類はそのまま)。</summary>
public sealed class GitIgnoreDocument
{
    public List<GitIgnoreLine> Lines { get; } = new();
    /// <summary>改行 ("\r\n" / "\n")。</summary>
    public string NewLine { get; private set; } = Environment.NewLine == "\r\n" ? "\r\n" : "\n";
    /// <summary>最後の行の後に改行があるか。</summary>
    public bool EndsWithNewLine { get; private set; } = true;

    public static GitIgnoreDocument Parse(string text)
    {
        var doc = new GitIgnoreDocument();
        if (text.Length == 0) return doc;
        doc.NewLine = text.Contains("\r\n") ? "\r\n" : "\n";
        doc.EndsWithNewLine = text.EndsWith('\n');
        var body = doc.EndsWithNewLine ? text[..^1] : text;
        if (body.EndsWith('\r')) body = body[..^1];
        foreach (var l in body.Split('\n')) doc.Lines.Add(GitIgnoreLine.Parse(l.TrimEnd('\r')));
        return doc;
    }

    public string Render()
    {
        if (Lines.Count == 0) return "";
        return string.Join(NewLine, Lines.Select(l => l.Render())) + (EndsWithNewLine ? NewLine : "");
    }

    /// <summary>一覧の 1 行ずつの単位 (空行は飛ばす)。続けて書いた見出し・説明 (# の行) は 1 つにまとめる。</summary>
    public static List<List<GitIgnoreLine>> UnitsOf(IEnumerable<GitIgnoreLine> lines)
    {
        var units = new List<List<GitIgnoreLine>>();
        GitIgnoreLine? prev = null;
        foreach (var line in lines)
        {
            if (line.Type == GitIgnoreLineType.Blank) { prev = line; continue; }
            if (line.Type == GitIgnoreLineType.Comment && prev?.Type == GitIgnoreLineType.Comment) units[^1].Add(line);
            else units.Add(new List<GitIgnoreLine> { line });
            prev = line;
        }
        return units;
    }

    /// <summary>複数行の入力を # の行の文に分ける (前後の空行は除く。先頭に書いた # は取る)。</summary>
    public static List<string> HeadingLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim().TrimStart('#').Trim()).ToList();
        while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    /// <summary>at の位置にパターンを足す (すでにある有効なパターンは足さない)。足した行。</summary>
    public List<GitIgnoreLine> AddPatterns(int at, IEnumerable<string> patterns)
    {
        var have = Lines.Where(l => l.Type == GitIgnoreLineType.Rule).Select(l => l.Text).ToHashSet(StringComparer.Ordinal);
        var added = new List<GitIgnoreLine>();
        foreach (var p in patterns)
        {
            if (string.IsNullOrWhiteSpace(p) || !have.Add(p)) continue;
            var line = new GitIgnoreLine { Type = GitIgnoreLineType.Rule, Text = p };
            Lines.Insert(at++, line);
            added.Add(line);
        }
        return added;
    }

    /// <summary>行を、表示している隣の行 (空行は飛ばす。複数行の見出しは 1 つ) と入れ替える。dir: -1 = 上へ / +1 = 下へ。</summary>
    public void Move(IReadOnlyCollection<GitIgnoreLine> lines, int dir)
    {
        var units = UnitsOf(Lines);
        var sel = units.Where(u => u.Any(lines.Contains)).ToList();
        // 動かす方向の端から順に
        foreach (var u in dir < 0 ? sel : Enumerable.Reverse(sel))
        {
            int ui = units.IndexOf(u), uj = ui + dir;
            if (uj < 0 || uj >= units.Count || sel.Contains(units[uj])) break;
            var (first, second) = dir < 0 ? (units[uj], u) : (u, units[uj]);
            // first と second を入れ替える (間の空行はそのまま)
            int start = Lines.IndexOf(first[0]);
            int gapStart = Lines.IndexOf(first[^1]) + 1, gapEnd = Lines.IndexOf(second[0]);
            var gap = Lines.GetRange(gapStart, gapEnd - gapStart);
            Lines.RemoveRange(start, Lines.IndexOf(second[^1]) + 1 - start);
            Lines.InsertRange(start, second.Concat(gap).Concat(first));
            (units[ui], units[uj]) = (units[uj], units[ui]);
        }
    }

    /// <summary>テンプレートの行を、見出しを付けて最後に足す (すでにあるパターンは足さない)。</summary>
    public (GitIgnoreLine Heading, int Added) AddTemplate(string name, string text)
    {
        var have = Lines.Where(l => l.Type == GitIgnoreLineType.Rule).Select(l => l.Text).ToHashSet(StringComparer.Ordinal);
        if (Lines.Count > 0 && Lines[^1].Type != GitIgnoreLineType.Blank) Lines.Add(new GitIgnoreLine { Type = GitIgnoreLineType.Blank });
        var heading = new GitIgnoreLine { Type = GitIgnoreLineType.Comment, Text = $"{name} (github/gitignore)" };
        Lines.Add(heading);
        int added = 0;
        foreach (var l in Parse(text).Lines)
        {
            if (l.Type == GitIgnoreLineType.Rule && !have.Add(l.Text)) continue;
            if (l.Type == GitIgnoreLineType.Rule) added++;
            Lines.Add(new GitIgnoreLine { Type = l.Type, Text = l.Text });
        }
        return (heading, added);
    }
}
