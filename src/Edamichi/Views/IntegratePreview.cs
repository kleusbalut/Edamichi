using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Edamichi.Graph;

namespace Edamichi.Views;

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

/// <summary>
/// マージ / リベースの「押すとこうなる」を、コミット一覧と同じ部品 (グラフの線と点・ブランチのバッジ・件名・SHA) で動かして見せる枠。
/// 下に説明文とステップの点。視覚効果を減らす設定やテストでは最後の状態だけを表示する。
/// </summary>
public sealed class IntegratePreview : Border
{
    private readonly Surface _surface = new();
    private readonly TextBlock _step = new() { FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly TextBlock _caption = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.None };
    private readonly StackPanel _pips = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };

    private List<PFrame> _frames = new();
    private int _index;
    private int _captionIndex;
    private DateTime _segmentStart;
    private bool _running;

    public IntegratePreview()
    {
        BorderBrush = Res("BorderBrush");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        Background = Res("Bg0");
        ClipToBounds = true;
        _step.Foreground = Res("TextDim");
        _step.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
        _caption.Foreground = Res("Text");

        var captionBar = new Border
        {
            Background = Res("Bg1"),
            BorderBrush = Res("BorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 7, 12, 8),
            MinHeight = 40,
            CornerRadius = new CornerRadius(0, 0, 6, 6),
        };
        var dock = new DockPanel();
        DockPanel.SetDock(_step, Dock.Left);
        DockPanel.SetDock(_pips, Dock.Right);
        dock.Children.Add(_step);
        dock.Children.Add(_pips);
        dock.Children.Add(_caption);
        captionBar.Child = dock;

        var root = new DockPanel();
        DockPanel.SetDock(captionBar, Dock.Bottom);
        root.Children.Add(captionBar);
        root.Children.Add(_surface);
        Child = root;
        Unloaded += (_, _) => Stop();
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    /// <summary>アニメーションで再生するか (設定の「取り込みのプレビューをアニメーションで再生」)。オフなら結果だけを表示。</summary>
    public static bool Animate { get; set; } = true;

    /// <summary>アニメーションを省くか (設定でオフ・テスト)。</summary>
    private static bool ReduceMotion => !Animate || (App.TestMode && !App.TestAnimate);

    /// <summary>最初から再生する。</summary>
    public void Play(List<PFrame> frames)
    {
        Stop();
        _frames = frames;
        _surface.Rows = Math.Max(4, frames.Max(f => f.Nodes.Count == 0 ? 0 : f.Nodes.Max(n => n.R)) + 1);
        _pips.Children.Clear();
        for (int i = 0; i < frames.Count; i++)
            _pips.Children.Add(new Border { Height = 6, Width = 6, CornerRadius = new CornerRadius(3), Margin = new Thickness(2, 0, 2, 0), Background = Res("Bg3") });
        if (frames.Count == 0) { _surface.Frame = null; _surface.InvalidateVisual(); return; }
        if (ReduceMotion || frames.Count == 1)
        {
            ShowIndex(frames.Count - 1);
            _surface.Frame = frames[^1];
            _surface.InvalidateVisual();
            return;
        }
        ShowIndex(0);
        _surface.Frame = frames[0];
        _surface.InvalidateVisual();
        _segmentStart = DateTime.Now;
        _running = true;
        CompositionTarget.Rendering += OnRendering;
    }

    /// <summary>テスト用 (GIF の撮影): 再生を止めて、最初から ms ミリ秒の時点の状態を表示する。全体の長さを返す。</summary>
    public double SeekForTest(double ms)
    {
        Stop();
        double total = 0;
        for (int i = 0; i + 1 < _frames.Count; i++) total += _frames[i].Hold + _frames[i + 1].Dur;
        if (_frames.Count == 0) return 0;
        double t0 = 0;
        for (int i = 0; i + 1 < _frames.Count; i++)
        {
            var a = _frames[i];
            var b = _frames[i + 1];
            if (ms < t0 + a.Hold) { _surface.Frame = a; ShowIndex(i); _surface.InvalidateVisual(); return total; }
            if (ms < t0 + a.Hold + b.Dur)
            {
                _surface.Frame = Mix(a, b, Ease((ms - t0 - a.Hold) / b.Dur));
                ShowIndex(i);
                ShowCaption(i + 1);
                _surface.InvalidateVisual();
                return total;
            }
            t0 += a.Hold + b.Dur;
        }
        _surface.Frame = _frames[^1];
        ShowIndex(_frames.Count - 1);
        _surface.InvalidateVisual();
        return total;
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_index >= _frames.Count - 1) { Stop(); return; }
        var a = _frames[_index];
        var b = _frames[_index + 1];
        var elapsed = (DateTime.Now - _segmentStart).TotalMilliseconds - a.Hold;
        if (elapsed <= 0) return;
        // 動き始めたら、次の説明を出す (いま動いているものの説明になるように)
        if (_captionIndex != _index + 1) ShowCaption(_index + 1);
        var t = Math.Min(1, elapsed / Math.Max(1, b.Dur));
        _surface.Frame = Mix(a, b, Ease(t));
        _surface.InvalidateVisual();
        if (t >= 1)
        {
            _index++;
            _segmentStart = DateTime.Now;
            _surface.Frame = b;
            if (_index >= _frames.Count - 1) Stop();
        }
    }

    private void ShowIndex(int i)
    {
        _index = i;
        ShowCaption(i);
    }

    /// <summary>i 番目のフレームの説明とステップの点を表示する。</summary>
    private void ShowCaption(int i)
    {
        _captionIndex = i;
        _step.Text = $"{i + 1}/{_frames.Count}";
        for (int k = 0; k < _pips.Children.Count; k++)
            if (_pips.Children[k] is Border p)
            {
                p.Width = k == i ? 16 : 6;
                p.Background = k == i ? Res("Accent") : Res("Bg3");
            }
        SetCaption(_frames[i].Caption);
    }

    /// <summary>**強調** を太字にして表示する。</summary>
    private void SetCaption(string text)
    {
        _caption.Inlines.Clear();
        var parts = text.Split("**");
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            var run = new Run(Terms.T(parts[i]));
            _caption.Inlines.Add(i % 2 == 1 ? new Bold(run) : run);
        }
    }

    private static double Ease(double t) => t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>2 枚のフレームを補間する。片方にしかない行・バッジ・線はフェードイン / アウト。</summary>
    public static PFrame Mix(PFrame a, PFrame b, double t)
    {
        var f = new PFrame { Head = t < .5 ? a.Head : b.Head, Danger = Lerp(a.Danger, b.Danger, t), Caption = b.Caption };
        foreach (var id in a.Nodes.Select(n => n.Id).Concat(b.Nodes.Select(n => n.Id)).Distinct())
        {
            var p = a.Find(id);
            var q = b.Find(id);
            if (p != null && q == null) { var n = p.Clone(); n.O = Lerp(p.O, 0, t); f.Nodes.Add(n); continue; }
            if (q != null && p == null) { var n = q.Clone(); n.O = Lerp(0, q.O, t); f.Nodes.Add(n); continue; }
            var m = q!.Clone();
            m.R = Lerp(p!.R, q.R, t);
            m.L = Lerp(p.L, q.L, t);
            m.Lift = Lerp(p.Lift, q.Lift, t);
            m.Glow = Lerp(p.Glow, q.Glow, t);
            m.O = Lerp(p.O, q.O, t);
            m.Sha = t < .5 ? p.Sha : q.Sha;
            m.ShaHi = t < .5 ? p.ShaHi : q.ShaHi;
            m.Color = t < .5 ? p.Color : q.Color;
            m.Badges = new List<PBadge>();
            foreach (var text in p.Badges.Select(x => x.Text).Concat(q.Badges.Select(x => x.Text)).Distinct())
            {
                var x = p.Badges.FirstOrDefault(z => z.Text == text);
                var y = q.Badges.FirstOrDefault(z => z.Text == text);
                if (x != null && y == null) { var c = x.Clone(); c.O = Lerp(x.O, 0, t); m.Badges.Add(c); }
                else if (y != null && x == null) { var c = y.Clone(); c.O = Lerp(0, y.O, t); m.Badges.Add(c); }
                else { var c = y!.Clone(); c.O = Lerp(x!.O, y.O, t); m.Badges.Add(c); }
            }
            f.Nodes.Add(m);
        }
        foreach (var key in a.Edges.Select(e => (e.From, e.To)).Concat(b.Edges.Select(e => (e.From, e.To))).Distinct())
        {
            var ea = a.Edges.FirstOrDefault(e => e.From == key.From && e.To == key.To);
            var eb = b.Edges.FirstOrDefault(e => e.From == key.From && e.To == key.To);
            double oa = ea.From != null ? ea.O : 0, ob = eb.From != null ? eb.O : 0;
            f.Edges.Add((key.From, key.To, Lerp(oa, ob, t)));
        }
        return f;
    }

    /// <summary>描画面: コミット一覧と同じ並び (左にグラフ、バッジ、件名、右端に SHA)。</summary>
    private sealed class Surface : FrameworkElement
    {
        public const double RowH = 26;
        private const double Pad = 10;
        public PFrame? Frame { get; set; }
        public double Rows { get; set; } = 5;

        protected override Size MeasureOverride(Size availableSize) =>
            new(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width, Pad * 2 + Rows * RowH);

        private static double X(double lane) => 16 + lane * 16;
        private static double Y(double row) => Pad + RowH / 2 + row * RowH;

        private static Brush LaneBrush(int color) => GraphCell.BrushFor(color);

        protected override void OnRender(DrawingContext dc)
        {
            var w = ActualWidth;
            var h = ActualHeight;
            dc.DrawRectangle(Res("Bg0"), null, new Rect(0, 0, w, h));
            var f = Frame;
            if (f == null) return;
            if (f.Danger > 0.01)
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(f.Danger * 40), 0xF0, 0x63, 0x6B)), null, new Rect(0, 0, w, h));

            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var ui = new Typeface((FontFamily)Application.Current.FindResource("UiFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var uiBold = new Typeface(ui.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var mono = new Typeface((FontFamily)Application.Current.FindResource("MonoFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var icon = new Typeface((FontFamily)Application.Current.FindResource("IconFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            FormattedText Text(string s, Typeface tf, double size, Brush b) =>
                new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, b, dpi);

            var byId = f.Nodes.ToDictionary(n => n.Id);
            // HEAD の行 (選択中の色)
            if (f.Head != null && byId.TryGetValue(f.Head, out var head) && head.O > 0.05)
            {
                dc.PushOpacity(0.6 * head.O);
                dc.DrawRectangle(Res("Select"), null, new Rect(0, Y(head.R) - RowH / 2 + 1, w, RowH - 2));
                dc.Pop();
            }

            // 線 (子 → 親)。レーンが違うときは GraphCell と同じく、縦に下りてから曲がる
            foreach (var (from, to, eo) in f.Edges)
            {
                if (!byId.TryGetValue(from, out var a) || !byId.TryGetValue(to, out var b)) continue;
                var op = Math.Min(a.O, b.O) * eo;
                if (op <= 0.01) continue;
                double x1 = X(a.L), y1 = Y(a.R) - a.Lift * 5, x2 = X(b.L), y2 = Y(b.R) - b.Lift * 5;
                var color = Math.Abs(a.L - b.L) < 0.01 ? a.Color : (a.L > b.L ? a.Color : b.Color);
                var pen = new Pen(LaneBrush(color), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                if (a.Ghost || b.Ghost) pen.DashStyle = new DashStyle(new double[] { 2, 2 }, 0);
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(x1, y1), false, false);
                    if (Math.Abs(x1 - x2) < 0.5) ctx.LineTo(new Point(x2, y2), true, false);
                    else
                    {
                        var turn = Math.Max(y1, y2 - RowH);
                        ctx.LineTo(new Point(x1, turn), true, false);
                        ctx.BezierTo(new Point(x1, y2 - RowH / 2), new Point(x2, y2 - RowH / 2), new Point(x2, y2), true, false);
                    }
                }
                g.Freeze();
                dc.PushOpacity(op);
                dc.DrawGeometry(null, pen, g);
                dc.Pop();
            }

            double textLeft = X(2.6);
            foreach (var n in f.Nodes)
            {
                if (n.O <= 0.01) continue;
                dc.PushOpacity(n.O);
                double x = X(n.L), y = Y(n.R) - n.Lift * 5;
                var lane = LaneBrush(n.Color);
                if (n.Lift > 0.01)
                {
                    dc.PushOpacity(0.35 * n.Lift);
                    dc.DrawRoundedRectangle(Brushes.Black, null, new Rect(textLeft - 6, y - RowH / 2 + 5, w - textLeft - 4, RowH - 6), 5, 5);
                    dc.Pop();
                }
                if (n.Glow > 0.01)
                {
                    dc.PushOpacity(0.25 * n.Glow);
                    dc.DrawEllipse(lane, null, new Point(x, y), 9 + 3 * n.Glow, 9 + 3 * n.Glow);
                    dc.Pop();
                }
                if (n.Merge) dc.DrawEllipse(Res("Bg0"), new Pen(lane, 2), new Point(x, y), 4.5, 4.5);
                else if (n.Ghost || n.Staged) dc.DrawEllipse(null, new Pen(lane, 1.5) { DashStyle = new DashStyle(new double[] { 1.5, 1.5 }, 0) }, new Point(x, y), 4, 4);
                else if (n.More) dc.DrawEllipse(lane, null, new Point(x, y), 2.2, 2.2);
                else dc.DrawEllipse(lane, null, new Point(x, y), 4.5, 4.5);

                double tx = textLeft;
                foreach (var b in n.Badges)
                {
                    if (b.O <= 0.01) continue;
                    dc.PushOpacity(b.O);
                    var label = Text((b.Current ? "✓ " : "") + b.Text, b.Current ? uiBold : ui, 11, Brushes.White);
                    var bw = label.Width + 10;
                    var bg = b.Current ? Res("Badge.Current") : b.Remote ? Res("Badge.Remote") : Res("Badge.Local");
                    dc.DrawRoundedRectangle(bg, null, new Rect(tx, y - 8.5, bw, 17), 3, 3);
                    dc.DrawText(label, new Point(tx + 5, y - label.Height / 2));
                    tx += bw + 4;
                    if (b.Lock)
                    {
                        var lk = Text("", icon, 10, Res("TextDim"));
                        dc.DrawText(lk, new Point(tx, y - lk.Height / 2));
                        var lt = Text(L("変わりません"), ui, 11, Res("TextDim"));
                        dc.DrawText(lt, new Point(tx + 13, y - lt.Height / 2));
                        tx += 13 + lt.Width + 8;
                    }
                    if (b.Warn)
                    {
                        var wt = Text(L("⚠ 強制プッシュが必要"), ui, 11, Res("St.Modified"));
                        dc.DrawText(wt, new Point(tx, y - wt.Height / 2));
                        tx += wt.Width + 8;
                    }
                    dc.Pop();
                }

                var shaText = n.Sha != null ? Text(n.Sha, mono, 11, n.ShaHi ? Res("St.Modified") : Res("TextDim")) : null;
                var right = w - 10 - (shaText?.Width ?? 0) - 12;
                var subj = Text(n.Subject, n.Bold ? uiBold : ui, 12,
                    n.Ghost || n.More || n.Staged ? Res("TextDim") : Res("Text"));
                subj.MaxTextWidth = Math.Max(10, right - tx);
                subj.MaxLineCount = 1;
                subj.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(subj, new Point(tx + 2, y - subj.Height / 2));
                if (shaText != null) dc.DrawText(shaText, new Point(w - 10 - shaText.Width, y - shaText.Height / 2));
                dc.Pop();
            }
        }
    }
}
