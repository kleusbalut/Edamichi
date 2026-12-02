using System.Globalization;
using System.Text.RegularExpressions;

namespace Edamichi.Git;

/// <summary>プッシュで容量の上限を超えて拒否されたファイル。</summary>
/// <param name="Path">リポジトリのルートからのパス。</param>
/// <param name="SizeMb">ファイルの大きさ (MB)。</param>
/// <param name="LimitMb">上限 (MB)。</param>
public sealed record LargeFile(string Path, double SizeMb, double LimitMb);

/// <summary>
/// GitHub がプッシュを拒否したときの出力 (GH001: Large files detected) を読む。
/// 「remote: error: File a/b.blend is 134.81 MB; this exceeds GitHub's file size limit of 100.00 MB」
/// GitHub は 1 ファイル 100 MB までで、超えるファイルを含むコミットがあるとプッシュ全体を拒否する (何もプッシュされない)。
/// </summary>
public static class LargeFilePush
{
    private static readonly Regex FileLine = new(
        @"File (?<path>.+?) is (?<size>[\d.]+) MB; this exceeds GitHub's file size limit of (?<limit>[\d.]+) MB",
        RegexOptions.Compiled);
    private static readonly Regex RejectedRef = new(@"!\s*\[remote rejected\]\s+(?<src>\S+)\s+->\s+(?<dst>\S+)", RegexOptions.Compiled);

    public static bool IsRejected(string output) =>
        output.Contains("exceeds GitHub's file size limit", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("GH001: Large files detected", StringComparison.OrdinalIgnoreCase);

    /// <summary>上限を超えたファイルの一覧 (同じファイルは 1 つに)。</summary>
    public static List<LargeFile> Parse(string output)
    {
        var list = new List<LargeFile>();
        foreach (Match m in FileLine.Matches(output))
        {
            var path = m.Groups["path"].Value.Trim();
            if (list.Any(f => f.Path == path)) continue;
            double.TryParse(m.Groups["size"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size);
            double.TryParse(m.Groups["limit"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var limit);
            list.Add(new LargeFile(path, size, limit));
        }
        return list;
    }

    /// <summary>拒否されたプッシュの手元側 (「! [remote rejected] HEAD -> master」の HEAD)。見つからなければ null。</summary>
    public static string? RejectedSource(string output)
    {
        var m = RejectedRef.Match(output);
        if (!m.Success) return null;
        var src = m.Groups["src"].Value;
        return src.StartsWith("refs/heads/", StringComparison.Ordinal) ? src["refs/heads/".Length..] : src;
    }

    /// <summary>
    /// git lfs migrate の --include に渡すパターン (.gitattributes の書き方)。
    /// 1 つのファイルだけに一致させる: ワイルドカードの記号は \ で打ち消し、空白は [[:space:]] にする
    /// (.gitattributes では空白で区切るため)。, は --include の区切りなので [,] にする。
    /// </summary>
    public static string LfsPattern(string path)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in path.Replace('\\', '/'))
        {
            if (c == ' ') sb.Append("[[:space:]]");
            else if (c == ',') sb.Append("[,]");
            else
            {
                if (c is '*' or '?' or '[' or ']' or '\\') sb.Append('\\');
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>sh のシングルクォートで囲む (filter-branch のコマンドに埋めるため)。</summary>
    public static string ShQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";
}
