using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Edamichi.Views;

/// <summary>
/// 変更ファイルの表示方法 (name / full / tree) を選ぶための部品。
/// 文字だけでは違いが分かりにくいので、各方法にアイコン (行の形) と、同じファイルを並べた小さなプレビューを付ける。
/// 設定画面のカードと、ファイル一覧の「表示 ▾」メニューで使う。
/// </summary>
public static class FileModePicker
{
    public sealed record Mode(string Key, string Title, string Description);

    public static readonly IReadOnlyList<Mode> Modes = new[]
    {
        new Mode("name", L("ファイル名を先に"), L("ファイル名の後ろに、薄い色でフォルダを表示")),
        new Mode("full", L("パスで表示"), L("リポジトリのルートからのパスをそのまま表示")),
        new Mode("tree", L("フォルダのツリー"), L("フォルダごとにまとめ、フォルダ単位でステージ")),
    };

    /// <summary>プレビューに並べるファイル (同じ 3 つを、表示方法ごとに並べ替えて見せる)。</summary>
    private static readonly (string Folder, string Name)[] Samples =
    {
        ("src/ui", "Login.cs"),
        ("src/ui", "Menu.xaml"),
        ("", "README.md"),
    };

    private static Brush Res(FrameworkElement owner, string key) => (Brush)owner.FindResource(key);

