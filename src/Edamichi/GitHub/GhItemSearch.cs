using System.Globalization;

namespace Edamichi.GitHub;

/// <summary>プルリクエスト / Issue の検索欄の文字の扱い (画面に依存しない部分)。</summary>
public static class GhItemSearch
{
    /// <summary>検索欄の文字 → GitHub の検索語 (#123 の # は外す。label:bug などの条件はそのまま使える)。</summary>
    public static string Terms(string q) => q.Length > 1 && q[0] == '#' && q[1..].All(char.IsDigit) ? q[1..] : q;

    /// <summary>読み込み済みの項目が検索欄の文字に合うか (番号・タイトル・作成者・ラベル・ブランチ名。author:名前 は作成者)。</summary>
    public static bool Matches(GhItem i, string q) =>
        q.StartsWith("label:", StringComparison.OrdinalIgnoreCase)
            ? i.Labels.Any(l => string.Equals(l.Name, q[6..].Trim('"'), StringComparison.OrdinalIgnoreCase))
        : q.StartsWith("author:", StringComparison.OrdinalIgnoreCase) && !q.Contains(' ')
            ? string.Equals(i.User?.Login, q[7..], StringComparison.OrdinalIgnoreCase)
            : i.NumberText.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Number.ToString(CultureInfo.InvariantCulture) == q.TrimStart('#') ||
        i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        (i.User?.Login ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
        i.LabelText.Contains(q, StringComparison.OrdinalIgnoreCase) ||
        i.BranchText.Contains(q, StringComparison.OrdinalIgnoreCase);
}
