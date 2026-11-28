using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Views;

namespace Edamichi.Linux.Views;

/// <summary>
/// 取り込みのプレビュー: IntegrateScenario (Edamichi.Core) が作ったフレームのうち、最後 (結果) の状態を
/// コミット一覧と同じ並び (左にグラフ、バッジ、件名、右端に SHA) で描き、下に結果の説明を出す。
/// Windows 版 (Views/IntegratePreview) はフレームの間をアニメーションでつなぐが、Linux 版は結果の図だけ。
/// </summary>
public sealed class PreviewBox : Border
{
    private readonly PreviewSurface _surface = new();
    private readonly TextBlock _step = new() { FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), Foreground = Palette.TextDim, FontFamily = Palette.MonoFont };
    private readonly TextBlock _caption = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Text };

    public PreviewBox()
    {
        BorderBrush = Palette.BorderBrush;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        Background = Palette.Bg0;
        ClipToBounds = true;
        var captionBar = new Border
        {
            Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 7, 12, 8), MinHeight = 40, CornerRadius = new CornerRadius(0, 0, 6, 6),
        };
        var dock = new DockPanel();
        DockPanel.SetDock(_step, Dock.Left);
        dock.Children.Add(_step);
        dock.Children.Add(_caption);
        captionBar.Child = dock;
        var root = new DockPanel();
        DockPanel.SetDock(captionBar, Dock.Bottom);
        root.Children.Add(captionBar);
        root.Children.Add(_surface);
        Child = root;
    }

    /// <summary>結果 (最後のフレーム) を表示する。</summary>
    public void Show(List<PFrame> frames)
    {
        _surface.Rows = Math.Max(4, frames.Count == 0 ? 0 : frames.Max(f => f.Nodes.Count == 0 ? 0 : f.Nodes.Max(n => n.R)) + 1);
        _surface.Frame = frames.Count > 0 ? frames[^1] : null;
        _surface.InvalidateMeasure();
        _surface.InvalidateVisual();
        _step.Text = frames.Count > 0 ? $"{frames.Count}/{frames.Count}" : "";   // Windows 版のステップ表示と同じ (結果 = 最後のステップ)
        SetCaption(frames.Count > 0 ? frames[^1].Caption : "");
    }

    /// <summary>**強調** を太字にして表示する。</summary>
    private void SetCaption(string text)
    {
        var inlines = new InlineCollection();
        var parts = text.Split("**");
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            inlines.Add(new Run(Terms.T(parts[i])) { FontWeight = i % 2 == 1 ? FontWeight.Bold : FontWeight.Normal });
        }
        _caption.Inlines = inlines;
    }
}

/// <summary>描画面 (Windows 版 IntegratePreview.Surface と同じ寸法・描き方)。</summary>
public sealed class PreviewSurface : Control
{
    public const double RowH = 26;
    private const double Pad = 10;
    public PFrame? Frame { get; set; }
    public double Rows { get; set; } = 5;

    private static readonly Typeface Ui = new(Palette.UiFont);
    private static readonly Typeface UiBold = new(Palette.UiFont, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface Mono = new(Palette.MonoFont);

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width, Pad * 2 + Rows * RowH);

    private static double X(double lane) => 16 + lane * 16;
    private static double Y(double row) => Pad + RowH / 2 + row * RowH;

