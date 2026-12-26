using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>左右表示の 1 行。左 = 変更前、右 = 変更後。ハンク見出しと注記は全幅。</summary>
public sealed class SideRow
{
    public DiffLine? Left { get; init; }
    public DiffLine? Right { get; init; }
    public DiffLine? Hunk { get; init; }
    public string? Info { get; init; }

    public bool IsHunk => Hunk != null;
    public bool IsInfo => Info != null;
    public string HunkText => Hunk?.Text ?? "";
    public string FullText => Info ?? "";
    public string LeftNo => Left?.OldNoText ?? "";
    public string LeftText => Left?.Text ?? "";
    public string RightNo => Right?.NewNoText ?? "";
    public string RightText => Right?.Text ?? "";
    public string LeftKind => Left?.Kind.ToString() ?? "";
    public string RightKind => Right?.Kind.ToString() ?? "";
    public bool LeftEmpty => !IsHunk && !IsInfo && Left == null;
    public bool RightEmpty => !IsHunk && !IsInfo && Right == null;
    /// <summary>注記の行 (ファイル末尾に改行なし など) が属するハンク。</summary>
    public int InfoHunkIndex { get; init; } = -1;
    public int HunkIndex => (Hunk ?? Left ?? Right)?.HunkIndex ?? InfoHunkIndex;
    public HunkEdge Edge { get; set; }
    public List<DiffNote> Notes => Lines.Where(l => l.Notes != null).SelectMany(l => l.Notes!).ToList();
    public bool HasNotes => Lines.Any(l => l.HasNotes);

    public IEnumerable<DiffLine> Lines
    {
        get
        {
            if (Left != null) yield return Left;
            if (Right != null && Right != Left) yield return Right;
        }
    }

    /// <summary>統合表示の行列から、削除と追加を横に並べた行列を作る。</summary>
    public static List<SideRow> Build(IReadOnlyList<DiffLine> lines)
    {
        var rows = new List<SideRow>(lines.Count);
        int i = 0;
        while (i < lines.Count)
        {
            var l = lines[i];
            switch (l.Kind)
            {
                case DiffLineKind.Hunk:
                    rows.Add(new SideRow { Hunk = l });
                    i++;
                    break;
                case DiffLineKind.Info:
                    rows.Add(new SideRow { Info = l.Text, InfoHunkIndex = l.HunkIndex });
                    i++;
                    break;
                case DiffLineKind.Context:
                    rows.Add(new SideRow { Left = l, Right = l });
                    i++;
                    break;
                default:
                    var dels = new List<DiffLine>();
                    var adds = new List<DiffLine>();
                    while (i < lines.Count && lines[i].Kind == DiffLineKind.Delete) dels.Add(lines[i++]);
                    while (i < lines.Count && lines[i].Kind == DiffLineKind.Add) adds.Add(lines[i++]);
                    for (int k = 0; k < Math.Max(dels.Count, adds.Count); k++)
                        rows.Add(new SideRow { Left = k < dels.Count ? dels[k] : null, Right = k < adds.Count ? adds[k] : null });
                    break;
            }
        }
        return rows;
    }
}
