namespace Edamichi.Git;

/// <summary>ローカルの変更があってブランチを切り替えられないときの、git の出力の読み取り。</summary>
public static class CheckoutBlock
{
    /// <summary>git の出力が「ローカルの変更があるので切り替えられない」か。</summary>
    public static bool IsBlocked(string output) =>
        output.Contains("would be overwritten by checkout", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("commit your changes or stash them", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("Please move or remove them before you switch branches", StringComparison.OrdinalIgnoreCase);

    /// <summary>出力から、切り替えを止めたファイルの一覧を取り出す (タブで字下げされた行)。</summary>
    public static List<string> Files(string output) =>
        output.Replace("\r\n", "\n").Split('\n').Where(l => l.StartsWith('\t')).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct().ToList();
}