    private static FormattedText Text(string s, Typeface tf, double size, IBrush b) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, b);

    public override void Render(DrawingContext dc)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        dc.DrawRectangle(Palette.Bg0, null, new Rect(0, 0, w, h));
        var f = Frame;
        if (f == null) return;
        if (f.Danger > 0.01)
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(f.Danger * 40), 0xF0, 0x63, 0x6B)), null, new Rect(0, 0, w, h));

        var byId = f.Nodes.ToDictionary(n => n.Id);
        // HEAD の行 (選択中の色)
        if (f.Head != null && byId.TryGetValue(f.Head, out var head) && head.O > 0.05)
            using (dc.PushOpacity(0.6 * head.O))
                dc.DrawRectangle(Palette.Select, null, new Rect(0, Y(head.R) - RowH / 2 + 1, w, RowH - 2));

        // 線 (子 → 親)。レーンが違うときは、縦に下りてから曲がる
        foreach (var (from, to, eo) in f.Edges)
        {
            if (!byId.TryGetValue(from, out var a) || !byId.TryGetValue(to, out var b)) continue;
            var op = Math.Min(a.O, b.O) * eo;
            if (op <= 0.01) continue;
            double x1 = X(a.L), y1 = Y(a.R) - a.Lift * 5, x2 = X(b.L), y2 = Y(b.R) - b.Lift * 5;
            var color = Math.Abs(a.L - b.L) < 0.01 ? a.Color : (a.L > b.L ? a.Color : b.Color);
            var dash = a.Ghost || b.Ghost ? new DashStyle(new double[] { 2, 2 }, 0) : null;
            var pen = new Pen(GraphCell.BrushFor(color), 2, dash, PenLineCap.Round);
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(x1, y1), false);
                if (Math.Abs(x1 - x2) < 0.5) ctx.LineTo(new Point(x2, y2));
                else
                {
                    var turn = Math.Max(y1, y2 - RowH);
                    ctx.LineTo(new Point(x1, turn));
                    ctx.CubicBezierTo(new Point(x1, y2 - RowH / 2), new Point(x2, y2 - RowH / 2), new Point(x2, y2));
                }
                ctx.EndFigure(false);
            }
            using (dc.PushOpacity(op))
                dc.DrawGeometry(null, pen, g);
        }

        double textLeft = X(2.6);
        foreach (var n in f.Nodes)
        {
            if (n.O <= 0.01) continue;
            using var _ = dc.PushOpacity(n.O);
            double x = X(n.L), y = Y(n.R) - n.Lift * 5;
            var lane = GraphCell.BrushFor(n.Color);
            var c = new Point(x, y);
            if (n.Merge) dc.DrawEllipse(Palette.Bg0, new Pen(lane, 2), c, 4.5, 4.5);
            else if (n.Ghost || n.Staged) dc.DrawEllipse(null, new Pen(lane, 1.5, new DashStyle(new double[] { 1.5, 1.5 }, 0)), c, 4, 4);
            else if (n.More) dc.DrawEllipse(lane, null, c, 2.2, 2.2);
            else dc.DrawEllipse(lane, null, c, 4.5, 4.5);

            double tx = textLeft;
            foreach (var b in n.Badges)
            {
                if (b.O <= 0.01) continue;
                using var __ = dc.PushOpacity(b.O);
                var label = Text((b.Current ? "✓ " : "") + b.Text, b.Current ? UiBold : Ui, 11, Brushes.White);
                var bw = label.Width + 10;
                var bg = b.Current ? Palette.BadgeCurrent : b.Remote ? Palette.BadgeRemote : Palette.BadgeLocal;
                dc.DrawRectangle(bg, null, new Rect(tx, y - 8.5, bw, 17), 3, 3);
                dc.DrawText(label, new Point(tx + 5, y - label.Height / 2));
                tx += bw + 4;
                if (b.Lock)
                {
                    var lt = Text("🔒 " + L("変わりません"), Ui, 11, Palette.TextDim);
                    dc.DrawText(lt, new Point(tx, y - lt.Height / 2));
                    tx += lt.Width + 8;
                }
                if (b.Warn)
                {
                    var wt = Text(L("⚠ 強制プッシュが必要"), Ui, 11, Palette.StModified);
                    dc.DrawText(wt, new Point(tx, y - wt.Height / 2));
                    tx += wt.Width + 8;
                }
            }

            var shaText = n.Sha != null ? Text(n.Sha, Mono, 11, n.ShaHi ? Palette.StModified : Palette.TextDim) : null;
            var right = w - 10 - (shaText?.Width ?? 0) - 12;
            var subj = Text(n.Subject, n.Bold ? UiBold : Ui, 12, n.Ghost || n.More || n.Staged ? Palette.TextDim : Palette.Text);
            subj.MaxTextWidth = Math.Max(10, right - tx);
            subj.MaxLineCount = 1;
            subj.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(subj, new Point(tx + 2, y - subj.Height / 2));
            if (shaText != null) dc.DrawText(shaText, new Point(w - 10 - shaText.Width, y - shaText.Height / 2));
        }
    }
}
