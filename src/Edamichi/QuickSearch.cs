namespace Edamichi.Views;

/// <summary>クイック起動の 1 項目。</summary>
public sealed class QuickItem
{
    public required string Group { get; init; }          // 表示グループ (GroupOrder 参照)
    public required string Title { get; init; }          // 表示名 (T() 済み)
    public string Desc { get; init; } = "";
    public string Glyph { get; init; } = "";
    public bool BranchIcon { get; init; }
    public string Shortcut { get; init; } = "";
    /// <summary>検索用の追加語 (英語名・カタカナ名など)。</summary>
    public string Keywords { get; init; } = "";
    public bool IsCommand { get; init; }
    public required Func<Task> Run { get; init; }
}

/// <summary>ListBox に並べる行 (見出し or 項目)。</summary>
public sealed class QuickRow
{
    public QuickItem? Item { get; init; }
    public string HeaderText { get; init; } = "";
    public bool IsHeader => Item == null;
    public string Pre { get; init; } = "";
    public string Match { get; init; } = "";
    public string Post { get; init; } = "";
    public string Desc => Item?.Desc ?? "";
    public string Glyph => Item?.Glyph ?? "";
    public bool BranchIcon => Item?.BranchIcon ?? false;
    public string Shortcut => Item?.Shortcut ?? "";
    public bool HasShortcut => !string.IsNullOrEmpty(Shortcut);
}

/// <summary>クイック起動の検索 (並び・件数・一致の順位)。Windows 版と Linux・macOS 版で共用する。</summary>
public static class QuickSearch
{
    public static string[] GroupOrder => new[]
        { L("ブランチ"), L("リモートブランチ"), L("ワークツリー"), L("操作"), L("コマンド"), L("タブ"), L("タグ"), L("コミット"), L("最近使ったリポジトリ"), L("フォルダのリポジトリ") };

    private static Dictionary<string, int> GroupLimit => new()
    {
        [L("ブランチ")] = 8, [L("リモートブランチ")] = 6, [L("操作")] = 6, [L("コマンド")] = 12,
        [L("タブ")] = 6, [L("タグ")] = 5, [L("コミット")] = 12, [L("最近使ったリポジトリ")] = 5,
    };

    /// <summary>入力が > で始まるか (コマンドだけを探す)。</summary>
    public static bool IsCommandsOnly(string raw) => raw.TrimStart().StartsWith('>');

    /// <summary>入力に合う行を、グループの見出しを付けて並べる。</summary>
    public static List<QuickRow> Search(IReadOnlyList<QuickItem> items, string raw)
    {
        bool commandsOnly = IsCommandsOnly(raw);
        var limits = GroupLimit;
        var q = commandsOnly ? raw.TrimStart()[1..].Trim() : raw.Trim();

        var rows = new List<QuickRow>();
        foreach (var group in GroupOrder)
        {
            // 入力が空のときはコミット・タグ・リモートは出さない (一覧が長くなるため)
            if (q.Length == 0 && (group == L("コミット") || group == L("タグ") || group == L("リモートブランチ")) && !commandsOnly) continue;
            var matches = new List<(QuickRow Row, int Rank)>();
            int order = 0;
            foreach (var it in items.Where(i => i.Group == group))
            {
                order++;
                if (commandsOnly && !it.IsCommand) continue;
                if (q.Length == 0)
                {
                    matches.Add((new QuickRow { Item = it, Pre = it.Title }, order));
                    continue;
                }
                int idx = it.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    // 先頭一致 > 途中一致、同順位なら元の並び
                    int rank = (idx == 0 ? 0 : 10000) + idx * 100 + Math.Min(order, 99);
                    matches.Add((new QuickRow { Item = it, Pre = it.Title[..idx], Match = it.Title.Substring(idx, q.Length), Post = it.Title[(idx + q.Length)..] }, rank));
                }
                else if (it.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add((new QuickRow { Item = it, Pre = it.Title }, 50000 + order));
                }
            }
            if (matches.Count == 0) continue;
            rows.Add(new QuickRow { HeaderText = Terms.T(group) });
            rows.AddRange(matches.OrderBy(m => m.Rank).Take(limits.GetValueOrDefault(group, 8)).Select(m => m.Row));
        }
        return rows;
    }
}
