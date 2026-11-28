using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Edamichi.Views;

/// <summary>
/// 設定画面の「見た目で選ぶ」カード (アイコン・名前・説明・プレビューを横に並べ、選んだものを強調)。
/// 変更ファイルの表示方法・テーマ・Git 用語の表示・コミット欄の位置で使う。
/// </summary>
public static class OptionCards
{
    public sealed record Option(string Key, string Title, string Description, FrameworkElement Preview, FrameworkElement? Icon = null);

    private static Brush Res(FrameworkElement owner, string key) => (Brush)owner.FindResource(key);

    /// <summary>カードを横に並べる。戻り値の関数で、選ばれているカードの Key を取り出す。</summary>
    public static (FrameworkElement View, Func<string> Selected) Create(IReadOnlyList<Option> options, string current, FrameworkElement owner)
    {
        var selected = options.Any(o => o.Key == current) ? current : options[0].Key;
        var grid = new UniformGrid { Rows = 1, Columns = options.Count, Margin = new Thickness(0, 0, 0, 10) };
        var frames = new List<(string Key, Border Frame)>();

        void Refresh()
        {
            foreach (var (k, fr) in frames)
            {
                var on = k == selected;
                fr.BorderBrush = on ? Res(owner, "Accent") : Res(owner, "BorderBrush");
                fr.Background = on ? Res(owner, "Select") : Res(owner, "Bg0");
            }
        }

        foreach (var o in options)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
            if (o.Icon != null) head.Children.Add(new Border { Child = o.Icon, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(new TextBlock { Text = o.Title, FontWeight = FontWeights.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
            var body = new StackPanel
            {
                Children =
                {
                    head,
                    new TextBlock { Text = o.Description, FontSize = 11, Foreground = Res(owner, "TextDim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), MinHeight = 28 },
                    o.Preview,
                },
            };
            var frame = new Border { BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 8, 10, 10), Child = body };
            var card = new Button
            {
                Content = frame, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, o == options[^1] ? 0 : 8, 0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                ToolTip = o.Title + " — " + o.Description,
                Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) },
            };
            var key = o.Key;
            card.Click += (_, _) => { selected = key; Refresh(); };
            System.Windows.Automation.AutomationProperties.SetName(card, o.Title);
            frames.Add((o.Key, frame));
            grid.Children.Add(card);
        }
        Refresh();
        return (grid, () => selected);
    }

    // ------------------------------------------------------------------ プレビュー

    /// <summary>テーマのプレビュー: そのテーマの配色で描いた小さなウィンドウ (タイトルバー・サイドバー・コミット一覧)。</summary>
    public static FrameworkElement ThemePreview(string theme)
    {
        var dict = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Edamichi;component/Themes/Colors.{theme}.xaml") };
        Brush B(string key) => dict[key] as Brush ?? Brushes.Gray;
        var c = new Canvas { Width = 200, Height = 86, ClipToBounds = true };
        void Rect(double x, double y, double w, double h, Brush fill, double r = 0) =>
            c.Children.Add(new Rectangle { Width = w, Height = h, Fill = fill, RadiusX = r, RadiusY = r, Margin = new Thickness(x, y, 0, 0) });
        Rect(0, 0, 200, 86, B("Bg0"));
        Rect(0, 0, 200, 12, B("Bg2"));
        Rect(6, 4, 30, 4, B("TextDim"), 2);
        Rect(0, 12, 46, 74, B("Bg1"));
        Rect(4, 20, 38, 9, B("Select"), 2);
        foreach (var (y, w) in new[] { (23.0, 24.0), (36.0, 30.0), (46.0, 20.0), (56.0, 26.0), (66.0, 22.0) })
            Rect(8, y, w, 3, y == 23 ? B("Text") : B("TextDim"), 1.5);
        Rect(46, 12, 1, 74, B("BorderBrush"));
        // コミット一覧 (1 行目は選択中、ブランチのラベル付き)
        Rect(47, 18, 153, 11, B("Select"));
        for (int i = 0; i < 6; i++)
        {
            double y = 22 + i * 11;
            c.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = B("Accent"), Margin = new Thickness(54, y - 1, 0, 0) });
            if (i == 0) Rect(64, y - 1.5, 26, 6, B("Accent"), 2);
            Rect(i == 0 ? 94 : 66, y, i == 0 ? 60 : 70 + (i % 3) * 14, 3, i == 0 ? B("Text") : B("TextDim"), 1.5);
        }
        c.Children.Add(new Line { X1 = 56.5, Y1 = 22, X2 = 56.5, Y2 = 80, Stroke = B("Accent"), StrokeThickness = 1 });
        return new Border
        {
            BorderBrush = B("BorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Center, Child = c, ClipToBounds = true,
        };
    }

    /// <summary>Git 用語の表示のプレビュー: ツールバーのボタン (アイコン + 文言) をその表記で並べたもの。</summary>
    public static FrameworkElement ToolbarPreview(bool english, FrameworkElement owner)
    {
        var items = english
            ? new[] { ("", "Fetch"), ("", "Pull"), ("", "Push"), ("", "Stash") }
            : new[] { ("", "フェッチ"), ("", "プル"), ("", "プッシュ"), ("", "スタッシュ") };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var (glyph, label) in items)
            row.Children.Add(new StackPanel
            {
                Margin = new Thickness(5, 0, 5, 0), MinWidth = 34,
                Children =
                {
                    new TextBlock { Text = glyph, FontFamily = (FontFamily)owner.FindResource("IconFont"), FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Res(owner, "Text") },
                    new TextBlock { Text = label, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Res(owner, "TextDim"), Margin = new Thickness(0, 2, 0, 0) },
                },
            });
        return new Border
        {
            Background = Res(owner, "Bg2"), BorderBrush = Res(owner, "BorderBrush"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(4, 7, 4, 6), Child = row,
        };
    }

    /// <summary>コミット欄の位置のプレビュー: ファイル一覧・差分・コミット欄 (強調色) の配置を箱で描いたもの。</summary>
    public static FrameworkElement CommitBoxPreview(bool belowDiff, FrameworkElement owner)
    {
        var c = new Canvas { Width = 200, Height = 86 };
        void Box(double x, double y, double w, double h, string fill, string? stroke = null, double thick = 1) =>
            c.Children.Add(new Rectangle
            {
                Width = w, Height = h, Fill = Res(owner, fill), Stroke = stroke != null ? Res(owner, stroke) : null,
                StrokeThickness = thick, RadiusX = 2, RadiusY = 2, Margin = new Thickness(x, y, 0, 0),
            });
        void Lines(double x, double y, int n, double w)
        {
            for (int i = 0; i < n; i++)
                c.Children.Add(new Rectangle { Width = w - (i % 3) * 8, Height = 2.5, Fill = Res(owner, "TextDim"), RadiusX = 1, RadiusY = 1, Margin = new Thickness(x, y + i * 7, 0, 0) });
        }
        Box(0, 0, 200, 86, "Bg0", "BorderBrush");
        // ファイル一覧 (左) と差分 (右)
        Box(2, 2, 66, 82, "Bg1");
        Lines(8, 8, belowDiff ? 10 : 6, 50);
        Lines(76, 8, belowDiff ? 6 : 10, 112);
        // コミット欄
        if (belowDiff) Box(72, 54, 124, 28, "Bg2", "Accent", 1.5);
        else Box(4, 54, 62, 28, "Bg2", "Accent", 1.5);
        return new Border { HorizontalAlignment = HorizontalAlignment.Center, Child = c };
    }
}
