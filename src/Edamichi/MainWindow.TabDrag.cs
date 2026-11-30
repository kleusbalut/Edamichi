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
            if (!TabStrip.CaptureMouse() || _dragTabs == null)
            {
                EndTabDrag();
                return;
            }
        }
        var target = FindTabDrop(pos.X);
        ShowTabDropMarker(target.X, target.Group);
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
            target = FindTabDrop(pos.X);
        }
        finally
        {
            EndTabDrag();
        }
        MoveTabs(dragged, target.Index);
        if (group == null)
        {
            foreach (var t in dragged) t.Group = target.Group;
            if (target.Group is { } joined && _active?.Group == joined) joined.Collapsed = false;
        }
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
