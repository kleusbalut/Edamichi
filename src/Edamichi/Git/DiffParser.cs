using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Edamichi.Git;

/// <summary>差分をどこから取ったか (できる操作が変わる)。</summary>
public enum DiffMode { ReadOnly, Unstaged, Staged }
public enum HunkAction { Stage, Unstage, Discard }

public enum DiffLineKind { Context, Add, Delete, Hunk, Info }

public sealed class DiffLine
{
    public DiffLineKind Kind { get; init; }
    public int? OldNo { get; init; }
    public int? NewNo { get; init; }
    public string Text { get; init; } = "";
    /// <summary>所属するハンク (Hunk 行自身も含む)。ない場合は -1。</summary>
    public int HunkIndex { get; init; } = -1;
    /// <summary>ハンク内の生の行番号 (Raw の添字)。行単位のパッチ作成に使う。</summary>
    public int RawIndex { get; init; } = -1;
    public bool IsChange => Kind is DiffLineKind.Add or DiffLineKind.Delete;

    public string HunkText => Text;
    public string OldNoText => OldNo?.ToString(CultureInfo.InvariantCulture) ?? "";
    public string NewNoText => NewNo?.ToString(CultureInfo.InvariantCulture) ?? "";
    public bool IsHunk => Kind == DiffLineKind.Hunk;
    public string Prefix => Kind switch { DiffLineKind.Add => "+", DiffLineKind.Delete => "-", _ => " " };

    /// <summary>この行に付いたコメント (PR のレビューコメントなど)。差分ビューアで行の下に表示する。</summary>
    public List<DiffNote>? Notes { get; set; }
    public bool HasNotes => Notes is { Count: > 0 };
    /// <summary>ハンクを囲う枠のどの部分か (表示用)。</summary>
    public HunkEdge Edge { get; set; }
}

/// <summary>ハンクを囲う枠の部分: 見出しの行が上端、最後の行が下端。</summary>
public enum HunkEdge { None, Top, Middle, Bottom, Single }

/// <summary>差分の行に付けて表示するコメント。</summary>
public sealed class DiffNote
{
    public string Author { get; init; } = "";
    public DateTimeOffset? At { get; init; }
    public string Body { get; init; } = "";
    /// <summary>まだ送信していないコメント。</summary>
    public bool IsPending { get; init; }
    public bool IsReply { get; init; }
    /// <summary>呼び出し側が使う識別情報 (返信・編集の対象など)。</summary>
    public object? Tag { get; init; }

    public string Header => IsPending ? L("未送信 (レビューの送信時に送られます)")
        : At is { } t ? Views.RelativeTime.Format(t) : "";
    /// <summary>左の字下げ (ピクセル。返信は字下げする)。</summary>
    public double IndentLeft => IsReply ? 18 : 0;
}

public sealed class DiffHunk
{
    public int Index { get; init; }
    public List<byte[]> Raw { get; } = new();
}

