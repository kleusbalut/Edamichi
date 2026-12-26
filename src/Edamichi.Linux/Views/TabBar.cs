using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Edamichi.Linux.Views;

/// <summary>
/// タブバー: ピン留めしたタブ (スクロールしない) / ‹ / タブ / › / + / 右端に閉じたグループと設定。
/// 並び・グループの中身は持たず、Render で渡された並びを描くだけ。操作はイベントで知らせる (MainWindow.Tabs)。
/// </summary>
public sealed class TabBar : Border
{
    private const double BarHeight = 36;
    private readonly StackPanel _pinned = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly ScrollViewer _scroll;
    private readonly Button _left, _right;
    private readonly StackPanel _end = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _marker = new() { Width = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4), IsVisible = false, IsHitTestVisible = false };
    private readonly Button _add;
    public Button ClosedGroupsButton { get; }
    public Button SettingsButton { get; }
    public Button QuickButton { get; }
    /// <summary>GitHub の通知と、使うアカウント (中身は MainWindow が作る)。</summary>
    public Button BellButton { get; } = IconButton("bell", "");
    public Button AccountButton { get; } = IconButton("person", "");
    /// <summary>新しい版があるときだけ出す。</summary>
    public Button UpdateButton { get; } = new()
    {
        IsVisible = false, Focusable = false, Classes = { "accent" }, Padding = new Thickness(10, 3), Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center,
        Content = new TextBlock { Text = L("更新があります"), FontSize = 11.5 },
    };

    /// <summary>描いてあるタブ。Cell = ラベルとタブ、Chip = グループのラベル (先頭のタブだけ)、Body = タブ。</summary>
    private sealed record Part(RepoTab Tab, Control Cell, Control? Chip, Control Body);
    private List<Part> _parts = new();
    private RepoTab? _active;

    public event Action<RepoTab, KeyModifiers>? TabPressed;
    public event Action<RepoTab>? CloseRequested;
    public event Action? NewTabRequested;
    public event Action<TabGroup>? GroupClicked;
    public event Action<TabGroup, Control>? GroupEditRequested;
    /// <summary>タブの右クリックのメニュー。</summary>
    public Func<RepoTab, ContextMenu?>? MenuFor { get; set; }
    /// <summary>つかんだタブと一緒に動かすタブ (選んだタブ)。</summary>
    public Func<RepoTab, List<RepoTab>>? DragTargets { get; set; }
    /// <summary>落とした: 動かすタブ、動かしたグループ (タブだけなら null)、並びの境界、入れるグループ、つかんだタブのピン留め。</summary>
    public event Action<List<RepoTab>, TabGroup?, int, TabGroup?, bool>? Dropped;

    public TabBar()
    {
        Background = Palette.Bg2;
        BorderBrush = Palette.BorderBrush;
        BorderThickness = new Thickness(0, 0, 0, 1);
        Height = BarHeight;
        _scroll = new ScrollViewer { Content = _tabs, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _left = IconButton("left", L("左へスクロール"));
        _right = IconButton("right", L("右へスクロール"));
        _left.Click += (_, _) => ScrollBy(-240);
        _right.Click += (_, _) => ScrollBy(240);
        _add = IconButton("plus", L("新しいタブ") + (MacIntegration.IsMac ? " (⌘T)" : " (Ctrl+T)"));
        _add.Click += (_, _) => NewTabRequested?.Invoke();
        ClosedGroupsButton = IconButton("groups", L("閉じたグループを開く"));
        SettingsButton = IconButton("settings", L("設定"));
        QuickButton = new Button
        {
            Focusable = false, Padding = new Thickness(10, 3), Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center, Background = Palette.Bg1, BorderBrush = Palette.BorderBrush,
            Content = new TextBlock { Text = L("クイック起動") + "   " + MainWindow.Shortcut("Ctrl+P"), FontSize = 11.5, Foreground = Palette.TextDim },
        };
        _end.Children.Add(UpdateButton);
        _end.Children.Add(ClosedGroupsButton);
        _end.Children.Add(QuickButton);
        AccountButton.Padding = new Thickness(5, 4);
        _end.Children.Add(BellButton);
        _end.Children.Add(AccountButton);
        _end.Children.Add(SettingsButton);

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Children = { _pinned, _left, _scroll, _right, _add } };
        var dock = new DockPanel();
        DockPanel.SetDock(_end, Dock.Right);
        dock.Children.Add(_end);
        dock.Children.Add(strip);
        Child = new Panel { Children = { dock, _marker } };

        SizeChanged += (_, _) => Fit();
        _pinned.SizeChanged += (_, _) => Fit();
        _tabs.SizeChanged += (_, _) => Fit();
        _end.SizeChanged += (_, _) => Fit();
        _scroll.ScrollChanged += (_, _) => UpdateArrows();
        // ホイールで横にスクロールする
        AddHandler(PointerWheelChangedEvent, (_, e) => { if (Overflowing) { ScrollBy(-(e.Delta.Y + e.Delta.X) * 60); e.Handled = true; } }, RoutingStrategies.Tunnel);
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => EndDrag();
    }

    private static Button IconButton(string icon, string tip)
    {
        var b = new Button
        {
            Content = Icons.Create(icon, 13, Palette.Text), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false,
            Padding = new Thickness(8, 6), Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center, Classes = { "tool" },
        };
        ToolTip.SetTip(b, tip);
        return b;
    }

    // ---- 描画

    public void Render(IReadOnlyList<RepoTab> tabs, RepoTab? active)
    {
        bool reveal = active != _active;
        _active = active;
        _pinned.Children.Clear();
        _tabs.Children.Clear();
        _parts = new List<Part>();
        for (int i = 0; i < tabs.Count; i++)
        {
            var t = tabs[i];
            bool start = t.Group != null && (i == 0 || tabs[i - 1].Group != t.Group);
            var chip = start ? Chip(t.Group!, tabs.Count(x => x.Group == t.Group), t.IsPinned) : null;
            var body = Body(t, t == active);
            var cell = new StackPanel { Orientation = Orientation.Horizontal, Height = BarHeight - 1 };
            if (chip != null) cell.Children.Add(chip);
            cell.Children.Add(body);
            (t.IsPinned ? _pinned : _tabs).Children.Add(cell);
            _parts.Add(new Part(t, cell, chip, body));
        }
        // 並べ終わってから、選んだタブが見えるようにする
        if (reveal && active != null) Dispatcher.UIThread.Post(() => _parts.FirstOrDefault(p => p.Tab == _active)?.Body.BringIntoView(), DispatcherPriority.Loaded);
    }

    private Control Body(RepoTab t, bool active)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (t.IsPinned) row.Children.Add(new Border { Margin = new Thickness(0, 0, 6, 0), Child = Icons.Create("pin", 11, Palette.TextDim) });
        row.Children.Add(new TextBlock
        {
            Text = t.Name, MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            Foreground = active ? Palette.Text : Palette.TextDim, FontSize = 12.5,
        });
        if (t.Dirty) row.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Background = Palette.StModified, Margin = new Thickness(7, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        // ピン留めしたタブには閉じるボタンを出さない (うっかり閉じないように。右クリックなどでは閉じられる)
        if (!t.IsPinned)
        {
            var close = new Button
            {
                Content = Icons.Create("close", 9, Palette.TextDim), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(5),
                Margin = new Thickness(6, 0, -6, 0), Focusable = false, VerticalAlignment = VerticalAlignment.Center, Classes = { "tabclose" },
            };
            ToolTip.SetTip(close, L("タブを閉じる"));
            close.Click += (_, _) => CloseRequested?.Invoke(t);
            row.Children.Add(close);
        }
        var line = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, Background = t.Group != null ? Palette.Of(TabGroup.HexOf(t.Group.Color)) : Brushes.Transparent, IsHitTestVisible = false };
        var body = new Border
        {
            Background = t.IsSelected ? Palette.Select : active ? Palette.Bg0 : Brushes.Transparent,
            BorderBrush = active ? Palette.Accent : Brushes.Transparent, BorderThickness = new Thickness(0, 2, 0, 0),
            IsVisible = t.Group?.Collapsed != true, Classes = { "tab" }, Tag = t,
            Child = new Panel { Children = { new Border { Padding = new Thickness(13, 0), Child = row }, line } },
        };
        ToolTip.SetTip(body, t.ToolTip);
        body.PointerPressed += (_, e) =>
        {
            var p = e.GetCurrentPoint(this).Properties;
            if (p.IsMiddleButtonPressed) { e.Handled = true; CloseRequested?.Invoke(t); return; }
            if (!p.IsLeftButtonPressed) return;
            e.Handled = true;
            TabPressed?.Invoke(t, e.KeyModifiers);   // ここで描き直すので、マウスはタブではなくタブバーで受け取る
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) == 0) StartDrag(e, t, null);
        };
        RepoView.LazyMenu(body, () => MenuFor?.Invoke(t));
        return body;
    }

    private Control Chip(TabGroup g, int count, bool pinned)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (pinned) row.Children.Add(new Border { Margin = new Thickness(0, 0, g.Name.Length > 0 ? 5 : 0, 0), Child = Icons.Create("pin", 10, Brushes.White) });
        if (g.Name.Length > 0) row.Children.Add(new TextBlock { Text = g.Name, Foreground = Brushes.White, FontSize = 11.5, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis });
        var chip = new Border
        {
            Background = Palette.Of(TabGroup.HexOf(g.Color)), CornerRadius = new CornerRadius(8), MinWidth = 16, Height = 18,
            Padding = new Thickness(g.Name.Length > 0 ? 8 : 3, 0), Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center, Child = row, Tag = g,
        };
        ToolTip.SetTip(chip, L($"{TabGroup.LabelOf(g.Name)} ({count} タブ)\nクリックで{(g.Collapsed ? L("開く") : L("折りたたむ"))} ・ 右クリックで名前・色の変更"));
        chip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            StartDrag(e, null, g);
        };
        chip.ContextRequested += (_, e) => { e.Handled = true; GroupEditRequested?.Invoke(g, chip); };
        return chip;
    }

    internal Control? ChipOf(TabGroup g) => _parts.FirstOrDefault(p => p.Chip != null && p.Tab.Group == g)?.Chip;
    internal Control? BodyOf(RepoTab t) => _parts.FirstOrDefault(p => p.Tab == t)?.Body;

    // ---- 収まらないときのスクロール

    private bool Overflowing => _left.IsVisible;

    private void Fit()
    {
        double room = Bounds.Width - _end.Bounds.Width - _pinned.Bounds.Width - 36;
        bool over = _tabs.Bounds.Width > room + 0.5;
        _left.IsVisible = _right.IsVisible = over;
        _scroll.MaxWidth = Math.Max(80, over ? room - 72 : room);
        UpdateArrows();
    }

    private void UpdateArrows()
    {
        _left.IsEnabled = _scroll.Offset.X > 0.5;
        _right.IsEnabled = _scroll.Offset.X < _scroll.Extent.Width - _scroll.Viewport.Width - 0.5;
    }

    private void ScrollBy(double dx) =>
        _scroll.Offset = new Vector(Math.Clamp(_scroll.Offset.X + dx, 0, Math.Max(0, _scroll.Extent.Width - _scroll.Viewport.Width)), 0);

    // ---- ドラッグで並べ替え

    private RepoTab? _dragTab;
    private TabGroup? _dragGroup;
    private List<RepoTab>? _dragged;
    private bool _dragPinned;
    private double _dragStart, _dragX;
    private DispatcherTimer? _dragScroll;
    internal bool IsDragging => _dragged != null;

    private void StartDrag(PointerPressedEventArgs e, RepoTab? tab, TabGroup? group)
    {
        EndDrag();
        (_dragTab, _dragGroup) = (tab, group);
        _dragStart = e.GetPosition(this).X;
        e.Pointer.Capture(this);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTab == null && _dragGroup == null) return;
        _dragX = e.GetPosition(this).X;
        if (_dragged == null)
        {
            if (Math.Abs(_dragX - _dragStart) < 6) return;
            _dragged = _dragGroup != null ? _parts.Where(p => p.Tab.Group == _dragGroup).Select(p => p.Tab).ToList() : DragTargets?.Invoke(_dragTab!) ?? new() { _dragTab! };
            // つかんだタブの側で動かす (ピン留めしたタブはその中だけ、ほかのタブはその右だけ)
            _dragPinned = _dragGroup != null ? _dragged[0].IsPinned : _dragTab!.IsPinned;
        }
        ShowMarker();
        // 端に寄せている間は、自動でスクロールする
        _dragScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Normal, (_, _) =>
        {
            if (_dragged == null) { _dragScroll!.Stop(); return; }
            if (!Overflowing || _dragPinned) return;
            var (l, r) = Viewport;
            double step = _dragX < l + 48 ? _dragX - (l + 48) : _dragX > r - 48 ? _dragX - (r - 48) : 0;
            if (step == 0) return;
            ScrollBy(Math.Clamp(step, -48, 48) / 3);
            ShowMarker();
        });
        _dragScroll.Start();
    }

    private void ShowMarker()
    {
        var (_, group, x) = FindDrop(ClampToSide(_dragX));
        _marker.Background = group == null ? Palette.Accent : Palette.Of(TabGroup.HexOf(group.Color));
        _marker.Margin = new Thickness(Math.Max(0, x - 1.5), 4, 0, 4);
        _marker.IsVisible = true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        var (dragged, group, pinned) = (_dragged, _dragGroup, _dragPinned);
        var pos = e.GetPosition(this);
        EndDrag();
        e.Pointer.Capture(null);
        if (dragged == null)
        {
            if (group != null && e.InitialPressMouseButton == MouseButton.Left) GroupClicked?.Invoke(group);
            return;
        }
        // タブバーから大きく外れたところで離したら、やめる
        if (pos.Y < -BarHeight || pos.Y > 2 * BarHeight || dragged.Any(t => _parts.All(p => p.Tab != t))) return;
        var (index, target, _) = FindDrop(ClampToSide(pos.X), group);
        Dropped?.Invoke(dragged, group, index, target, pinned);
    }

    /// <summary>ドラッグをやめる (Esc でも)。</summary>
    internal void EndDrag()
    {
        _dragTab = null;
        _dragGroup = null;
        _dragged = null;
        _dragScroll?.Stop();
        _marker.IsVisible = false;
    }

    private (double Left, double Right) Extent(Control c)
    {
        double left = c.TranslatePoint(default, this)?.X ?? 0;
        return (left, left + c.Bounds.Width);
    }

    private (double Left, double Right) Viewport => Extent(_scroll);

    /// <summary>落とす位置を、動かしているタブの側の、見えている範囲に収める。</summary>
    private double ClampToSide(double x)
    {
        var (l, r) = Extent(_dragPinned ? _pinned : _scroll);
        return Math.Clamp(x, l + 1, Math.Max(l + 1, r - 1));
    }

    /// <summary>x に落としたときの位置: 並びの境界・入れるグループ・目印の位置。グループを動かしているときは、ほかのグループの中には入れない。</summary>
    private (int Index, TabGroup? Group, double X) FindDrop(double x, TabGroup? movingGroup = null)
    {
        movingGroup ??= _dragGroup;
        for (int i = 0; i < _parts.Count; i++)
        {
            var part = _parts[i];
            var group = part.Tab.Group;
            var (left, right) = Extent(part.Cell);
            int last = group == null ? i : _parts.FindLastIndex(p => p.Tab.Group == group);
            if (group != null && movingGroup != null)
            {
                right = Extent(_parts[last].Cell).Right;
                if (x < right) return x < (left + right) / 2 ? (i, null, left) : (last + 1, null, right);
                i = last;
                continue;
            }
            if (x >= right || right <= left) continue;
            if (group == null) return x < (left + right) / 2 ? (i, null, left) : (i + 1, null, right);
            if (part.Chip != null)
            {
                var chipRight = Extent(part.Chip).Right;
                if (x < left + (chipRight - left) / 3) return (i, null, left);
                if (group.Collapsed) return x > left + (right - left) * 0.75 ? (last + 1, null, right) : (last + 1, group, right);
                if (x < chipRight) return (i, group, chipRight);
                left = chipRight;
            }
            if (i == last && x > right - (right - left) * 0.2) return (i + 1, null, right);
            return x < (left + right) / 2 ? (i, group, left) : (i + 1, group, right);
        }
        // 動かしている側の最後
        int pinned = _parts.Count(p => p.Tab.IsPinned);
        return (_dragPinned ? pinned : _parts.Count, null, Extent(_dragPinned ? _pinned : _scroll).Right);
    }
}
