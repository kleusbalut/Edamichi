namespace Edamichi.Views;

// 取り込みのプレビューの中身 (IntegrateScenario が作り、Windows 版は IntegratePreview、Linux 版は PreviewSurface が描く)

/// <summary>プレビューのブランチのバッジ。</summary>
public sealed class PBadge
{
    public required string Text { get; init; }
    public bool Current { get; set; }
    public bool Remote { get; set; }
    /// <summary>「変わりません」(取り込みで動かない側)。</summary>
    public bool Lock { get; set; }
    /// <summary>「強制プッシュが必要」。</summary>
    public bool Warn { get; set; }
    public double O { get; set; } = 1;
    public PBadge Clone() => (PBadge)MemberwiseClone();
}

/// <summary>プレビューのコミット 1 行 (行 R・レーン L は補間できる実数)。</summary>
public sealed class PNode
{
    public required string Id { get; init; }
    public double R { get; set; }
    public double L { get; set; }
    public double Lift { get; set; }
    public double Glow { get; set; }
    public double O { get; set; } = 1;
    public string Subject { get; set; } = "";
    public string? Sha { get; set; }
    public bool ShaHi { get; set; }
    public bool Merge { get; set; }
    public bool Ghost { get; set; }
    public bool Bold { get; set; }
    /// <summary>「… ほか n 件」の行。</summary>
    public bool More { get; set; }
    /// <summary>ステージしただけ (まだコミットではない) の行。</summary>
    public bool Staged { get; set; }
    /// <summary>線の色 (GraphCell の色番号)。</summary>
    public int Color { get; set; }
    public List<PBadge> Badges { get; set; } = new();

    public PNode Clone()
    {
        var n = (PNode)MemberwiseClone();
        n.Badges = Badges.Select(b => b.Clone()).ToList();
        return n;
    }
}

/// <summary>キーフレーム 1 枚。前のフレームから Dur ミリ秒で補間し、表示後 Hold ミリ秒待つ。</summary>
public sealed class PFrame
{
    public List<PNode> Nodes { get; set; } = new();
    /// <summary>子 → 親の線 (Item3 は不透明度)。</summary>
    public List<(string From, string To, double O)> Edges { get; set; } = new();
    public string? Head { get; set; }
    /// <summary>説明文。**で囲んだところを強調。</summary>
    public string Caption { get; set; } = "";
    public double Dur { get; set; } = 900;
    public double Hold { get; set; } = 1000;
    /// <summary>赤く染める (実行できない組み合わせ)。</summary>
    public double Danger { get; set; }

    public PNode N(string id) => Nodes.First(n => n.Id == id);
    public PNode? Find(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    public PFrame Clone() => new()
    {
        Nodes = Nodes.Select(n => n.Clone()).ToList(),
        Edges = Edges.ToList(),
        Head = Head, Caption = Caption, Dur = Dur, Hold = Hold, Danger = Danger,
    };
}
