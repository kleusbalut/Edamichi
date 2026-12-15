using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Edamichi;

public partial class MainWindow
{
    private RepoTab? _dragTab;
    private TabGroup? _dragGroup;
    private Point _dragStart;
    private List<RepoTab>? _dragTabs;
    /// <summary>ピン留めしたタブを動かしているか (ピン留めしたタブはその中だけ、ほかのタブはピン留めしたタブの右だけで動かせる)。</summary>
    private bool _dragPinned;

    private FrameworkElement? TabPart(RepoTab tab, string name) =>
        TabStrip.ItemContainerGenerator.ContainerFromItem(tab) is ContentPresenter { ContentTemplate: { } template } container
            ? template.FindName(name, container) as FrameworkElement : null;

    private void OnTabStripMouseDown(object sender, MouseButtonEventArgs e)
    {
        EndTabDrag();
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
        for (var element = e.OriginalSource as Visual; element != null && element != TabStrip;
            element = VisualTreeHelper.GetParent(element) as Visual)
        {
            if (element is Button) return;
            if (element is FrameworkElement { Tag: "chip", DataContext: RepoTab { Group: { } group } })
            {
                _dragGroup = group;
                break;
            }
            if (element is FrameworkElement { Name: "tab", DataContext: RepoTab tab })
            {
                _dragTab = tab;
                break;
            }
        }
        _dragStart = e.GetPosition(TabStrip);
    }