    /// <summary>表示方法のアイコン: 一覧の行の形を線で描いたもの (濃い線 = ファイル名、薄い線 = フォルダ)。</summary>
    public static FrameworkElement Icon(string key, FrameworkElement owner, double scale = 1)
    {
        var strong = Res(owner, "Text");
        var dim = Res(owner, "TextDim");
        var accent = Res(owner, "Accent");
        var c = new Canvas { Width = 22, Height = 18, LayoutTransform = new ScaleTransform(scale, scale), SnapsToDevicePixels = true };
        void Bar(double x, double y, double w, Brush b, double h = 2.4) =>
            c.Children.Add(new Rectangle { Width = w, Height = h, RadiusX = 1.2, RadiusY = 1.2, Fill = b, Margin = new Thickness(x, y, 0, 0) });
        void Line(double x1, double y1, double x2, double y2) =>
            c.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = dim, StrokeThickness = 1.1 });

        switch (key)
        {
            case "full":
                // フォルダ / フォルダ / ファイル名 を 1 本の線に (区切りの「/」を斜めの線で)
                foreach (var y in new[] { 2.0, 8.0, 14.0 })
                {
                    Bar(0, y, 5, dim);
                    Line(6.2, y + 3, 7.6, y - 0.6);
                    Bar(8.6, y, 4, dim);
                    Line(13.8, y + 3, 15.2, y - 0.6);
                    Bar(16.2, y, 5.8, strong);
                }
                break;
            case "tree":
                // フォルダ (色付き) と、その下に字下げしたファイル
                Bar(0, 1.5, 9, accent, 3.2);
                Line(2.5, 5, 2.5, 15.2);
                Line(2.5, 9.2, 6, 9.2);
                Line(2.5, 15.2, 6, 15.2);
                Bar(7, 8, 13, strong);
                Bar(7, 14, 10, strong);
                break;
            default:
                // ファイル名 (濃い) の後ろにフォルダ (薄い)
                foreach (var (y, w) in new[] { (2.0, 10.0), (8.0, 12.0), (14.0, 8.0) })
                {
                    Bar(0, y, w, strong);
                    Bar(w + 2.5, y, 22 - w - 2.5, dim);
                }
                break;
        }
        return c;
    }

    /// <summary>同じファイルを、その表示方法で並べた小さな一覧。</summary>
    public static FrameworkElement Preview(string key, FrameworkElement owner)
    {
        var strong = Res(owner, "Text");
        var dim = Res(owner, "TextDim");
        var panel = new StackPanel();
        TextBlock Row(double indent = 0) => new() { FontSize = 11, Margin = new Thickness(indent, 1, 0, 1), TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock FileIcon() => new()
        {
            Text = "", FontFamily = (FontFamily)owner.FindResource("IconFont"), FontSize = 10, Foreground = dim,
            Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
        };

        switch (key)
        {
            case "full":
                foreach (var (folder, name) in Samples)
                {
                    var t = Row();
                    t.Inlines.Add(FileIconInline(FileIcon()));
                    if (folder != "") t.Inlines.Add(new System.Windows.Documents.Run(folder + "/") { Foreground = dim });
                    t.Inlines.Add(new System.Windows.Documents.Run(name) { Foreground = strong });
                    panel.Children.Add(t);
                }
                break;
            case "tree":
                var f = Row();
                f.Inlines.Add(new System.Windows.Documents.Run("▾ ") { Foreground = dim });
                f.Inlines.Add(FileIconInline(new TextBlock
                {
                    Text = "", FontFamily = (FontFamily)owner.FindResource("IconFont"), FontSize = 10, Foreground = Res(owner, "Accent"),
                    Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
                }));
                f.Inlines.Add(new System.Windows.Documents.Run("src/ui") { Foreground = strong, FontWeight = FontWeights.SemiBold });
                panel.Children.Add(f);
                foreach (var (folder, name) in Samples.Where(s => s.Folder != ""))
                {
                    var t = Row(18);
                    t.Inlines.Add(FileIconInline(FileIcon()));
                    t.Inlines.Add(new System.Windows.Documents.Run(name) { Foreground = strong });
                    panel.Children.Add(t);
                }
                var r = Row();
                r.Inlines.Add(FileIconInline(FileIcon()));
                r.Inlines.Add(new System.Windows.Documents.Run("README.md") { Foreground = strong });
                panel.Children.Add(r);
                break;
            default:
                foreach (var (folder, name) in Samples)
                {
                    var t = Row();
                    t.Inlines.Add(FileIconInline(FileIcon()));
                    t.Inlines.Add(new System.Windows.Documents.Run(name) { Foreground = strong });
                    if (folder != "") t.Inlines.Add(new System.Windows.Documents.Run("  " + folder) { Foreground = dim });
                    panel.Children.Add(t);
                }
                break;
        }
        return new Border
        {
            Background = Res(owner, "Bg1"), BorderBrush = Res(owner, "BorderBrush"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 4, 8, 4), Child = panel,
        };
    }

    private static System.Windows.Documents.InlineUIContainer FileIconInline(UIElement e) =>
        new(e) { BaselineAlignment = BaselineAlignment.Center };

    /// <summary>
    /// 設定画面用: 3 つの表示方法をカード (アイコン・名前・説明・プレビュー) で横に並べる。
    /// 戻り値の関数で、選ばれている方法 (name / full / tree) を取り出す。
    /// </summary>
    public static (FrameworkElement View, Func<string> Selected) Cards(string current, FrameworkElement owner) =>
        OptionCards.Create(Modes.Select(m => new OptionCards.Option(m.Key, m.Title, m.Description, Preview(m.Key, owner), Icon(m.Key, owner, 1.1))).ToList(),
            current, owner);

    /// <summary>「表示 ▾」メニューの項目: アイコン・名前・説明と、右にプレビュー。</summary>
    public static MenuItem MenuItemFor(Mode m, bool isChecked, FrameworkElement owner)
    {
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 190, Margin = new Thickness(0, 0, 12, 0) };
        texts.Children.Add(new TextBlock { Text = m.Title, FontWeight = isChecked ? FontWeights.SemiBold : FontWeights.Normal });
        texts.Children.Add(new TextBlock { Text = m.Description, FontSize = 11, Foreground = Res(owner, "TextDim"), TextWrapping = TextWrapping.Wrap });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        row.Children.Add(new Border { Child = Icon(m.Key, owner, 1.1), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(texts);
        var preview = (Border)Preview(m.Key, owner);
        preview.Width = 170;
        if (isChecked) { preview.BorderBrush = Res(owner, "Accent"); preview.BorderThickness = new Thickness(1.5); }
        row.Children.Add(preview);
        return new MenuItem { Header = row, Tag = "soft" };   // 選択中も説明が読めるように薄い選択色 (Controls.xaml)
    }
}
