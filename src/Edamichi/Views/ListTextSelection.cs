using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Edamichi.Views;

/// <summary>
/// 行の一覧 (ListBox) の文字列の選択: テキストエディタのように、ドラッグで文字単位に選んでコピーできる (複数行にまたがってもよい)。
/// 差分ビュー・ファイルの表示で使う。
///
/// 行は ListBox の項目 (仮想化) なので、選択は「行の番号 + 行の中の文字の位置」で持ち、見えている行にだけ背景を描く。
/// 行のテンプレートには、文字列の TextBlock (名前は textName で決める) と、選択の背景を描く Canvas (名前は selLayer) を置く。
/// クリック (ドラッグしない) はこれまでどおり行の選択。少し動かしてから文字列の選択に切り替える。
/// 1 行に文字列が 2 つある (左右表示) ときは「側」(0 / 1) で区別し、ドラッグを始めた側だけを選ぶ。
/// </summary>
public sealed class ListTextSelection
{
    /// <summary>文字の位置: 行 (Items の番号) と、その行の文字列の中の位置。</summary>
    private readonly record struct TextPos(int Row, int Offset)
    {
        public static bool operator <(TextPos a, TextPos b) => a.Row < b.Row || (a.Row == b.Row && a.Offset < b.Offset);
        public static bool operator >(TextPos a, TextPos b) => b < a;
    }

    private readonly ListBox _list;
    private readonly Func<object, int, string?> _rowText;
    private readonly Func<int, string> _textName;
    private TextPos? _anchor, _caret;
    private int _side;
    private TextPos? _press;
    private int _pressSide;
    private Point _pressPoint;
    private bool _selecting;
    private DispatcherTimer? _autoScroll;
    private ScrollViewer? _scroll;
    private bool _repaintQueued;
    /// <summary>行 → Items の番号 (見えている行の番号を速く引くため)。</summary>
    private Dictionary<object, int> _rowIndex = new(ReferenceEqualityComparer.Instance);

