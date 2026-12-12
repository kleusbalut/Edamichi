using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Edamichi.Views;

/// <summary>
/// タブバーの左側: [閉じたタブグループ][タブ][‹ ›][＋][空き (ウィンドウのドラッグ)] を並べる。
/// タブが収まらないときは、タブを (TabStripPanel で) 縮め、それでも収まらなければ横にスクロールする。
/// ＋は、収まっているときは最後のタブのすぐ右、スクロールするときは右端 (空きの手前) に常に出す。
/// ‹ › (スクロールのボタン) はスクロールするときだけ出す。出し入れで収まるかどうかが変わらないように、
/// 収まるかどうかは ‹ › の幅を除かずに決め、スクロールするときだけ ‹ › の分を空ける。
/// </summary>
public sealed class TabBarPanel : Panel
{
    /// <summary>スクロールしていても残す、ウィンドウをドラッグできる空き。</summary>
    private const double MinFiller = 40;
    private double _offset;
    private double _visible;
    private double _extent;
    /// <summary>
    /// 見えるようにしたいタブ (BringIntoView。選んでいるタブ)。並べたあとに位置を見てスクロールする。
    /// タブの幅が変わったとき (読み込みで変更の印が付いた・ウィンドウの幅が変わったなど) も、見えるように合わせ直す。
    /// </summary>
    private FrameworkElement? _bringTarget;
    private bool _bringPending;
    private double _lastExtent = -1, _lastVisible = -1;

    public TabBarPanel()
    {
        AddHandler(RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler(OnBringIntoView));
    }

    // 子: 0 = 閉じたタブグループのボタン、1 = タブ (TabStrip と目印)、2 = ‹ ›、3 = ＋、4 = 空き
    private UIElement? Child(int i) => i < InternalChildren.Count ? InternalChildren[i] : null;

    /// <summary>タブがスクロールしているか (収まりきらない)。</summary>
    public bool IsOverflowing => _extent > _visible + 0.5;

    protected override Size MeasureOverride(Size available)
    {
        var inf = new Size(double.PositiveInfinity, available.Height);
        Child(0)?.Measure(inf);
        Child(2)?.Measure(inf);
        Child(3)?.Measure(inf);
        double lead = Child(0)?.DesiredSize.Width ?? 0, plus = Child(3)?.DesiredSize.Width ?? 0;
        double room = double.IsInfinity(available.Width) ? double.PositiveInfinity : Math.Max(0, available.Width - lead - plus - MinFiller);
        // タブは幅の制限なしで測る (制限すると望む幅が切り詰められ、スクロールの幅がわからない)。
        // 収めたい幅は FitWidth で TabStripPanel に伝える (それに合わせて名前を縮める)
        if (Child(1) is { } tabsChild)
        {
            if (TabStripPanel.GetFitWidth(tabsChild) != room) TabStripPanel.SetFitWidth(tabsChild, room);
            tabsChild.Measure(new Size(double.PositiveInfinity, available.Height));
        }
        Child(4)?.Measure(new Size(0, available.Height));
        double tabs = Child(1)?.DesiredSize.Width ?? 0;
        double h = Math.Max(Child(1)?.DesiredSize.Height ?? 0, Math.Max(Child(0)?.DesiredSize.Height ?? 0, Child(3)?.DesiredSize.Height ?? 0));
        double w = double.IsInfinity(available.Width) ? lead + tabs + plus + MinFiller : available.Width;
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double lead = Child(0)?.DesiredSize.Width ?? 0, plus = Child(3)?.DesiredSize.Width ?? 0;
        double room = Math.Max(0, final.Width - lead - plus - MinFiller);
        _extent = Child(1)?.DesiredSize.Width ?? 0;
        bool overflow = _extent > room + 0.5;
        double arrows = overflow ? Child(2)?.DesiredSize.Width ?? 0 : 0;
        _visible = overflow ? Math.Max(0, room - arrows) : _extent;
        _offset = Math.Clamp(_offset, 0, Math.Max(0, _extent - _visible));
        // タブの高さの帯 (下寄せ) に、ボタンを縦中央でそろえる (以前の StackPanel の下寄せと同じ見た目)
        double band = Math.Min(final.Height, Child(1)?.DesiredSize.Height ?? final.Height);
        double top = final.Height - band;
        Child(0)?.Arrange(new Rect(0, top, lead, band));
        if (Child(1) is { } tabs)
        {
            tabs.Arrange(new Rect(lead - _offset, top, _extent, band));
            // 見えるようにしたいタブ: 並べた位置を見て、はみ出していればずらして並べ直す
            bool resized = _extent != _lastExtent || _visible != _lastVisible;
            _lastExtent = _extent;
            _lastVisible = _visible;
            if (_bringTarget is { } target && (_bringPending || resized))
            {
                _bringPending = false;
                if (IsOverflowing && tabs.IsAncestorOf(target) && target.ActualWidth > 0)
                {
                    double left = target.TranslatePoint(new Point(0, 0), tabs).X, right = left + target.ActualWidth;
                    const double margin = 24;   // 隣のタブが少し見えるように
                    double o = _offset;
                    if (right + margin > o + _visible) o = right + margin - _visible;
                    if (left - margin < o) o = left - margin;
                    o = Math.Clamp(o, 0, _extent - _visible);
                    if (o != _offset) { _offset = o; tabs.Arrange(new Rect(lead - _offset, top, _extent, band)); }
                }
            }
            tabs.Clip = IsOverflowing ? new RectangleGeometry(new Rect(_offset, -2, _visible, band + 4)) : null;
        }
        if (Child(2) is { } scroll)
        {
            // ‹ ›: スクロールしないときは幅 0 で置いて、描かない・押せないようにする (表示を切り替えると、並べ直しが繰り返されるため)
            scroll.Arrange(new Rect(lead + _visible, top, arrows, band));
            scroll.Clip = overflow ? null : Geometry.Empty;
            scroll.IsHitTestVisible = overflow;
        }
        Child(3)?.Arrange(new Rect(lead + _visible + arrows, top, plus, band));
        double rest = lead + _visible + arrows + plus;
        Child(4)?.Arrange(new Rect(rest, 0, Math.Max(0, final.Width - rest), final.Height));
        return final;
    }

