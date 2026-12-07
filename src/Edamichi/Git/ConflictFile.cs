using System.Text;

namespace Edamichi.Git;

public enum ConflictChoice { Ours, Theirs, OursThenTheirs, TheirsThenOurs }

/// <summary>コンフリクトマーカーで区切られたファイルの 1 区間。</summary>
public sealed class ConflictSegment
{
    public bool IsConflict { get; init; }
    /// <summary>通常区間の行 (改行込みの生テキスト)。</summary>
    public List<string> Lines { get; } = new();
    public List<string> Ours { get; } = new();
    public List<string> Base { get; } = new();
    public List<string> Theirs { get; } = new();
    /// <summary>コンフリクト区間の元の行 (マーカー込み)。未解決のまま書き戻すときに使う。</summary>
    public List<string> Raw { get; } = new();
    public string OursLabel { get; set; } = "";
    public string TheirsLabel { get; set; } = "";
    public int ConflictIndex { get; set; } = -1;
}

/// <summary>
/// コンフリクト中のファイル (&lt;&lt;&lt;&lt;&lt;&lt;&lt; / ======= / &gt;&gt;&gt;&gt;&gt;&gt;&gt;) を読み、ブロック単位で解決して書き戻す。
/// 文字コード (UTF-8 / BOM 付き / CP932) と改行コードは元のまま保つ。
/// </summary>
public sealed class ConflictFile
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private ConflictFile(Encoding enc, bool bom, List<ConflictSegment> segments)
    {
        Encoding = enc;
        HasBom = bom;
        Segments = segments;
    }

    public Encoding Encoding { get; }
    public bool HasBom { get; }
    public List<ConflictSegment> Segments { get; }
    public IEnumerable<ConflictSegment> Conflicts => Segments.Where(s => s.IsConflict);
    public int ConflictCount => Segments.Count(s => s.IsConflict);

    public static ConflictFile? Load(string path)
    {
        if (!File.Exists(path)) return null;
        var bytes = File.ReadAllBytes(path);
        bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        string text;
        Encoding enc;
        try
        {
            text = StrictUtf8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            enc = new UTF8Encoding(false);
        }
        catch (DecoderFallbackException)
        {
            enc = Encoding.GetEncoding(932);
            text = enc.GetString(bytes);
        }
        return new ConflictFile(enc, bom, Parse(text));
    }

    /// <summary>改行を保ったまま行に分ける。</summary>
    private static List<string> SplitKeepEol(string text)
    {
        var lines = new List<string>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lines.Add(text[start..(i + 1)]);
                start = i + 1;
            }
        }
        if (start < text.Length) lines.Add(text[start..]);
        return lines;
    }

    private static bool IsMarker(string line, char c) =>
        line.Length >= 7 && line.Take(7).All(ch => ch == c) && (line.Length == 7 || line[7] is ' ' or '\r' or '\n');

    private static string Label(string line) => line.Length > 8 ? line[8..].TrimEnd('\r', '\n') : "";

    public static List<ConflictSegment> Parse(string text)
    {
        var segs = new List<ConflictSegment>();
        var normal = new ConflictSegment();
        ConflictSegment? cur = null;
        int part = 0; // 0: ours, 1: base, 2: theirs
        int index = 0;

        foreach (var line in SplitKeepEol(text))
        {
            if (cur == null)
            {
                if (IsMarker(line, '<'))
                {
                    if (normal.Lines.Count > 0) segs.Add(normal);
                    normal = new ConflictSegment();
                    cur = new ConflictSegment { IsConflict = true, OursLabel = Label(line), ConflictIndex = index++ };
                    cur.Raw.Add(line);
                    part = 0;
                }
                else normal.Lines.Add(line);
                continue;
            }

            cur.Raw.Add(line);
            if (part == 0 && IsMarker(line, '|')) { part = 1; continue; }
            if (part < 2 && IsMarker(line, '=')) { part = 2; continue; }
            if (part == 2 && IsMarker(line, '>'))
            {
                cur.TheirsLabel = Label(line);
                segs.Add(cur);
                cur = null;
                continue;
            }
            (part == 0 ? cur.Ours : part == 1 ? cur.Base : cur.Theirs).Add(line);
        }

        if (cur != null)
        {
            // 閉じていないマーカーは通常の行として扱う
            normal.Lines.AddRange(cur.Raw);
        }
        if (normal.Lines.Count > 0) segs.Add(normal);
        return segs;
    }

    /// <summary>指定したコンフリクトだけを解決したテキストを作る (他は元のまま)。</summary>
    public string Resolve(int conflictIndex, ConflictChoice choice)
    {
        var sb = new StringBuilder();
        foreach (var s in Segments)
        {
            if (!s.IsConflict) { foreach (var l in s.Lines) sb.Append(l); continue; }
            if (s.ConflictIndex != conflictIndex) { foreach (var l in s.Raw) sb.Append(l); continue; }
            IEnumerable<string> chosen = choice switch
            {
                ConflictChoice.Ours => s.Ours,
                ConflictChoice.Theirs => s.Theirs,
                ConflictChoice.OursThenTheirs => s.Ours.Concat(EnsureEol(s.Ours, s.Theirs)),
                _ => s.Theirs.Concat(EnsureEol(s.Theirs, s.Ours)),
            };
            foreach (var l in chosen) sb.Append(l);
        }
        return sb.ToString();
    }

    // 「両方」を選んだとき、前半の最終行に改行が無ければ補う
    private static IEnumerable<string> EnsureEol(List<string> first, List<string> second)
    {
        if (first.Count > 0 && !first[^1].EndsWith('\n'))
        {
            var eol = first.Concat(second).FirstOrDefault(l => l.EndsWith("\r\n", StringComparison.Ordinal)) != null ? "\r\n" : "\n";
            first[^1] += eol;
        }
        return second;
    }

    public void Save(string path, string text)
    {
        var body = Encoding.GetBytes(text);
        using var fs = File.Create(path);
        if (HasBom) fs.Write(new byte[] { 0xEF, 0xBB, 0xBF });
        fs.Write(body);
    }
}