    /// <param name="rowText">行の文字列 (項目, 側)。選べない行 (見出しなど) は null。</param>
    /// <param name="textName">側の文字列の TextBlock の名前 (テンプレートの中の名前)。</param>
    public ListTextSelection(ListBox list, Func<object, int, string?> rowText, Func<int, string> textName)
    {
        _list = list;
        _rowText = rowText;
        _textName = textName;
        list.PreviewMouseLeftButtonDown += OnMouseDown;
        list.PreviewMouseMove += OnMouseMove;
        list.PreviewMouseLeftButtonUp += OnMouseUp;
        list.LostMouseCapture += (_, _) => { if (_selecting) EndDrag(); };
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => QueueRepaint()));
        list.SizeChanged += (_, _) => QueueRepaint();
    }

    /// <summary>ドラッグが一覧の外へ出たとき、左右にもスクロールするか (折り返して表示するときは false)。</summary>
    public bool HorizontalAutoScroll { get; set; } = true;

    /// <summary>表示する行が変わった (ItemsSource を変えたあと): 選択を消して、行の番号を作り直す。</summary>
    public void Reset()
    {
        _anchor = _caret = null;
        _press = null;
        _rowIndex = new(ReferenceEqualityComparer.Instance);
        if (_list.ItemsSource != null)
        {
            int i = 0;
            foreach (var item in _list.Items) _rowIndex[item] = i++;
        }
        QueueRepaint();
    }

    public bool HasSelection => _anchor is { } a && _caret is { } c && a != c;

    /// <summary>選んだ文字列 (行は改行でつなぐ。選べない行は含めない)。選んでいなければ null。</summary>
    public string? SelectedText
    {
        get
        {
            if (!HasSelection) return null;
            var (s, e) = Ordered();
            var parts = new List<string>();
            for (int row = s.Row; row <= e.Row; row++)
            {
                if (RowText(row, _side) is not { } text) continue;
                int a = row == s.Row ? Math.Min(s.Offset, text.Length) : 0;
                int b = row == e.Row ? Math.Min(e.Offset, text.Length) : text.Length;
                parts.Add(text[a..Math.Max(a, b)]);
            }
            return string.Join(Environment.NewLine, parts);
        }
    }

    /// <summary>選んだ文字列があればクリップボードに入れる。入れたら true。</summary>
    public bool Copy()
    {
        if (SelectedText is not { } text) return false;
        CopyMenu.Copy(text.Length == 0 ? " " : text);
        return true;
    }

    /// <summary>テスト用: 行 fromRow の fromOffset から、行 toRow の toOffset までを選ぶ。</summary>
    public string? SelectForTest(int fromRow, int fromOffset, int toRow, int toOffset, int side = 0)
    {
        _side = side;
        _anchor = new TextPos(fromRow, fromOffset);
        _caret = new TextPos(toRow, toOffset);
        _list.UnselectAll();
        Repaint();
        return SelectedText;
    }

    private (TextPos Start, TextPos End) Ordered()
    {
        var a = _anchor!.Value;
        var c = _caret!.Value;
        return a < c ? (a, c) : (c, a);
    }

    private string? RowText(int row, int side) =>
        row >= 0 && row < _list.Items.Count && _list.Items[row] is { } item ? _rowText(item, side) : null;

    /// <summary>名前から側を引く (どの側の文字列でもなければ null)。</summary>
    private int? SideOf(string name)
    {
        for (int side = 0; side < 2; side++)
            if (_textName(side) == name) return side;
        return null;
    }

    // ---------------------------------------------------------------- マウス

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _press = null;
        if (HasSelection) { _anchor = _caret = null; QueueRepaint(); }
        if (Keyboard.Modifiers != ModifierKeys.None) return;   // Shift / Ctrl + クリックは行の選択
        // 文字列の上で押したときだけ、ドラッグで文字列を選べる
        if (e.OriginalSource is not DependencyObject src || FindTextBlockAncestor(src) is not { } tb || SideOf(tb.Name) is not { } side) return;
        _pressSide = side;
        _pressPoint = e.GetPosition(_list);
        _press = HitTextPos(_pressPoint, side);
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_selecting)
        {
            UpdateCaret(e.GetPosition(_list));
            e.Handled = true;   // ListBox がドラッグで行を選ばないように
            return;
        }
        if (_press is not { } press || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(_list);
        if (Math.Abs(p.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        // ドラッグになった: 行の選択をやめて、文字列の選択を始める
        _selecting = true;
        _side = _pressSide;
        _anchor = press;
        _list.UnselectAll();
        _list.Focus();
        _list.CaptureMouse();
        _autoScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, (_, _) => AutoScrollTick(), _list.Dispatcher);
        _autoScroll.Start();
        UpdateCaret(p);
        e.Handled = true;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        _press = null;
        if (!_selecting) return;
        UpdateCaret(e.GetPosition(_list));
        EndDrag();
        e.Handled = true;
    }

    private void EndDrag()
    {
        _selecting = false;
        _autoScroll?.Stop();
        if (_list.IsMouseCaptured) _list.ReleaseMouseCapture();
    }

    private void UpdateCaret(Point p)
    {
        if (HitTextPos(p, _side) is not { } pos || pos == _caret) return;
        _caret = pos;
        QueueRepaint();
    }

    /// <summary>ドラッグ中に上下 (と左右) の外へ出たら、そちらへスクロールする。</summary>
    private void AutoScrollTick()
    {
        if (!_selecting || Scroll() is not { } sv) return;
        var p = Mouse.GetPosition(sv);
        static double Step(double over) => Math.Min(60, 6 + over / 2);
        bool moved = false;
        if (p.Y < 0) { sv.ScrollToVerticalOffset(sv.VerticalOffset - Step(-p.Y)); moved = true; }
        else if (p.Y > sv.ViewportHeight) { sv.ScrollToVerticalOffset(sv.VerticalOffset + Step(p.Y - sv.ViewportHeight)); moved = true; }
        if (HorizontalAutoScroll)
        {
            if (p.X < 0) { sv.ScrollToHorizontalOffset(sv.HorizontalOffset - Step(-p.X)); moved = true; }
            else if (p.X > sv.ViewportWidth) { sv.ScrollToHorizontalOffset(sv.HorizontalOffset + Step(p.X - sv.ViewportWidth)); moved = true; }
        }
        if (moved)
        {
            sv.UpdateLayout();
            UpdateCaret(Mouse.GetPosition(_list));
        }
    }

    /// <summary>一覧の中の点にある文字の位置 (いちばん近い行の、いちばん近い文字の間)。表示中の行がなければ null。</summary>
    private TextPos? HitTextPos(Point inList, int side)
    {
        if (Scroll() is not { } sv) return null;
        var p = _list.TranslatePoint(inList, sv);
        double y = Math.Clamp(p.Y, 0, Math.Max(0, sv.ViewportHeight - 1));
        ListBoxItem? best = null;
        double bestDist = double.MaxValue;
        foreach (var item in RealizedItems())
        {
            if (!item.IsVisible) continue;
            var top = item.TranslatePoint(new Point(0, 0), sv).Y;
            var bottom = top + item.ActualHeight;
            double d = y < top ? top - y : y > bottom ? y - bottom : 0;
            if (d < bestDist) { bestDist = d; best = item; }
            if (d == 0) break;
        }
        if (best == null || !_rowIndex.TryGetValue(best.DataContext, out var row)) return null;
        if (FindInTemplate<TextBlock>(best, _textName(side)) is not { } tb || RowText(row, side) is not { } text || !tb.IsVisible)
            return new TextPos(row, 0);
        var pt = sv.TranslatePoint(new Point(p.X, y), tb);
        pt.Y = Math.Clamp(pt.Y, 0, Math.Max(0, tb.ActualHeight - 1));
        return new TextPos(row, OffsetAt(tb, text, pt));
    }

    /// <summary>TextBlock の中の点に最も近い文字の間の位置 (0 ～ 文字数)。</summary>
    private static int OffsetAt(TextBlock tb, string text, Point pt)
    {
        if (text.Length == 0 || tb.Inlines.FirstInline is not Run run) return 0;
        if (pt.X <= 0 && tb.TextWrapping == TextWrapping.NoWrap) return 0;
        var ptr = tb.GetPositionFromPoint(pt, snapToText: true);
        if (ptr == null) return pt.X <= 0 ? 0 : text.Length;
        return Math.Clamp(run.ContentStart.GetOffsetToPosition(ptr), 0, text.Length);
    }

    // ---------------------------------------------------------------- 描画

    private void QueueRepaint()
    {
        if (_repaintQueued) return;
        _repaintQueued = true;
        _list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { _repaintQueued = false; Repaint(); });
    }

    /// <summary>見えている行に、選んだ文字列の背景を描く (行の作り直しやスクロールのたびに描き直す)。</summary>
    private void Repaint()
    {
        bool any = HasSelection;
        var (s, e) = any ? Ordered() : (default, default);
        Brush? brush = null;
        foreach (var item in RealizedItems())
        {
            if (FindInTemplate<Canvas>(item, "selLayer") is not { } canvas) continue;
            canvas.Children.Clear();
            if (!any || !_rowIndex.TryGetValue(item.DataContext, out var row) || row < s.Row || row > e.Row) continue;
            if (RowText(row, _side) is not { } text || FindInTemplate<TextBlock>(item, _textName(_side)) is not { } tb || !tb.IsVisible) continue;
            int a = row == s.Row ? Math.Min(s.Offset, text.Length) : 0;
            int b = row == e.Row ? Math.Min(e.Offset, text.Length) : text.Length;
            bool eol = row != e.Row;   // 行の終わりの改行も選んでいる (エディタと同じく少しはみ出して見せる)
            brush ??= SelectionBrush();
            foreach (var r in SelectionRects(tb, a, b, eol))
            {
                var tl = tb.TranslatePoint(r.TopLeft, canvas);
                var rect = new Rectangle { Width = Math.Max(1, r.Width), Height = r.Height, Fill = brush };
                Canvas.SetLeft(rect, tl.X);
                Canvas.SetTop(rect, tl.Y);
                canvas.Children.Add(rect);
            }
        }
    }

    private Brush SelectionBrush()
    {
        var c = (_list.TryFindResource("Accent") as SolidColorBrush)?.Color ?? Colors.SteelBlue;
        var brush = new SolidColorBrush(Color.FromArgb(0x80, c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }

    /// <summary>TextBlock の中で a から b の文字の背景の四角 (折り返した行は見た目の行ごと)。TextBlock の座標。</summary>
    private static List<Rect> SelectionRects(TextBlock tb, int a, int b, bool eol)
    {
        const double EolWidth = 7;
        var rects = new List<Rect>();
        if (tb.Inlines.FirstInline is not Run run || run.Text.Length == 0)
        {
            if (eol) rects.Add(new Rect(0, 0, EolWidth, Math.Max(1, tb.ActualHeight)));
            return rects;
        }
        TextPointer At(int k) => run.ContentStart.GetPositionAtOffset(k) ?? run.ContentEnd;
        var start = At(a).GetCharacterRect(LogicalDirection.Forward);
        double segLeft = start.Left, segTop = start.Top, segHeight = start.Height;
        for (int k = a + 1; k <= b; k++)
        {
            var fwd = At(k).GetCharacterRect(LogicalDirection.Forward);
            if (Math.Abs(fwd.Top - segTop) > 0.5 && k < b)
            {
                // 折り返し: 前の見た目の行の終わりで区切る
                var back = At(k).GetCharacterRect(LogicalDirection.Backward);
                rects.Add(new Rect(segLeft, segTop, Math.Max(0, back.Left - segLeft), segHeight));
                segLeft = fwd.Left; segTop = fwd.Top; segHeight = fwd.Height;
            }
        }
        var end = b > a ? At(b).GetCharacterRect(LogicalDirection.Backward) : start;
        double right = end.Left + (eol ? EolWidth : 0);
        if (right > segLeft) rects.Add(new Rect(segLeft, segTop, right - segLeft, segHeight));
        return rects;
    }

    // ---------------------------------------------------------------- 見つける

    private ScrollViewer? Scroll() => _scroll ??= FindDescendant<ScrollViewer>(_list);

    /// <summary>いま作られている (見えている付近の) 行の項目。</summary>
    private IEnumerable<ListBoxItem> RealizedItems()
    {
        if (FindDescendant<VirtualizingStackPanel>(_list) is not { } panel) yield break;
        foreach (var child in panel.Children)
            if (child is ListBoxItem item) yield return item;
    }

    private static T? FindInTemplate<T>(ListBoxItem item, string name) where T : FrameworkElement
    {
        if (FindDescendant<ContentPresenter>(item) is not { ContentTemplate: { } template } presenter) return null;
        try { return template.FindName(name, presenter) as T; }
        catch (InvalidOperationException) { return null; }   // まだテンプレートを当てていない
    }

    private static TextBlock? FindTextBlockAncestor(DependencyObject d)
    {
        for (var cur = d; cur != null && cur is not ListBoxItem; cur = cur is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur))
            if (cur is TextBlock tb) return tb;
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (FindDescendant<T>(c) is { } found) return found;
        }
        return null;
    }
}