/// <summary>ハンクの見出し「@@ -a,b +c,d @@ 関数名」の範囲。</summary>
internal readonly record struct HunkRange(int OldStart, int OldCount, int NewStart, int NewCount)
{
    public static HunkRange Parse(DiffHunk hunk) => Parse(Encoding.ASCII.GetString(hunk.Raw[0]));

    /// <summary>関数名には「-> int」のように - や + で始まる語も入るので、範囲の部分だけを読む。省略された行数は 1。</summary>
    public static HunkRange Parse(string header)
    {
        // マージの差分 (@@@ -a,b -c,d +e,f @@@) は、最後の親を変更前とする
        var m = Regex.Match(header, @"^@@+(?: -([0-9]+)(?:,([0-9]+))?)+ \+([0-9]+)(?:,([0-9]+))? @@");
        int Number(int group) => int.TryParse(m.Groups[group].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 1;
        return new HunkRange(Number(1), Number(2), Number(3), Number(4));
    }
}

public sealed class FileDiff
{
    public List<byte[]> Header { get; } = new();
    public List<DiffHunk> Hunks { get; } = new();
    public List<DiffLine> Lines { get; } = new();
    public bool IsBinary { get; set; }
    public bool IsNewFile { get; set; }

    /// <summary>新規・削除ファイルは行単位の操作をしない (ファイル単位で扱う)。</summary>
    public bool SupportsLineOps =>
        !IsBinary && !Header.Any(h => StartsWithAscii(h, "new file mode") || StartsWithAscii(h, "deleted file mode"));

    /// <summary>
    /// 選んだ行だけを含むパッチを作る (git apply --recount 用)。
    /// reverse=false: 未ステージの差分からステージする (index に順方向で当てる)。
    ///   選ばれていない '+' は捨て、選ばれていない '-' は文脈行 ' ' にする。
    /// reverse=true: ステージ済みの差分から戻す / 作業ツリーから破棄する (逆方向で当てる)。
    ///   選ばれていない '+' は文脈行 ' ' にし、選ばれていない '-' は捨てる。
    /// 選択した変更行が 1 つもなければ null。
    /// </summary>
    public byte[]? BuildLinesPatch(IEnumerable<DiffLine> selected, bool reverse)
    {
        var sel = selected.Where(l => l.IsChange && l.HunkIndex >= 0).Select(l => (l.HunkIndex, l.RawIndex)).ToHashSet();
        if (sel.Count == 0) return null;
        using var ms = new MemoryStream();
        foreach (var h in Header) { ms.Write(h); ms.WriteByte((byte)'\n'); }
        bool any = false;
        int shift = 0;
        foreach (var hunk in Hunks)
        {
            if (!sel.Any(s => s.HunkIndex == hunk.Index)) continue;
            var kept = new List<byte[]>();
            var noEol = new List<bool>();   // その行の後ろに「\ No newline at end of file」が付いていた
            byte[]? marker = null;
            int oldCount = 0, newCount = 0;
            bool lastKept = false;
            void Keep(byte[] line) { kept.Add(line); noEol.Add(false); lastKept = true; }
            for (int k = 1; k < hunk.Raw.Count; k++)
            {
                var raw = hunk.Raw[k];
                if (raw.Length == 0) continue;
                char c = (char)raw[0];
                bool isSel = sel.Contains((hunk.Index, k));
                if (c == '+')
                {
                    if (isSel) { Keep(raw); newCount++; }
                    else if (reverse) { Keep(WithPrefix(raw, ' ')); oldCount++; newCount++; }
                    else lastKept = false;
                }
                else if (c == '-')
                {
                    if (isSel) { Keep(raw); oldCount++; }
                    else if (!reverse) { Keep(WithPrefix(raw, ' ')); oldCount++; newCount++; }
                    else lastKept = false;
                }
                else if (c == '\\')
                {
                    marker ??= raw;
                    if (lastKept) noEol[^1] = true;
                }
                else
                {
                    Keep(raw); oldCount++; newCount++;
                }
            }
            // 「末尾に改行なし」の目印は、その側 (変更前 / 変更後) の最後の行にしか付けられない。
            // 選ばなかった行を文脈行に変えると、改行のない行のあとに行が続く形になりうる。
            // そのまま渡すと git は成功するが、2 つの行をつなげてしまう (「old」「new」が「oldnew」になる)
            var body = new List<byte[]>();
            for (int j = 0; j < kept.Count; j++)
            {
                var line = kept[j];
                if (!noEol[j]) { body.Add(line); continue; }
                bool laterOld = false, laterNew = false;
                for (int m = j + 1; m < kept.Count; m++)
                {
                    if (kept[m][0] != (byte)'+') laterOld = true;
                    if (kept[m][0] != (byte)'-') laterNew = true;
                }
                char t = (char)line[0];
                if (t == ' ' && laterNew && !laterOld)
                {
                    // 改行のない最後の行のあとに行を足す: 改行なしの行を消して、改行ありで入れ直す
                    body.Add(WithPrefix(line, '-')); body.Add(marker!); body.Add(WithPrefix(line, '+'));
                }
                else if ((t != '+' && laterOld) || (t != '-' && laterNew)) body.Add(line);   // もう最後の行ではない: 目印を外す
                else { body.Add(line); body.Add(marker!); }
            }
            ms.Write(HunkHeader(HunkRange.Parse(hunk), reverse, shift, oldCount, newCount)); ms.WriteByte((byte)'\n');
            shift += newCount - oldCount;
            foreach (var l in body) { ms.Write(l); ms.WriteByte((byte)'\n'); }
            any = true;
        }
        return any ? ms.ToArray() : null;
    }

    private static byte[] WithPrefix(byte[] raw, char prefix)
    {
        var r = (byte[])raw.Clone();
        r[0] = (byte)prefix;
        return r;
    }

    /// <summary>
    /// 一部のハンクだけを入れたパッチの見出し。
    /// git apply は当てたあとの側の開始行から場所を探すので、元の差分のままだと、入れなかったハンクの増減だけずれて、同じ並びの別の場所に当たることがある。
    /// 当てる側 (順方向は変更前、逆方向は変更後) の位置を基準に、反対側は shift (このパッチに入れた前のハンクの増減) だけずらす。
    /// </summary>
    private static byte[] HunkHeader(HunkRange range, bool reverse, int shift, int oldCount, int newCount)
    {
        // 行数が 0 の側の開始行は、ハンクの直前の行を指す (空のファイルは 0)
        static int Before(int start, int count) => count == 0 ? start : start - 1;
        static int Start(int before, int count) => count == 0 ? before : before + 1;
        int oldBefore = reverse ? Before(range.NewStart, range.NewCount) - shift : Before(range.OldStart, range.OldCount);
        int newBefore = oldBefore + shift;
        return Encoding.ASCII.GetBytes($"@@ -{Start(oldBefore, oldCount)},{oldCount} +{Start(newBefore, newCount)},{newCount} @@");
    }

    private static bool StartsWithAscii(byte[] raw, string ascii)
    {
        if (raw.Length < ascii.Length) return false;
        for (int i = 0; i < ascii.Length; i++) if (raw[i] != (byte)ascii[i]) return false;
        return true;
    }

    /// <summary>指定ハンクだけを含むパッチ (git apply 用) を作る。reverse は BuildLinesPatch と同じ。</summary>
    public byte[] BuildHunkPatch(int hunkIndex, bool reverse)
    {
        using var ms = new MemoryStream();
        foreach (var h in Header) { ms.Write(h); ms.WriteByte((byte)'\n'); }
        var hunk = Hunks[hunkIndex];
        var range = HunkRange.Parse(hunk);
        ms.Write(HunkHeader(range, reverse, 0, range.OldCount, range.NewCount)); ms.WriteByte((byte)'\n');
        foreach (var l in hunk.Raw.Skip(1)) { ms.Write(l); ms.WriteByte((byte)'\n'); }
        return ms.ToArray();
    }
}

/// <summary>git diff の出力 (バイト列) をパースする。UTF-8 で読めない行は CP932 で表示。</summary>
public static class DiffParser
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static Encoding? _sjis;
    private static Encoding Sjis => _sjis ??= Encoding.GetEncoding(932);

    public static List<FileDiff> Parse(byte[] data)
    {
        var files = new List<FileDiff>();
        FileDiff? cur = null;
        DiffHunk? hunk = null;
        int oldNo = 0, newNo = 0;

        foreach (var raw in SplitLines(data))
        {
            if (StartsWith(raw, "diff --git ") || StartsWith(raw, "diff --cc "))
            {
                cur = new FileDiff();
                files.Add(cur);
                hunk = null;
                cur.Header.Add(raw);
                continue;
            }
            if (cur == null)
            {
                cur = new FileDiff();
                files.Add(cur);
            }

            if (StartsWith(raw, "@@"))
            {
                hunk = new DiffHunk { Index = cur.Hunks.Count };
                cur.Hunks.Add(hunk);
                hunk.Raw.Add(raw);
                var text = Decode(raw);
                var range = HunkRange.Parse(text);
                (oldNo, newNo) = (range.OldStart, range.NewStart);
                cur.Lines.Add(new DiffLine { Kind = DiffLineKind.Hunk, Text = text, HunkIndex = hunk.Index });
                continue;
            }

            if (hunk == null)
            {
                // ファイルヘッダ部
                cur.Header.Add(raw);
                if (StartsWith(raw, "Binary files") || StartsWith(raw, "GIT binary patch"))
                {
                    cur.IsBinary = true;
                    cur.Lines.Add(new DiffLine { Kind = DiffLineKind.Info, Text = L("バイナリファイルのため差分は表示できません") });
                }
                else if (StartsWith(raw, "new file mode"))
                {
                    cur.IsNewFile = true;
                }
                continue;
            }

            if (raw.Length == 0) continue;
            hunk.Raw.Add(raw);
            var c = (char)raw[0];
            var body = Decode(raw.AsSpan(1));
            switch (c)
            {
                case '+':
                    cur.Lines.Add(new DiffLine { Kind = DiffLineKind.Add, NewNo = newNo++, Text = body, HunkIndex = hunk.Index, RawIndex = hunk.Raw.Count - 1 });
                    break;
                case '-':
                    cur.Lines.Add(new DiffLine { Kind = DiffLineKind.Delete, OldNo = oldNo++, Text = body, HunkIndex = hunk.Index, RawIndex = hunk.Raw.Count - 1 });
                    break;
                case '\\':
                    cur.Lines.Add(new DiffLine { Kind = DiffLineKind.Info, Text = L("(ファイル末尾に改行なし)"), HunkIndex = hunk.Index, RawIndex = hunk.Raw.Count - 1 });
                    break;
                default:
                    cur.Lines.Add(new DiffLine { Kind = DiffLineKind.Context, OldNo = oldNo++, NewNo = newNo++, Text = body, HunkIndex = hunk.Index, RawIndex = hunk.Raw.Count - 1 });
                    break;
            }
        }

        foreach (var f in files)
        {
            if (f.Lines.Count == 0 && f.Header.Count > 0)
            {
                var info = f.Header.Any(h => StartsWith(h, "rename from")) ? L("名前の変更のみ (内容の変更なし)")
                         : f.Header.Any(h => StartsWith(h, "old mode")) ? L("ファイルモードの変更のみ")
                         : L("内容の変更なし");
                f.Lines.Add(new DiffLine { Kind = DiffLineKind.Info, Text = info });
            }
        }
        return files;
    }

    private static IEnumerable<byte[]> SplitLines(byte[] data)
    {
        int start = 0;
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] == (byte)'\n')
            {
                yield return data.AsSpan(start, i - start).ToArray();
                start = i + 1;
            }
        }
        if (start < data.Length) yield return data.AsSpan(start).ToArray();
    }

    private static bool StartsWith(byte[] raw, string ascii)
    {
        if (raw.Length < ascii.Length) return false;
        for (int i = 0; i < ascii.Length; i++)
            if (raw[i] != (byte)ascii[i]) return false;
        return true;
    }

    private static string Decode(ReadOnlySpan<byte> span)
    {
        if (span.Length > 0 && span[^1] == (byte)'\r') span = span[..^1];
        string s;
        try { s = StrictUtf8.GetString(span); }
        catch (DecoderFallbackException) { s = Sjis.GetString(span); }
        return s.Replace("\t", "    ");
    }
}