    /// <summary>タブを横にずらす (マウスのホイールなど)。</summary>
    public void ScrollBy(double dx)
    {
        if (!IsOverflowing) return;
        _offset = Math.Clamp(_offset + dx, 0, _extent - _visible);
        InvalidateArrange();
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (!IsOverflowing || Child(1) is not { } tabs || !tabs.IsMouseOver) return;
        ScrollBy(-e.Delta / 2.0);
        e.Handled = true;
    }

    /// <summary>選んだタブ (BringIntoView) が見えるようにスクロールする。</summary>
    private void OnBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (Child(1) is not FrameworkElement tabs || e.TargetObject is not FrameworkElement target || !tabs.IsAncestorOf(target)) return;
        e.Handled = true;
        _bringTarget = target;   // 並べるときにスクロールする (まだ並べていない・幅が変わる途中でも合うように)
        _bringPending = true;
        InvalidateArrange();
    }
}

/// <summary>
/// タブを横に並べるパネル。幅が足りないときは、タブの名前の幅 (NameMaxWidth) を MinNameWidth まで縮めて収める。
/// それでも収まらないときは、縮めた幅のまま並べる (TabBarPanel がスクロールする)。
/// </summary>
public sealed class TabStripPanel : Panel
{
    /// <summary>タブの名前の最大の幅 (タブのテンプレートの名前の MaxWidth が、これを継承して使う)。</summary>
    public static readonly DependencyProperty NameMaxWidthProperty = DependencyProperty.RegisterAttached(
        "NameMaxWidth", typeof(double), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(MaxNameWidth, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>収めたい幅 (TabBarPanel がタブの部分に設定し、継承で届く。無限 = 縮めない)。</summary>
    public static readonly DependencyProperty FitWidthProperty = DependencyProperty.RegisterAttached(
        "FitWidth", typeof(double), typeof(TabStripPanel),
        new FrameworkPropertyMetadata(double.PositiveInfinity, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static double GetFitWidth(DependencyObject o) => (double)o.GetValue(FitWidthProperty);
    public static void SetFitWidth(DependencyObject o, double v) => o.SetValue(FitWidthProperty, v);

    public static double GetNameMaxWidth(DependencyObject o) => (double)o.GetValue(NameMaxWidthProperty);
    public static void SetNameMaxWidth(DependencyObject o, double v) => o.SetValue(NameMaxWidthProperty, v);

    /// <summary>ふだんの名前の最大の幅。</summary>
    public const double MaxNameWidth = 200;
    /// <summary>縮めるときの下限 (これより狭くはせず、スクロールにする)。</summary>
    public const double MinNameWidth = 64;

    private double MeasureAll(double cap, double height)
    {
        double sum = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (GetNameMaxWidth(c) != cap) SetNameMaxWidth(c, cap);
            c.Measure(new Size(double.PositiveInfinity, height));
            sum += c.DesiredSize.Width;
        }
        return sum;
    }

    protected override Size MeasureOverride(Size measureSize)
    {
        double h = measureSize.Height;
        var available = new Size(Math.Min(measureSize.Width, GetFitWidth(this)), h);
        double full = MeasureAll(MaxNameWidth, h);
        double height = InternalChildren.Cast<UIElement>().Select(c => c.DesiredSize.Height).DefaultIfEmpty(0).Max();
        if (double.IsInfinity(available.Width) || full <= available.Width) return new Size(full, height);

        // 名前の幅を cap にしたときの、タブごとの幅 = (下限まで縮めたときの幅) + (名前のうち、下限を超えて cap までの分)
        var wide = InternalChildren.Cast<UIElement>().Select(c => c.DesiredSize.Width).ToList();
        double narrowSum = MeasureAll(MinNameWidth, h);
        var narrow = InternalChildren.Cast<UIElement>().Select(c => c.DesiredSize.Width).ToList();
        double At(double cap)
        {
            double s = 0;
            for (int i = 0; i < wide.Count; i++)
            {
                double name = wide[i] - narrow[i] + MinNameWidth;   // その名前の幅 (MaxNameWidth まで)。縮まないものは MinNameWidth 以下
                s += narrow[i] + Math.Max(0, Math.Min(name, cap) - MinNameWidth);
            }
            return s;
        }
        if (narrowSum >= available.Width) return new Size(narrowSum, height);   // 縮めても収まらない: スクロール
        double lo = MinNameWidth, hi = MaxNameWidth;
        for (int k = 0; k < 20; k++)
        {
            double mid = (lo + hi) / 2;
            if (At(mid) <= available.Width) lo = mid; else hi = mid;
        }
        // 文字の幅の丸めで、見積もりより少し広くなることがある: 収まるまで 1 ずつ狭める
        double cap = Math.Floor(lo), sum = MeasureAll(cap, h);
        while (sum > available.Width && cap > MinNameWidth) sum = MeasureAll(--cap, h);
        return new Size(sum, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double x = 0;
        foreach (UIElement c in InternalChildren)
        {
            c.Arrange(new Rect(x, 0, c.DesiredSize.Width, final.Height));
            x += c.DesiredSize.Width;
        }
        return final;
    }
}
