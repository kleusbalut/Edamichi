using System.Windows;
using System.Windows.Media;

namespace Edamichi.Graph;

/// <summary>コミット一覧の1行分のグラフを描画する。</summary>
public sealed class GraphCell : FrameworkElement
{
    public const double LaneWidth = 14;
    public const double LeftPad = 8;

    private static readonly Brush[] Brushes;
    private static readonly Pen[] Pens;
    private static Pen NodeRing;
    private static Brush HeadFill;

    /// <summary>ノードの縁取り色を現在のテーマの背景色に合わせる。</summary>
    public static void RefreshTheme()
    {
        if (Application.Current?.TryFindResource("Bg0") is SolidColorBrush bg)
        {
            var b = new SolidColorBrush(bg.Color);
            b.Freeze();
            HeadFill = b;
            var p = new Pen(b, 1.5);
            p.Freeze();
            NodeRing = p;
        }
    }

    static GraphCell()
    {
        var hex = new[] { "#4EA1F7", "#F0A33C", "#4FC97B", "#E8618F", "#A985F5", "#3FC9C9", "#E3CF4A", "#F07052" };
        Brushes = new Brush[hex.Length];
        Pens = new Pen[hex.Length];
        for (int i = 0; i < hex.Length; i++)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex[i]));
            b.Freeze();
            Brushes[i] = b;
            var p = new Pen(b, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            p.Freeze();
            Pens[i] = p;
        }
        var ring = new SolidColorBrush(Color.FromRgb(0x1E, 0x1F, 0x22));
        ring.Freeze();
        NodeRing = new Pen(ring, 1.5);
        NodeRing.Freeze();
        HeadFill = new SolidColorBrush(Color.FromRgb(0x1E, 0x1F, 0x22));
        HeadFill.Freeze();
    }

    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row), typeof(GraphRow), typeof(GraphCell),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public GraphRow? Row
    {
        get => (GraphRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public static double X(int lane) => LeftPad + lane * LaneWidth;

    public static Brush BrushFor(int color) => Brushes[color % Brushes.Length];

    protected override void OnRender(DrawingContext dc)
    {
        var row = Row;
        if (row == null) return;
        double h = ActualHeight;
        if (h <= 0) return;
        double mid = h / 2;

        // 背景を透明で塗ってヒットテストを有効に
        dc.DrawRectangle(System.Windows.Media.Brushes.Transparent, null, new Rect(0, 0, ActualWidth, h));

        foreach (var l in row.Lines)
        {
            var pen = Pens[l.Color % Pens.Length];
            double x1 = X(l.FromLane), x2 = X(l.ToLane);
            double y1 = l.TopHalf ? 0 : mid;
            double y2 = l.TopHalf ? mid : h;
            if (Math.Abs(x1 - x2) < 0.1)
            {
                dc.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
            }
            else
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(x1, y1), false, false);
                    double cy = (y1 + y2) / 2;
                    ctx.BezierTo(new Point(x1, cy), new Point(x2, cy), new Point(x2, y2), true, true);
                }
                g.Freeze();
                dc.DrawGeometry(null, pen, g);
            }
        }

        var center = new Point(X(row.NodeLane), mid);
        var brush = Brushes[row.NodeColor % Brushes.Length];
        if (row.IsHead)
        {
            dc.DrawEllipse(HeadFill, Pens[row.NodeColor % Pens.Length], center, 4.5, 4.5);
            dc.DrawEllipse(brush, null, center, 2.2, 2.2);
        }
        else if (row.IsMerge)
        {
            dc.DrawEllipse(brush, NodeRing, center, 3.6, 3.6);
        }
        else
        {
            dc.DrawEllipse(brush, NodeRing, center, 4.6, 4.6);
        }
    }
}