    private void OnTabStripMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTab == null && _dragGroup == null) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndTabDrag();
            return;
        }
        var pos = e.GetPosition(TabStrip);
        if (_dragTabs == null)
        {
            if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            _dragTabs = _dragGroup != null
                ? _tabs.Where(t => t.Group == _dragGroup).ToList()
                : TargetTabs(_dragTab!);
            // つかんだタブの側で動かす (Ctrl / Shift で選んだタブにピン留めの有無が混ざっていたら、つかんだタブの側にそろえる)
            _dragPinned = _dragGroup != null ? IsGroupPinned(_dragGroup) : _dragTab!.IsPinned;
            if (!TabStrip.CaptureMouse() || _dragTabs == null)
            {
                EndTabDrag();
                return;
            }
        }
        UpdateDragAutoScroll(e.GetPosition(TabBar).X);
        var target = FindTabDrop(ClampToVisibleTabs(pos.X));
        ShowTabDropMarker(target.X, target.Group);
    }

    // ---- ドラッグ中、タブバーの端に寄せると自動でスクロールする (タブが収まらないとき)

    private System.Windows.Threading.DispatcherTimer? _dragScrollTimer;
    /// <summary>1 回 (約 16ms) にずらす量 (負 = 左へ)。</summary>
    private double _dragScrollStep;
    /// <summary>最後のマウスの位置 (TabBar の座標)。</summary>
    private double _dragScrollX;

    private void UpdateDragAutoScroll(double x)
    {
        _dragScrollX = x;
        const double zone = 48;   // 端からこの幅に入ったらスクロールする (端に近いほど速く)
        var (left, right) = TabBar.TabsViewport;
        double step = 0;
        if (TabBar.IsOverflowing && !_dragPinned)   // ピン留めしたタブはスクロールしない
        {
            if (x < left + zone) step = -(left + zone - x);
            else if (x > right - zone) step = x - (right - zone);
        }
        _dragScrollStep = Math.Clamp(step, -zone, zone) / 3;   // 最大で 1 回 16px
        if (_dragScrollStep == 0) { _dragScrollTimer?.Stop(); return; }
        if (_dragScrollTimer == null)
        {
            _dragScrollTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _dragScrollTimer.Tick += (_, _) =>
            {
                if (_dragTabs == null || !TabBar.ScrollBy(_dragScrollStep)) { _dragScrollTimer.Stop(); return; }
                TabBar.UpdateLayout();
                var target = FindTabDrop(ClampToVisibleTabs(TabBar.TranslatePoint(new Point(_dragScrollX, 0), TabStrip).X));
                ShowTabDropMarker(target.X, target.Group);
            };
        }
        if (!_dragScrollTimer.IsEnabled) _dragScrollTimer.Start();
    }

    /// <summary>テスト用: 最後のタブをドラッグして、タブバーの左端に寄せたままにする (自動でスクロールし、落とす位置の目印が出る)。</summary>
    private async Task DragToLeftEdgeForTestAsync()
    {
        if (_tabs.Count == 0) return;
        _dragTab = _tabs[^1];
        _dragTabs = new List<RepoTab> { _dragTab };
        _dragPinned = _dragTab.IsPinned;
        UpdateDragAutoScroll(TabBar.TabsViewport.Left + 4);
        await Task.Delay(900);
        _dragScrollTimer?.Stop();
    }

    /// <summary>
    /// 落とす位置は、動かしているタブの側の、見えている範囲に収める。
    /// ピン留めしたタブ: ピン留めしたタブの中だけ。ほかのタブ: ピン留めしたタブの右の、スクロールして見えている範囲だけ
    /// (‹ › や「+」、ピン留めしたタブの上では、見えている端のタブの位置に)。
    /// </summary>
    private double ClampToVisibleTabs(double x)
    {
        int pinned = PinnedCount;
        double pinnedRight = pinned > 0 && TabStrip.ItemContainerGenerator.ContainerFromIndex(pinned - 1) is FrameworkElement last
            ? last.TranslatePoint(new Point(last.ActualWidth, 0), TabStrip).X : 0;
        if (_dragPinned) return pinned > 0 ? Math.Clamp(x, 1, Math.Max(1, pinnedRight - 1)) : x;
        double l = pinned < _tabs.Count && TabStrip.ItemContainerGenerator.ContainerFromIndex(pinned) is FrameworkElement first
            ? first.TranslatePoint(new Point(0, 0), TabStrip).X : pinnedRight;
        double r = TabStrip.ActualWidth;
        if (TabBar.IsOverflowing)
        {
            var (left, right) = TabBar.TabsViewport;
            l = Math.Max(l, TabBar.TranslatePoint(new Point(left, 0), TabStrip).X);
            r = TabBar.TranslatePoint(new Point(right, 0), TabStrip).X;
        }
        return Math.Clamp(x, l + 1, Math.Max(l + 1, r - 1));
    }

    private void ShowTabDropMarker(double x, TabGroup? group)
    {
        TabDropMarkerOffset.X = x - TabDropMarker.Width / 2;
        TabDropMarker.Background = group == null ? (Brush)FindResource("Accent") : TabGroup.BrushOf(group.Color);
        TabDropMarker.Visibility = Visibility.Visible;
    }

    private void OnTabStripMouseUp(object sender, MouseButtonEventArgs e)
    {
        var dragged = _dragTabs;
        var group = _dragGroup;
        var tab = _dragTab;
        bool pinned = _dragPinned;
        if (dragged == null)
        {
            EndTabDrag();
            if (tab != null) ClearTabSelection();
            return;
        }

        e.Handled = true;
        (int Index, TabGroup? Group, double X) target;
        try
        {
            var pos = e.GetPosition(TabStrip);
            if (dragged.Count == 0 || dragged.Any(t => !_tabs.Contains(t)) ||
                pos.Y < -TabStrip.ActualHeight || pos.Y > 2 * TabStrip.ActualHeight) return;
            target = FindTabDrop(ClampToVisibleTabs(pos.X));
        }
        finally
        {
            EndTabDrag();
        }
        MoveTabs(dragged, target.Index);
        foreach (var t in dragged) t.IsPinned = pinned;
        if (group == null)
        {
            foreach (var t in dragged) t.Group = target.Group;
            if (target.Group is { } joined && _active?.Group == joined) joined.Collapsed = false;
        }
        NormalizePins();
        RefreshTabGroups();
        SaveOpenRepos();
    }

    private void OnTabStripLostCapture(object sender, MouseEventArgs e)
    {
        if (!TabStrip.IsMouseCaptured && _dragTabs != null) EndTabDrag();
    }

    private void EndTabDrag()
    {
        _dragTab = null;
        _dragGroup = null;
        _dragTabs = null;
        _dragScrollTimer?.Stop();
        TabDropMarker.Visibility = Visibility.Collapsed;
        if (TabStrip.IsMouseCaptured) TabStrip.ReleaseMouseCapture();
    }

    private (int Index, TabGroup? Group, double X) FindTabDrop(double x)
    {
        (double Left, double Right) Bounds(FrameworkElement element)
        {
            double left = element.TranslatePoint(new Point(0, 0), TabStrip).X;
            return (left, left + element.ActualWidth);
        }

        for (int i = 0; i < _tabs.Count; i++)
        {
            var tab = _tabs[i];
            var group = tab.Group;
            if (TabStrip.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container) continue;
            var (left, right) = Bounds(container);
            if (group != null && _dragGroup != null)
            {
                int last = _tabs.IndexOf(_tabs.Last(t => t.Group == group));
                if (TabStrip.ItemContainerGenerator.ContainerFromIndex(last) is FrameworkElement end)
                    right = Bounds(end).Right;
                if (x < right) return x < (left + right) / 2 ? (i, null, left) : (last + 1, null, right);
                i = last;
                continue;
            }

            if (x >= right || right <= left) continue;
            if (group == null)
                return x < (left + right) / 2 ? (i, null, left) : (i + 1, null, right);

            if (TabPart(tab, "chip") is { IsVisible: true } chip)
            {
                var chipRight = Bounds(chip).Right;
                int last = _tabs.IndexOf(_tabs.Last(t => t.Group == group));
                if (x < left + (chipRight - left) / 3) return (i, null, left);
                if (group.Collapsed)
                    return x > left + (right - left) * 0.75 ? (last + 1, null, right) : (last + 1, group, right);
                if (x < chipRight) return (i, group, chipRight);
                left = chipRight;
            }
            bool isLast = i + 1 == _tabs.Count || _tabs[i + 1].Group != group;
            if (isLast && x > right - (right - left) * 0.2) return (i + 1, null, right);
            return x < (left + right) / 2 ? (i, group, left) : (i + 1, group, right);
        }
        return (_tabs.Count, null, TabStrip.ActualWidth);
    }
}
