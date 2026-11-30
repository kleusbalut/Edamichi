using System.Text.RegularExpressions;

namespace Edamichi.Git;

/// <summary>フェッチで拒否されたタグ (手元の同じ名前のタグと、リモートのタグが別のコミットを指している)。</summary>
/// <param name="Name">タグの名前 (例: v0.6.0)。</param>
/// <param name="Source">取得元 (フェッチの出力の「From …」の URL。なければリモートの名前)。</param>
public sealed record ClobberedTag(string Name, string Source);

/// <summary>
/// フェッチの「! [rejected] v0.6.0 -> v0.6.0 (would clobber existing tag)」を読む。
/// git はフェッチで手元のタグを黙って上書きしないので、リモートでタグを付け直したとき (リリースのやり直しなど) や、
/// 手元で同じ名前のタグを別のコミットに付けたときに、フェッチ全体が失敗する。
/// </summary>
public static class TagClobber
{
    private static readonly Regex Rejected = new(@"!\s*\[rejected\]\s+(?<src>\S+)\s+->\s+(?<dst>\S+)\s+\(would clobber existing tag\)", RegexOptions.Compiled);
    private static readonly Regex From = new(@"^From\s+(?<url>\S+)", RegexOptions.Compiled);

    public static bool IsClobber(string output) => output.Contains("would clobber existing tag", StringComparison.OrdinalIgnoreCase);

    /// <summary>拒否されたタグの一覧 (同じタグは 1 つに)。defaultSource は「From …」がないときの取得元。</summary>
    public static List<ClobberedTag> Parse(string output, string defaultSource = "origin")
    {
        var list = new List<ClobberedTag>();
        var source = defaultSource;
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            var f = From.Match(line);
            if (f.Success) { source = f.Groups["url"].Value; continue; }
            var m = Rejected.Match(line);
            if (!m.Success) continue;
            var name = m.Groups["dst"].Value;
            if (name.StartsWith("refs/tags/", StringComparison.Ordinal)) name = name["refs/tags/".Length..];
            if (!list.Any(t => t.Name == name)) list.Add(new ClobberedTag(name, source));
        }
        return list;
    }

    /// <summary>取得元が GitHub か (ダイアログの文言を「GitHub 側」にする)。</summary>
    public static bool IsGitHub(string source) => source.Contains("github.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>ls-remote の出力から、タグが指すコミット (注釈付きタグは ^{} の行) を返す。</summary>
    public static string? CommitFromLsRemote(string output, string tag)
    {
        string? direct = null, peeled = null;
        foreach (var raw in output.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Split('\t');
            if (parts.Length < 2) continue;
            if (parts[1] == $"refs/tags/{tag}^{{}}") peeled = parts[0].Trim();
            else if (parts[1] == $"refs/tags/{tag}") direct = parts[0].Trim();
        }
        return peeled ?? direct;
    }
}
