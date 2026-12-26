using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>コンフリクト画面の 1 行。</summary>
public sealed class ConflictRow
{
    public required string Kind { get; init; }   // Common / Block / OursHead / Ours / BaseHead / Base / TheirsHead / Theirs
    public string Text { get; init; } = "";
    public int Block { get; init; } = -1;
    public string OursTip { get; init; } = "";
    public string TheirsTip { get; init; } = "";
    public string SideMark => Kind switch { "Ours" => L("自"), "Theirs" => L("相"), "Base" => L("元"), _ => "" };

    /// <summary>ファイルの中身を、画面に出す行に分ける。</summary>
    public static List<ConflictRow> Build(ConflictFile cf, ConflictSides sides)
    {
        var rows = new List<ConflictRow>();
        int total = cf.ConflictCount;
        foreach (var s in cf.Segments)
        {
            if (!s.IsConflict)
            {
                foreach (var l in s.Lines) rows.Add(new ConflictRow { Kind = "Common", Text = Clean(l) });
                continue;
            }
            rows.Add(new ConflictRow
            {
                Kind = "Block", Block = s.ConflictIndex,
                Text = Terms.T(L($"コンフリクト {s.ConflictIndex + 1} / {total}")),
                OursTip = Terms.T(L($"このブロックを {sides.Ours} の内容にします")),
                TheirsTip = Terms.T(L($"このブロックを {sides.Theirs} の内容にします")),
            });
            rows.Add(new ConflictRow { Kind = "OursHead", Text = L("▼ 自分: ") + Terms.T(sides.Ours) + Suffix(s.OursLabel) });
            foreach (var l in s.Ours) rows.Add(new ConflictRow { Kind = "Ours", Text = Clean(l) });
            if (s.Ours.Count == 0) rows.Add(new ConflictRow { Kind = "Ours", Text = L("(この部分は空です — 削除されています)") });
            if (s.Base.Count > 0)
            {
                rows.Add(new ConflictRow { Kind = "BaseHead", Text = L("▼ 変更前 (共通の元)") });
                foreach (var l in s.Base) rows.Add(new ConflictRow { Kind = "Base", Text = Clean(l) });
            }
            rows.Add(new ConflictRow { Kind = "TheirsHead", Text = L("▼ 相手: ") + Terms.T(sides.Theirs) + Suffix(s.TheirsLabel) });
            foreach (var l in s.Theirs) rows.Add(new ConflictRow { Kind = "Theirs", Text = Clean(l) });
            if (s.Theirs.Count == 0) rows.Add(new ConflictRow { Kind = "Theirs", Text = L("(この部分は空です — 削除されています)") });
            rows.Add(new ConflictRow { Kind = "Common", Text = "" });
        }
        return rows;
    }

    private static string Suffix(string markerLabel) =>
        string.IsNullOrWhiteSpace(markerLabel) ? "" : $"   ({markerLabel})";

    private static string Clean(string line) => line.TrimEnd('\r', '\n').Replace("\t", "    ");
}

/// <summary>どちらが「自分」「相手」か (操作の種類によって git の ours/theirs の意味が変わるので文章で示す)。</summary>
public sealed record ConflictSides(string Ours, string Theirs, string? Note)
{
    /// <summary>いまの操作 (マージ / リベース等) で「自分」「相手」が何を指すか。</summary>
    public static ConflictSides For(RepoState state, RefsSnapshot refs, string? incoming)
    {
        var cur = refs.CurrentBranch ?? "HEAD";
        return state switch
        {
            RepoState.Merging => new(L($"現在のブランチ ({cur})"), L($"マージするブランチ ({incoming ?? "MERGE_HEAD"})"), null),
            RepoState.Rebasing => new(L("リベース先 (付け替え先の最新の内容)"), L($"あなたのコミット ({incoming ?? L("リベース中のブランチ")})"),
                L("※ リベース中は git の ours / theirs が入れ替わります。ここでは「自分」= 付け替え先、「相手」= いま付け替えている自分のコミットです。")),
            RepoState.CherryPicking => new(L($"現在のブランチ ({cur})"), L("取り込むコミット (チェリーピック)"), null),
            RepoState.Reverting => new(L($"現在のブランチ ({cur})"), L("打ち消すための変更 (リバート)"), null),
            _ => new(L("作業ツリーの内容"), L("取り込んだ変更 (スタッシュなど)"), null),
        };
    }

    /// <summary>行の内容ではなく、ファイルを残すか消すかのコンフリクトなら、その説明 (違えば null)。</summary>
    public string? DeleteConflictText(FileItem file, ConflictFile? cf)
    {
        var code = file.ConflictCode ?? "UU";
        if (!(code is "UD" or "DU" or "DD" || (cf == null && code is "AU" or "UA"))) return null;
        return code switch
        {
            "UD" => L($"相手 ({Theirs}) ではこのファイルが削除され、自分 ({Ours}) では変更されています。ファイルを残すか削除するかを選んでください。"),
            "DU" => L($"自分 ({Ours}) ではこのファイルが削除され、相手 ({Theirs}) では変更されています。ファイルを残すか削除するかを選んでください。"),
            "DD" => L("両方でファイルが削除 (または名前変更) されています。「ファイルを削除」で解決できます。"),
            _ => L("片方だけで追加されたファイルです。残すか削除するかを選んでください。"),
        };
    }
}
