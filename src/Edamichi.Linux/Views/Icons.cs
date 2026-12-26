using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Edamichi.Linux.Views;

/// <summary>
/// ツールバーとサイドバーのアイコン (線で描いた図形)。
/// 記号の文字 (⑂ など) は Linux の字体にないことがあり四角になるので、字体に頼らず図形で描く。
/// ブランチとマージの形は Windows 版 (Themes/Controls.xaml の Icon.Branch / Icon.Merge) と同じ。座標は 16×16。
/// </summary>
public static class Icons
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["branch"] = "M4,1.5 A1.6,1.6 0 1 1 4,4.7 A1.6,1.6 0 1 1 4,1.5 Z M4,11.3 A1.6,1.6 0 1 1 4,14.5 A1.6,1.6 0 1 1 4,11.3 Z M12,1.5 A1.6,1.6 0 1 1 12,4.7 A1.6,1.6 0 1 1 12,1.5 Z M4,4.7 L4,11.3 M12,4.7 C12,8.5 4,7.5 4,11.3",
        ["merge"] = "M4,1.5 A1.6,1.6 0 1 1 4,4.7 A1.6,1.6 0 1 1 4,1.5 Z M4,11.3 A1.6,1.6 0 1 1 4,14.5 A1.6,1.6 0 1 1 4,11.3 Z M12,6.4 A1.6,1.6 0 1 1 12,9.6 A1.6,1.6 0 1 1 12,6.4 Z M4,4.7 L4,11.3 M4,4.7 C4,7.5 7,8 10.4,8",
        // 2 本の矢印の円 (フェッチ)
        ["fetch"] = "M13.5,7 A5.6,5.6 0 0 0 3.2,4.6 M2.5,9 A5.6,5.6 0 0 0 12.8,11.4 M3,1.8 V4.8 H6 M13,14.2 V11.2 H10",
        // 受け皿に入る矢印 (プル) / 受け皿から出る矢印 (プッシュ)
        ["pull"] = "M8,1.5 V10 M4.5,6.5 L8,10 L11.5,6.5 M2,13.5 H14",
        ["push"] = "M8,11 V2.5 M4.5,6 L8,2.5 L11.5,6 M2,13.5 H14",
        // 矢印の付いた円 (更新)
        ["refresh"] = "M13.2,8 A5.2,5.2 0 1 1 11.5,4.2 M11.8,1.2 V4.6 H8.4",
        // フォルダ (開く)
        ["open"] = "M1.5,3.5 H6 L7.5,5 H14.5 V13 H1.5 Z M1.5,6.5 H14.5",
        // 引き出しにしまう (スタッシュ) / 取り出す (スタッシュ適用)
        ["file"] = "M3.5,1.5 H9.5 L12.5,4.5 V14.5 H3.5 Z M9.5,1.5 V4.5 H12.5",
        ["stash"] = "M2,8.5 V14 H14 V8.5 M2,10.5 H5.5 L6.5,12 H9.5 L10.5,10.5 H14 M8,1.5 V8 M5.2,5.4 L8,8.2 L10.8,5.4",
        ["pop"] = "M2,8.5 V14 H14 V8.5 M2,10.5 H5.5 L6.5,12 H9.5 L10.5,10.5 H14 M8,8.5 V2 M5.2,4.6 L8,1.8 L10.8,4.6",
        // 鉛筆 (ローカル変更)
        ["changes"] = "M2.5,13.5 L3.2,10.6 L10.8,3 L13,5.2 L5.4,12.8 Z M9.6,4.2 L11.8,6.4",
        // 時計 (すべてのコミット)
        ["history"] = "M8,1.8 A6.2,6.2 0 1 1 8,14.2 A6.2,6.2 0 1 1 8,1.8 Z M8,4.6 V8 L10.6,9.6",
        // 雲 (リモート)
        ["remote"] = "M4.6,12.5 H11.8 A2.8,2.8 0 0 0 12.1,6.9 A4,4 0 0 0 4.5,7.4 A2.6,2.6 0 0 0 4.6,12.5 Z",
        // 札 (タグ)
        ["tag"] = "M1.8,2 H8 L14.2,8.2 L8.2,14.2 L1.8,7.8 Z M5,4.4 A0.9,0.9 0 1 1 5,6.2 A0.9,0.9 0 1 1 5,4.4 Z",
        // タブバー: 閉じる・新しいタブ・ピン・左右・閉じたグループ・設定 (つまみ)・選択中
        ["close"] = "M4,4 L12,12 M12,4 L4,12",
        ["plus"] = "M8,3 V13 M3,8 H13",
        ["pin"] = "M5.5,2 H10.5 M6.3,2 V7 L4,9.6 H12 L9.7,7 V2 M8,9.6 V14.2",
        ["left"] = "M10,3 L5,8 L10,13",
        ["down"] = "M3,6 L8,11 L13,6",
        ["right"] = "M6,3 L11,8 L6,13",
        ["groups"] = "M2,4 H14 V7 H2 Z M3.2,7 V13 H12.8 V7 M6.5,9.4 H9.5",
        ["settings"] = "M2,4.5 H8.4 M11.6,4.5 H14 M10,2.9 A1.6,1.6 0 1 1 10,6.1 A1.6,1.6 0 1 1 10,2.9 Z M2,11.5 H4.4 M7.6,11.5 H14 M6,9.9 A1.6,1.6 0 1 1 6,13.1 A1.6,1.6 0 1 1 6,9.9 Z",
        // GitHub: プルリクエスト・Issue (状態ごと)・フォーク・通知・アカウント・ブラウザ・公開 / 非公開 / 組織内
        ["pr"] = "M4,1.5 A1.6,1.6 0 1 1 4,4.7 A1.6,1.6 0 1 1 4,1.5 Z M4,11.3 A1.6,1.6 0 1 1 4,14.5 A1.6,1.6 0 1 1 4,11.3 Z M12,11.3 A1.6,1.6 0 1 1 12,14.5 A1.6,1.6 0 1 1 12,11.3 Z M4,4.7 L4,11.3 M12,11.3 L12,5.5 C12,4.3 11.2,3.5 10,3.5 L7.5,3.5 M9,2 L7.5,3.5 L9,5",
        ["pr-closed"] = "M4,1.5 A1.6,1.6 0 1 1 4,4.7 A1.6,1.6 0 1 1 4,1.5 Z M4,11.3 A1.6,1.6 0 1 1 4,14.5 A1.6,1.6 0 1 1 4,11.3 Z M12,11.3 A1.6,1.6 0 1 1 12,14.5 A1.6,1.6 0 1 1 12,11.3 Z M4,4.7 L4,11.3 M12,11.3 L12,8 M10.3,2 L13.7,5.4 M13.7,2 L10.3,5.4",
        ["issue"] = "M8,1.5 A6.5,6.5 0 1 1 7.99,1.5 Z M8,6.9 A1.1,1.1 0 1 1 7.99,6.9 Z",
        ["issue-closed"] = "M8,1.5 A6.5,6.5 0 1 1 7.99,1.5 Z M5,8.3 L7.1,10.4 L11,6.1",
        ["fork"] = "M4,1.5 A1.6,1.6 0 1 1 4,4.7 A1.6,1.6 0 1 1 4,1.5 Z M12,1.5 A1.6,1.6 0 1 1 12,4.7 A1.6,1.6 0 1 1 12,1.5 Z M8,11.3 A1.6,1.6 0 1 1 8,14.5 A1.6,1.6 0 1 1 8,11.3 Z M4,4.7 L4,5.8 C4,6.9 4.9,7.8 6,7.8 L10,7.8 C11.1,7.8 12,6.9 12,5.8 L12,4.7 M8,7.8 L8,11.3",
        ["bell"] = "M3,11.8 H13 L11.8,10 V7 A3.8,3.8 0 0 0 4.2,7 V10 Z M6.6,13.8 H9.4 M8,1.5 V3.2",
        ["person"] = "M8,2 A2.8,2.8 0 1 1 7.99,2 Z M2.5,14 C2.5,10.8 5,9.5 8,9.5 C11,9.5 13.5,10.8 13.5,14",
        ["web"] = "M8,1.8 A6.2,6.2 0 1 1 8,14.2 A6.2,6.2 0 1 1 8,1.8 Z M1.8,8 H14.2 M8,1.8 C5,5 5,11 8,14.2 M8,1.8 C11,5 11,11 8,14.2",
        ["lock"] = "M3.5,7 H12.5 V14 H3.5 Z M5.3,7 V4.8 A2.7,2.7 0 0 1 10.7,4.8 V7",
        ["org"] = "M2.5,14 V2.5 H9.5 V14 M9.5,6.5 H13.5 V14 M1.5,14 H14.5 M5,5.5 H7 M5,8.5 H7 M5,11.5 H7",
        ["check"] = "M3,8.5 L6.5,12 L13,4.5",
    };

    private static readonly Dictionary<string, Geometry> Cache = new();

    /// <summary>プルリクエスト / Issue の状態のアイコン。</summary>
    public static string For(GitHub.GhItem item) => item.ChipKey switch { "merged" => "merge", "closed" => "pr-closed", "done" => "issue-closed", _ => item.IsPull ? "pr" : "issue" };

    public static bool Has(string name) => Paths.ContainsKey(name);

    /// <summary>名前のアイコンを、指定の大きさと色の線で作る。</summary>
    public static Control Create(string name, double size, IBrush stroke, double thickness = 1.3) => FromData(Paths[name], size, stroke, thickness);

    /// <summary>図形のデータ (SVG のパス) から作る。</summary>
    public static Control FromData(string data, double size, IBrush stroke, double thickness = 1.3)
    {
        if (!Cache.TryGetValue(data, out var g)) Cache[data] = g = Geometry.Parse(data);
        return new Avalonia.Controls.Shapes.Path
        {
            Data = g, Stroke = stroke, StrokeThickness = thickness, Width = size, Height = size, Stretch = Stretch.Uniform,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
    }
}
