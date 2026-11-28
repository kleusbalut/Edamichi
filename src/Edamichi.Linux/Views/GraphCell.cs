using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Edamichi.Graph;

namespace Edamichi.Linux.Views;

/// <summary>
/// コミット一覧の 1 行分のグラフを描く (Windows 版の Graph/GraphCell と同じ寸法・色・形)。
/// レーンの割り当ては Edamichi.Core の GraphBuilder が済ませた GraphRow を使う。
/// </summary>
public sealed class GraphCell : Control
{
    public const double LaneWidth = 14;
    public const double LeftPad = 8;

    private static readonly IBrush[] Brushes;
    private static readonly IPen[] Pens;
    private static readonly IPen NodeRing = new ImmutablePen(new ImmutableSolidColorBrush(Palette.CBg0), 1.5);
    private static readonly IBrush HeadFill = new ImmutableSolidColorBrush(Palette.CBg0);

    static GraphCell()
    {
        var hex = new[] { "#4EA1F7", "#F0A33C", "#4FC97B", "#E8618F", "#A985F5", "#3FC9C9", "#E3CF4A", "#F07052" };
        Brushes = new IBrush[hex.Length];
        Pens = new IPen[hex.Length];
        for (int i = 0; i < hex.Length; i++)
        {
            var b = new ImmutableSolidColorBrush(Color.Parse(hex[i]));
            Brushes[i] = b;
            Pens[i] = new ImmutablePen(b, 2, lineCap: PenLineCap.Round);
        }
        AffectsRender<GraphCell>(RowProperty);
    }

    public static readonly StyledProperty<GraphRow?> RowProperty =
        AvaloniaProperty.Register<GraphCell, GraphRow?>(nameof(Row));

    public GraphRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public static double X(double lane) => LeftPad + lane * LaneWidth;

    /// <summary>レーンの色 (色番号 → ブラシ)。取り込みのプレビューでも同じ色を使う。</summary>
    public static IBrush BrushFor(int color) => Brushes[color % Brushes.Length];

    /// <summary>レーンの数からグラフの列の幅を決める (Windows 版と同じ式。30 レーンで打ち切り)。</summary>
    public static double WidthFor(int lanes) => LeftPad * 2 + (Math.Min(lanes, 30) - 1) * LaneWidth + 4;

    public override void Render(DrawingContext dc)
    {
        var row = Row;
        if (row == null) return;
        double h = Bounds.Height;
        if (h <= 0) return;
        double mid = h / 2;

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
                    ctx.BeginFigure(new Point(x1, y1), false);
                    double cy = (y1 + y2) / 2;
                    ctx.CubicBezierTo(new Point(x1, cy), new Point(x2, cy), new Point(x2, y2));
                    ctx.EndFigure(false);
                }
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
