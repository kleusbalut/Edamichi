using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.Git;
using Edamichi.Views;

namespace Edamichi.Linux.Views;

/// <summary>
/// 差分の表示 (統合 / 左右)。見出しにファイル名・フォルダ・増減の行数、本文は行番号 (旧 / 新) と +/- の行。
/// 解析は Edamichi.Core の DiffParser。ローカル変更では、ハンク・選んだ行ごとにステージ / 解除 / 破棄できる。
/// </summary>
public sealed class DiffPanel : DockPanel
{
    private readonly TextBlock _fileName = Palette.Label("", 13, Palette.Text, FontWeight.SemiBold);
    private readonly TextBlock _dir = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBlock _stats = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBlock _placeholder = new()
    {
        Foreground = Palette.TextDim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly ListBox _lines = new() { SelectionMode = SelectionMode.Multiple };
    private readonly StackPanel _lineActions = new() { Orientation = Orientation.Horizontal, IsVisible = false, Margin = new Thickness(0, 0, 12, 0) };

    private readonly ToggleButton _unifiedBtn, _sideBtn;
    private readonly Button _external;
    private Func<Task>? _openExternal;
    private bool _side = Program.AppSettings.DiffSideBySide;
    private double _sideWidth = 400;

    /// <summary>統合 / 左右 を切り替えた (もう一方の差分と、ほかのタブにも反映する)。</summary>
    public event Action<bool>? ViewModeChanged;

    private FileDiff? _diff;
    private DiffMode _mode;
    private bool _hunkOps, _lineOps;
    private (string Path, bool Staged, byte[] Bytes)? _shown;

    /// <summary>ハンクのボタンを押した (差分・ハンクの番号・操作)。</summary>
    public event Action<FileDiff, int, HunkAction>? HunkRequested;
    /// <summary>選んだ行のボタンを押した。</summary>
    public event Action<FileDiff, IReadOnlyList<DiffLine>, HunkAction>? LinesRequested;

    public DiffPanel()
    {
        Background = Palette.Bg0;
        _dir.Margin = new Thickness(8, 1, 0, 0);
        _stats.FontFamily = Palette.MonoFont;
        var header = new DockPanel { Height = 36 };
        _unifiedBtn = IntegrateDialog.SegButton(L("統合"), L("変更前と変更後を 1 列に並べます"));
        _sideBtn = IntegrateDialog.SegButton(L("左右"), L("変更前を左、変更後を右に並べます"));
        foreach (var b in new[] { _unifiedBtn, _sideBtn }) { b.Padding = new Thickness(9, 1); ((TextBlock)b.Content!).FontSize = 11; }
        _unifiedBtn.Click += (_, _) => { SetSideBySide(false); ViewModeChanged?.Invoke(false); };
        _sideBtn.Click += (_, _) => { SetSideBySide(true); ViewModeChanged?.Invoke(true); };
        var seg = new Border
        {
            CornerRadius = new CornerRadius(4), BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), Background = Palette.Bg0, Padding = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _unifiedBtn, _sideBtn } },
        };
        DockPanel.SetDock(seg, Dock.Right);
        header.Children.Add(seg);
        _external = Palette.SmallButton("", async () => { if (_openExternal != null) await _openExternal(); });
        _external.IsVisible = false;
        _external.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(_external, Dock.Right);
        header.Children.Add(_external);
        DockPanel.SetDock(_stats, Dock.Right);
        header.Children.Add(_stats);
        DockPanel.SetDock(_lineActions, Dock.Right);
        header.Children.Add(_lineActions);
        header.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _fileName, _dir } });
        var headerBorder = new Border
        {
            Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 0), Child = header,
        };
        DockPanel.SetDock(headerBorder, Dock.Top);
        Children.Add(headerBorder);

        _lines.ItemTemplate = new FuncDataTemplate<object>((o, _) => o switch { DiffLine l => Row(l), SideRow r => SideBySideRow(r), _ => new Panel() }, supportsRecycling: false);
        _lines.SelectionChanged += (_, _) => _lineActions.IsVisible = _lineOps && SelectedChanges().Count > 0;
        _lines.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.C || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
            e.Handled = true;
            var text = string.Join(Environment.NewLine, Selected().Select(l => l.Text));
            if (text.Length > 0 && TopLevel.GetTopLevel(this)?.Clipboard is { } cb) await cb.SetTextAsync(text);
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_lines, ScrollBarVisibility.Auto);
        var body = new Grid();
        body.Children.Add(_lines);
        body.Children.Add(_placeholder);
        Children.Add(body);
        // 左右表示は、幅の半分ずつに並べる
        body.SizeChanged += (_, e) =>
        {
            var width = Math.Max(300, e.NewSize.Width / 2 - 10);
            if (Math.Abs(width - _sideWidth) < 2) return;
            _sideWidth = width;
            if (_side) SetLines();
        };
        SetSideBySide(_side);
        Clear();
    }

    /// <summary>何も選んでいないとき。</summary>
    public void Clear(string? message = null)
    {
        _shown = null;
        _diff = null;
        _lineActions.IsVisible = false;
        _lines.ItemsSource = null;
        _fileName.Text = "";
        _dir.Text = "";
        _stats.Text = "";
        _placeholder.Text = message ?? L("ファイルを選択すると差分が表示されます");
        _placeholder.IsVisible = true;
    }

    private List<DiffLine> Selected() =>
        _diff == null || _lines.SelectedItems == null ? new()
        : _lines.SelectedItems.OfType<object>().SelectMany(o => o switch { DiffLine l => new[] { l }, SideRow r => r.Lines.ToArray(), _ => Array.Empty<DiffLine>() })
            .Distinct().OrderBy(_diff.Lines.IndexOf).ToList();

    /// <summary>統合 / 左右 を切り替える。</summary>
    public void SetSideBySide(bool side)
    {
        (_unifiedBtn.IsChecked, _sideBtn.IsChecked) = (!side, side);
        if (_side == side) return;
        _side = side;
        SetLines();
    }

    private void SetLines()
    {
        // 左右表示は幅に収める (長い行は切れる。全体は統合表示か、行をコピーして見られる)
        ScrollViewer.SetHorizontalScrollBarVisibility(_lines, _side ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        _lines.ItemsSource = _diff is not { Lines.Count: > 0 } d ? null : _side ? SideRow.Build(d.Lines) : d.Lines;
    }

    /// <summary>外部のエディタで差分を開くボタン (name が null なら出さない)。</summary>
    public void SetExternal(string? name, Func<Task>? open)
    {
        _openExternal = open;
        _external.IsVisible = name != null && open != null;
        if (name != null) ((TextBlock)_external.Content!).Text = L($"{name} で差分");
    }

    // ---- 行へのコメント (プルリクエストのレビュー)

    /// <summary>行の右クリックに出す項目 (右クリックした行, 選んでいる行)。</summary>
    public Func<DiffLine, IReadOnlyList<DiffLine>, IEnumerable<Control>>? LineMenu { get; set; }
    /// <summary>コメントの本文のリンクを押した。</summary>
    public Action<string>? LinkOpened { get; set; }
    /// <summary>表示中の差分の行 (行のコメント Notes を付けたら RefreshNotes を呼ぶ)。</summary>
    public IReadOnlyList<DiffLine> CurrentLines => _diff?.Lines ?? new List<DiffLine>();

    /// <summary>行のコメントが変わったので、行を作り直す (スクロールの位置は保つ)。</summary>
    public void RefreshNotes()
    {
        var offset = _lines.Scroll?.Offset;
        _lines.ItemsSource = null;
        SetLines();
        if (offset is { } o) Dispatcher.UIThread.Post(() => { if (_lines.Scroll is { } sc) sc.Offset = o; }, DispatcherPriority.Loaded);
    }

    /// <summary>その行を選んで見せる。</summary>
    public void ScrollTo(DiffLine line)
    {
        if (_lines.Items.FirstOrDefault(o => o == line || o is SideRow r && r.Lines.Contains(line)) is not { } item) return;
        _lines.SelectedItems?.Clear();
        _lines.SelectedItem = item;
        Dispatcher.UIThread.Post(() => _lines.ScrollIntoView(item), DispatcherPriority.Background);
    }

    /// <summary>行に右クリックのメニューを付け、コメントがあれば行の下に出す。</summary>
    private Control WithNotes(Control row, params DiffLine?[] lines)
    {
        if (LineMenu == null) return row;
        var notes = lines.OfType<DiffLine>().SelectMany(l => l.Notes ?? new()).ToList();
        if (notes.Count == 0) return row;
        var panel = new StackPanel { Children = { row } };
        foreach (var n in notes) panel.Children.Add(NoteView(n));
        return panel;
    }

    private void AddLineMenu(Control target, DiffLine? line)
    {
        if (LineMenu == null || line == null) return;
        RepoView.LazyMenu(target, () => LineMenu(line, Selected()).ToArray() is { Length: > 0 } items ? RepoView.Menu(items) : null);
    }

    private Border NoteView(DiffNote n)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Palette.Label(n.Author, 12, Palette.Text, FontWeight.SemiBold) } };
        if (n.IsPending) head.Children.Add(new Border { Background = Palette.BadgeTag, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Child = Palette.Label(n.Header, 10.5, Brushes.White) });
        else head.Children.Add(Palette.Label(n.Header, 11.5, Palette.TextDim));
        return new Border
        {
            BorderBrush = n.IsPending ? Palette.BadgeTag : Palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Background = Palette.Bg1, Padding = new Thickness(12, 7, 12, 9),
            Margin = new Thickness(n.IsReply ? 124 : 100, 3, 16, 5), MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Spacing = 4, Children = { head, MarkdownText.Create(n.Body, null, url => LinkOpened?.Invoke(url)) } },
        };
    }

    /// <summary>前 (-1) / 次 (+1) のハンクへ移る。</summary>
    public void JumpHunk(int direction)
    {
        var items = _lines.Items.ToList();
        var hunks = Enumerable.Range(0, items.Count).Where(i => items[i] is DiffLine { Kind: DiffLineKind.Hunk } or SideRow { IsHunk: true }).ToList();
        if (hunks.Count == 0) return;
        int now = _lines.SelectedIndex;
        int to = direction > 0 ? hunks.FirstOrDefault(i => i > now, hunks[^1]) : hunks.LastOrDefault(i => i < now, hunks[0]);
        _lines.SelectedItems?.Clear();
        _lines.SelectedIndex = to;
        _lines.ScrollIntoView(items.Count - 1);   // 見出しが上のほうに来るように、いったん下まで送る
        _lines.ScrollIntoView(to);
    }

    private List<DiffLine> SelectedChanges() => Selected().Where(l => l.IsChange).ToList();

    public void Show(FileItem file, byte[] diffBytes, DiffMode mode = DiffMode.ReadOnly)
    {
        // 読み直しても同じ内容なら、選んだ行とスクロールの位置を保つ
        if (_shown is { } s && s.Path == file.Path && s.Staged == file.Staged && _mode == mode && s.Bytes.AsSpan().SequenceEqual(diffBytes)) return;
        var keep = _shown is { } p && p.Path == file.Path && p.Staged == file.Staged ? _lines.Scroll?.Offset : null;
        _shown = (file.Path, file.Staged, diffBytes);
        _mode = mode;
        var diff = _diff = DiffParser.Parse(diffBytes).FirstOrDefault();
        // 新規 (未追跡) ファイルはハンク・行単位の操作をしない (ファイル単位で扱う)
        _hunkOps = diff != null && !diff.IsBinary && !file.Untracked && mode != DiffMode.ReadOnly;
        _lineOps = _hunkOps && diff!.SupportsLineOps;
        _lineActions.IsVisible = false;
        _lineActions.Children.Clear();
        void LineButton(string text, HunkAction action, string tip) => _lineActions.Children.Add(Palette.SmallButton(Terms.T(text), () =>
        {
            if (_diff != null && SelectedChanges() is { Count: > 0 } lines) LinesRequested?.Invoke(_diff, lines, action);
        }, Terms.T(tip)));
        if (mode == DiffMode.Unstaged)
        {
            LineButton(L("選択行をステージ"), HunkAction.Stage, L("選択した行だけをステージします (Shift / Ctrl + クリックで複数選択)"));
            LineButton(L("選択行を破棄"), HunkAction.Discard, L("選択した行の変更を作業ツリーから取り消します (元に戻せません)"));
        }
        else if (mode == DiffMode.Staged) LineButton(L("選択行を戻す"), HunkAction.Unstage, L("選択した行だけをステージから外します"));
        _fileName.Text = file.FileName;
        _dir.Text = file.OrigPath != null ? $"{file.OrigPath} → {file.Path}" : file.Directory;
        if (diff == null || diff.Lines.Count == 0)
        {
            _lines.ItemsSource = null;
            _stats.Text = diff?.IsBinary == true ? L("バイナリ") : "";
            _placeholder.Text = diff?.IsBinary == true ? L("バイナリ") : diffBytes.Length == 0 ? L("差分はありません") : L("差分を解析できませんでした");
            _placeholder.IsVisible = true;
            return;
        }
        int add = diff.Lines.Count(l => l.Kind == DiffLineKind.Add), del = diff.Lines.Count(l => l.Kind == DiffLineKind.Delete);
        _stats.Text = diff.IsBinary ? L("バイナリ") : $"+{add}  −{del}";
        _placeholder.IsVisible = false;
        SetLines();
        Dispatcher.UIThread.Post(() => { if (_lines.Scroll is { } sc) sc.Offset = keep ?? default; }, DispatcherPriority.Loaded);
    }

    /// <summary>ハンクの見出し: 操作のボタンと @@ の行。</summary>
    private Border HunkRow(DiffLine l)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        void Add(string text, HunkAction action) => row.Children.Add(Palette.SmallButton(Terms.T(text), () => { if (_diff != null) HunkRequested?.Invoke(_diff, l.HunkIndex, action); }));
        if (_hunkOps && _mode == DiffMode.Unstaged)
        {
            Add(L("ハンクをステージ"), HunkAction.Stage);
            Add(L("ハンクを破棄"), HunkAction.Discard);
        }
        else if (_hunkOps && _mode == DiffMode.Staged) Add(L("ハンクを戻す"), HunkAction.Unstage);
        row.Children.Add(new TextBlock { Text = l.Text, FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = Palette.DiffHunkFg, VerticalAlignment = VerticalAlignment.Center });
        return new Border { Background = Palette.DiffHunkBg, Padding = new Thickness(10, 3), Margin = new Thickness(0, 4, 0, 0), Child = row };
    }

    /// <summary>左右表示の 1 行: 左に変更前、右に変更後。</summary>
    private Control SideBySideRow(SideRow r)
    {
        if (r.Hunk != null) return HunkRow(r.Hunk);
        if (r.Info != null) return Row(new DiffLine { Kind = DiffLineKind.Info, Text = r.Info });
        Control Half(DiffLine? l, string no)
        {
            var (bg, noBg) = l?.Kind switch
            {
                DiffLineKind.Add => (Palette.DiffAddBg, Palette.DiffAddNo),
                DiffLineKind.Delete => (Palette.DiffDelBg, Palette.DiffDelNo),
                null => (Palette.Bg1, Palette.Bg1),   // 反対側だけの行
                _ => (null, (IBrush?)null),
            };
            var number = new Border { Background = noBg, Child = No(no) };
            DockPanel.SetDock(number, Dock.Left);
            var half = new DockPanel
            {
                Background = bg ?? Brushes.Transparent, Width = _sideWidth, MinHeight = 21, ClipToBounds = true,
                Children =
                {
                    number,
                    new TextBlock { Text = l?.Text ?? "", FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0), TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
            AddLineMenu(half, l);
            return half;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { Half(r.Left, r.LeftNo), new Border { Width = 1, Background = Palette.BorderBrush }, Half(r.Right, r.RightNo) } };
        var line = new Panel { Children = { row, new Border { Classes = { "linesel" }, Background = Palette.LineSelect, IsHitTestVisible = false } } };
        return WithNotes(line, r.Left, r.Left == r.Right ? null : r.Right);
    }

    private static TextBlock No(string s) => new()
    {
        Text = s, FontFamily = Palette.MonoFont, FontSize = 12, Foreground = Palette.TextDim, Width = 44, Padding = new Thickness(0, 0, 8, 0),
        TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>1 行: 旧の行番号・新の行番号・+/-・本文。ハンクの見出しは青い帯。</summary>
    private Control Row(DiffLine l)
    {
        if (l.Kind == DiffLineKind.Hunk) return HunkRow(l);
        if (l.Kind == DiffLineKind.Info)
            return new Border
            {
                Background = Palette.DiffHunkBg, Padding = new Thickness(10, 3),
                Child = new TextBlock { Text = l.Text, FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = Palette.TextDim },
            };
        IBrush? bg = l.Kind switch { DiffLineKind.Add => Palette.DiffAddBg, DiffLineKind.Delete => Palette.DiffDelBg, _ => null };
        IBrush? noBg = l.Kind switch { DiffLineKind.Add => Palette.DiffAddNo, DiffLineKind.Delete => Palette.DiffDelNo, _ => null };
        IBrush prefixFg = l.Kind switch { DiffLineKind.Add => Palette.DiffAddFg, DiffLineKind.Delete => Palette.DiffDelFg, _ => Palette.TextDim };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Background = bg, MinHeight = 21 };
        row.Children.Add(new Border { Background = noBg, Child = No(l.OldNoText) });
        row.Children.Add(new Border { Background = noBg, Child = No(l.NewNoText) });
        row.Children.Add(new TextBlock { Text = l.Prefix, FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = prefixFg, Width = 18, Padding = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = l.Text.Replace("\t", "    "), FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 0, 16, 0) });
        var line = new Panel { Background = Brushes.Transparent, Children = { row, new Border { Classes = { "linesel" }, Background = Palette.LineSelect, IsHitTestVisible = false } } };
        AddLineMenu(line, l);
        return WithNotes(line, l);
    }
}
