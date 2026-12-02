using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Edamichi.Git;

namespace Edamichi.Views;

public enum DiffMode { ReadOnly, Unstaged, Staged }
public enum HunkAction { Stage, Unstage, Discard }

/// <summary>左右表示の 1 行。左 = 変更前、右 = 変更後。ハンク見出しと注記は全幅。</summary>
public sealed class SideRow
{
    public DiffLine? Left { get; init; }
    public DiffLine? Right { get; init; }
    public DiffLine? Hunk { get; init; }
    public string? Info { get; init; }

    public bool IsHunk => Hunk != null;
    public bool IsInfo => Info != null;
    public string HunkText => Hunk?.Text ?? "";
    public string FullText => Info ?? "";
    public string LeftNo => Left?.OldNoText ?? "";
    public string LeftText => Left?.Text ?? "";
    public string RightNo => Right?.NewNoText ?? "";
    public string RightText => Right?.Text ?? "";
    public string LeftKind => Left?.Kind.ToString() ?? "";
    public string RightKind => Right?.Kind.ToString() ?? "";
    public bool LeftEmpty => !IsHunk && !IsInfo && Left == null;
    public bool RightEmpty => !IsHunk && !IsInfo && Right == null;
    /// <summary>注記の行 (ファイル末尾に改行なし など) が属するハンク。</summary>
    public int InfoHunkIndex { get; init; } = -1;
    public int HunkIndex => (Hunk ?? Left ?? Right)?.HunkIndex ?? InfoHunkIndex;
    public HunkEdge Edge { get; set; }
    public List<DiffNote> Notes => Lines.Where(l => l.Notes != null).SelectMany(l => l.Notes!).ToList();
    public bool HasNotes => Lines.Any(l => l.HasNotes);

    public IEnumerable<DiffLine> Lines
    {
        get
        {
            if (Left != null) yield return Left;
            if (Right != null && Right != Left) yield return Right;
        }
    }

    /// <summary>統合表示の行列から、削除と追加を横に並べた行列を作る。</summary>
    public static List<SideRow> Build(IReadOnlyList<DiffLine> lines)
    {
        var rows = new List<SideRow>(lines.Count);
        int i = 0;
        while (i < lines.Count)
        {
            var l = lines[i];
            switch (l.Kind)
            {
                case DiffLineKind.Hunk:
                    rows.Add(new SideRow { Hunk = l });
                    i++;
                    break;
                case DiffLineKind.Info:
                    rows.Add(new SideRow { Info = l.Text, InfoHunkIndex = l.HunkIndex });
                    i++;
                    break;
                case DiffLineKind.Context:
                    rows.Add(new SideRow { Left = l, Right = l });
                    i++;
                    break;
                default:
                    var dels = new List<DiffLine>();
                    var adds = new List<DiffLine>();
                    while (i < lines.Count && lines[i].Kind == DiffLineKind.Delete) dels.Add(lines[i++]);
                    while (i < lines.Count && lines[i].Kind == DiffLineKind.Add) adds.Add(lines[i++]);
                    for (int k = 0; k < Math.Max(dels.Count, adds.Count); k++)
                        rows.Add(new SideRow { Left = k < dels.Count ? dels[k] : null, Right = k < adds.Count ? adds[k] : null });
                    break;
            }
        }
        return rows;
    }
}

public partial class DiffView : UserControl
{
    private const int MaxLines = 30000;
    private FileDiff? _diff;
    private List<DiffLine> _lines = new();
    private DiffMode _mode;
    private bool _sideBySide;
    private bool _lineOps;
    private bool _settingMode;
    /// <summary>プレビューするファイル (リポジトリのルートからのパス) と、その時点のファイルを読む関数。null ならプレビューしない。</summary>
    private string? _previewPath;
    private Func<string, Task<byte[]?>>? _previewLoad;
    /// <summary>プレビューできるファイルではプレビューを表示する (切り替えたものを、アプリを閉じるまで覚える)。</summary>
    private static bool s_preferPreview;
    private int _previewReq;
    /// <summary>テスト用: 最初からプレビューを選んでおく。</summary>
    public static bool PreferPreview { get => s_preferPreview; set => s_preferPreview = value; }

    public DiffView()
    {
        InitializeComponent();
        CopyMenu.AttachText(Placeholder);   // 「差分を表示できません」などのメッセージをコピーできるように
        // 行のコメントは表示幅に収めて折り返す (差分は横スクロールできるので、幅を明示しないと折り返さない)
        Lines.SizeChanged += (_, _) => UpdateNoteWidth();
        InitTextSelection();
    }

    private void UpdateNoteWidth() => NoteMaxWidth = Math.Clamp(Lines.ActualWidth - (_sideBySide ? 90 : 150), 240, 820);

    public static readonly DependencyProperty NoteMaxWidthProperty =
        DependencyProperty.Register(nameof(NoteMaxWidth), typeof(double), typeof(DiffView), new PropertyMetadata(760.0));

    public double NoteMaxWidth
    {
        get => (double)GetValue(NoteMaxWidthProperty);
        set => SetValue(NoteMaxWidthProperty, value);
    }

    /// <summary>ハンク単位の操作が押された。</summary>
    public event Action<FileDiff, int, HunkAction>? HunkRequested;
    /// <summary>選択行の操作が押された。</summary>
    public event Action<FileDiff, IReadOnlyList<DiffLine>, HunkAction>? LinesRequested;
    /// <summary>統合 / 左右 が切り替えられた (true = 左右)。</summary>
    public event Action<bool>? ViewModeChanged;

    /// <summary>行の右クリックメニューの先頭に追加する項目 (右クリックした行, 選択中の行)。</summary>
    public Func<DiffLine, IReadOnlyList<DiffLine>, IEnumerable<Control>>? ExtraLineMenu { get; set; }

    /// <summary>表示中の差分の行 (ハンク見出しを含む)。</summary>
    public IReadOnlyList<DiffLine> CurrentLines => _lines;

    /// <summary>行のコメント (DiffLine.Notes) を変えたあとに表示を更新する (スクロール位置は保つ)。</summary>
    public void RefreshNotes() => Lines.Items.Refresh();

    public static readonly DependencyProperty StageVisibilityProperty =
        DependencyProperty.Register(nameof(StageVisibility), typeof(Visibility), typeof(DiffView), new PropertyMetadata(Visibility.Collapsed));
    public static readonly DependencyProperty UnstageVisibilityProperty =
        DependencyProperty.Register(nameof(UnstageVisibility), typeof(Visibility), typeof(DiffView), new PropertyMetadata(Visibility.Collapsed));

    public Visibility StageVisibility
    {
        get => (Visibility)GetValue(StageVisibilityProperty);
        set => SetValue(StageVisibilityProperty, value);
    }

    public Visibility UnstageVisibility
    {
        get => (Visibility)GetValue(UnstageVisibilityProperty);
        set => SetValue(UnstageVisibilityProperty, value);
    }

    /// <summary>表示方式を設定 (イベントは出さない)。</summary>
    public void SetSideBySide(bool sideBySide)
    {
        if (PreviewBtn.IsChecked == true) { _sideBySide = sideBySide; Render(); return; }   // プレビュー中は切り替えたままにする
        if (_sideBySide == sideBySide && (sideBySide ? SideBtn.IsChecked : UnifiedBtn.IsChecked) == true) return;
        _sideBySide = sideBySide;
        _settingMode = true;
        UnifiedBtn.IsChecked = !sideBySide;
        SideBtn.IsChecked = sideBySide;
        _settingMode = false;
        Render();
    }

    private void OnViewModeChecked(object sender, RoutedEventArgs e)
    {
        if (_settingMode || UnifiedBtn == null || SideBtn == null || PreviewBtn == null) return;
        if (sender == PreviewBtn)
        {
            s_preferPreview = true;
            _ = ShowPreviewAsync();
            return;
        }
        bool wasPreview = s_preferPreview && Preview.Visibility == Visibility.Visible;
        if (_previewPath != null) s_preferPreview = false;
        HidePreview();
        var side = SideBtn.IsChecked == true;
        bool changed = side != _sideBySide;
        _sideBySide = side;
        Render();
        if (changed || !wasPreview) ViewModeChanged?.Invoke(_sideBySide);
    }

    /// <summary>
    /// 次に表示するファイルのプレビューの元 (Show の前に呼ぶ)。path はリポジトリのルートからのパス、load はその時点のファイルを読む関数。
    /// Markdown・HTML・SVG・画像なら「プレビュー」を選べるようになり、画像は最初からプレビューを表示する。
    /// </summary>
    public void SetPreviewSource(string? path, Func<string, Task<byte[]?>>? load)
    {
        _previewPath = path != null && load != null && FilePreview.CanPreview(path) ? path : null;
        _previewLoad = _previewPath != null ? load : null;
    }

    private void ApplyPreviewMode()
    {
        PreviewBtn.Visibility = _previewPath != null ? Visibility.Visible : Visibility.Collapsed;
        bool preview = _previewPath != null && (s_preferPreview || FilePreview.KindOf(_previewPath) == FilePreview.Kind.Image);
        _settingMode = true;
        if (preview) PreviewBtn.IsChecked = true;
        else if (PreviewBtn.IsChecked == true) { UnifiedBtn.IsChecked = !_sideBySide; SideBtn.IsChecked = _sideBySide; }
        _settingMode = false;
        if (preview) _ = ShowPreviewAsync();
        else HidePreview();
    }

    private async Task ShowPreviewAsync()
    {
        if (_previewPath == null || _previewLoad == null) return;
        int req = ++_previewReq;
        var path = _previewPath;
        var load = _previewLoad;
        Preview.Visibility = Visibility.Visible;
        LineActions.Visibility = Visibility.Collapsed;
        var bytes = await load(path);
        if (req != _previewReq) return;
        if (bytes == null) { Preview.Visibility = Visibility.Collapsed; Placeholder.Text = L("ファイルを読み込めませんでした"); Placeholder.Visibility = Visibility.Visible; return; }
        await Preview.ShowAsync(path, bytes, load);
    }

    private void HidePreview()
    {
        _previewReq++;
        if (Preview.Visibility == Visibility.Collapsed) return;
        Preview.Visibility = Visibility.Collapsed;
        Preview.Clear();
    }

    /// <summary>ポップアップを開いている間はプレビュー (WebView2) を隠す。</summary>
    public void SetWebHidden(bool hidden) => Preview.SetWebHidden(hidden);

    private Func<Task>? _externalDiff;

    /// <summary>次に表示するファイルを外部のエディタで差分表示する処理 (Show の前に呼ぶ)。editorName か run が null ならボタンを隠す。</summary>
    public void SetExternalDiff(string? editorName, Func<Task>? run)
    {
        _externalDiff = editorName != null ? run : null;
        ExternalDiffBtn.Visibility = _externalDiff != null ? Visibility.Visible : Visibility.Collapsed;
        if (editorName != null) ExternalDiffBtn.Content = L($"{editorName} で Diff を表示");
        ExternalDiffBtn.ToolTip = editorName != null ? L($"このファイルの差分を {editorName} で開きます (設定 → ツール・その他 → 差分を表示するエディタ)") : null;
    }

    private async void OnExternalDiff(object sender, RoutedEventArgs e)
    {
        if (_externalDiff != null) await _externalDiff();
    }

    public void Clear(string? message = null)
    {
        SetExternalDiff(null, null);
        SetPreviewSource(null, null);
        ApplyPreviewMode();
        _diff = null;
        _lines = new();
        Lines.ItemsSource = null;
        ResetTextSelection();
        FileNameText.Text = "";
        DirText.Text = "";
        StatsText.Text = "";
        LineActions.Visibility = Visibility.Collapsed;
        Placeholder.Text = message ?? L("ファイルを選択すると差分が表示されます");
        Placeholder.Visibility = Visibility.Visible;
    }

    public void Show(FileItem file, byte[] diffBytes, DiffMode mode)
    {
        var files = DiffParser.Parse(diffBytes);
        _diff = files.FirstOrDefault();
        _mode = mode;

        FileNameText.Text = file.FileName;
        DirText.Text = file.OrigPath != null ? $"{file.OrigPath} → {file.Path}" : file.Directory;
        ApplyPreviewMode();

        // 新規 (未追跡) ファイルはハンク・行単位の操作をしない
        bool hunkOps = _diff != null && !_diff.IsBinary && !file.Untracked;
        _lineOps = hunkOps && mode != DiffMode.ReadOnly && _diff!.SupportsLineOps;
        StageVisibility = hunkOps && mode == DiffMode.Unstaged ? Visibility.Visible : Visibility.Collapsed;
        UnstageVisibility = hunkOps && mode == DiffMode.Staged ? Visibility.Visible : Visibility.Collapsed;
        StageLinesBtn.Visibility = mode == DiffMode.Unstaged ? Visibility.Visible : Visibility.Collapsed;
        DiscardLinesBtn.Visibility = mode == DiffMode.Unstaged ? Visibility.Visible : Visibility.Collapsed;
        UnstageLinesBtn.Visibility = mode == DiffMode.Staged ? Visibility.Visible : Visibility.Collapsed;
        LineActions.Visibility = Visibility.Collapsed;

        if (_diff == null || _diff.Lines.Count == 0)
        {
            _lines = new();
            Lines.ItemsSource = null;
            ResetTextSelection();
            StatsText.Text = "";
            Placeholder.Text = diffBytes.Length == 0 ? L("差分はありません") : L("差分を解析できませんでした");
            Placeholder.Visibility = Visibility.Visible;
            return;
        }

        int add = 0, del = 0;
        foreach (var l in _diff.Lines)
        {
            if (l.Kind == DiffLineKind.Add) add++;
            else if (l.Kind == DiffLineKind.Delete) del++;
        }
        StatsText.Text = _diff.IsBinary ? L("バイナリ") : $"+{add}  −{del}";

        _lines = _diff.Lines;
        if (_lines.Count > MaxLines)
        {
            _lines = _lines.Take(MaxLines).ToList();
            _lines.Add(new DiffLine { Kind = DiffLineKind.Info, Text = L($"… 差分が大きすぎるため先頭 {MaxLines:N0} 行のみ表示しています") });
        }
        Placeholder.Visibility = Visibility.Collapsed;
        Render();
    }

    /// <summary>ハンクの範囲を囲う枠の上端・中・下端を決める (同じ HunkIndex が続く範囲が 1 つのハンク)。</summary>
    public static void MarkHunkEdges<T>(IReadOnlyList<T> rows, Func<T, int> hunkOf, Action<T, HunkEdge> set)
    {
        for (int i = 0; i < rows.Count; i++)
        {
            var h = hunkOf(rows[i]);
            if (h < 0) { set(rows[i], HunkEdge.None); continue; }
            bool first = i == 0 || hunkOf(rows[i - 1]) != h;
            bool last = i == rows.Count - 1 || hunkOf(rows[i + 1]) != h;
            set(rows[i], first && last ? HunkEdge.Single : first ? HunkEdge.Top : last ? HunkEdge.Bottom : HunkEdge.Middle);
        }
    }

    private void Render()
    {
        if (_diff == null || _lines.Count == 0) return;
        UpdateNoteWidth();
        if (_sideBySide)
        {
            Lines.ItemTemplate = (DataTemplate)Resources["SideTemplate"];
            ScrollViewer.SetHorizontalScrollBarVisibility(Lines, ScrollBarVisibility.Disabled);
            var rows = SideRow.Build(_lines);
            MarkHunkEdges(rows, r => r.HunkIndex, (r, e) => r.Edge = e);
            Lines.ItemsSource = rows;
        }
        else
        {
            Lines.ItemTemplate = (DataTemplate)Resources["LineTemplate"];
            ScrollViewer.SetHorizontalScrollBarVisibility(Lines, ScrollBarVisibility.Auto);
            MarkHunkEdges(_lines, l => l.HunkIndex, (l, e) => l.Edge = e);
            Lines.ItemsSource = _lines;
        }
        ResetTextSelection();
        if (Lines.Items.Count > 0) Lines.ScrollIntoView(Lines.Items[0]);
        LineActions.Visibility = Visibility.Collapsed;
    }

    /// <summary>選択中の行 (統合表示なら DiffLine、左右表示なら行の左右両方)。</summary>
    private List<DiffLine> SelectedDiffLines()
    {
        var result = new List<DiffLine>();
        foreach (var item in Lines.SelectedItems)
        {
            if (item is DiffLine dl) result.Add(dl);
            else if (item is SideRow row) result.AddRange(row.Lines);
        }
        return result.Distinct().OrderBy(l => _lines.IndexOf(l)).ToList();
    }

    private void OnLinesSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        bool any = _lineOps && SelectedDiffLines().Any(l => l.IsChange);
        LineActions.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLineButton(object sender, RoutedEventArgs e)
    {
        if (_diff == null || sender is not Button b) return;
        var lines = SelectedDiffLines().Where(l => l.IsChange).ToList();
        if (lines.Count == 0) return;
        var action = (string)b.Tag switch
        {
            "stage" => HunkAction.Stage,
            "unstage" => HunkAction.Unstage,
            _ => HunkAction.Discard,
        };
        LinesRequested?.Invoke(_diff, lines, action);
    }

    private void OnHunkButton(object sender, RoutedEventArgs e)
    {
        if (_diff == null || sender is not Button b) return;
        int hunk = b.DataContext switch
        {
            DiffLine line => line.HunkIndex,
            SideRow row => row.HunkIndex,
            _ => -1,
        };
        if (hunk < 0) return;
        var action = (string)b.Tag switch
        {
            "stage" => HunkAction.Stage,
            "unstage" => HunkAction.Unstage,
            _ => HunkAction.Discard,
        };
        HunkRequested?.Invoke(_diff, hunk, action);
    }

    private void OnLinesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // ドラッグで選んだ文字列があればそれを、なければ選んだ行をコピーする
            if (!_textSel.Copy()) CopySelection();
            e.Handled = true;
        }
    }

    // ================================================================== 右クリックのコピー

    private void OnLinesContextMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = Lines.ContextMenu!;
        menu.Items.Clear();
        // ドラッグで選んだ文字列
        if (SelectedText is { } selText)
        {
            AddCopy(menu, L("選択した文字列をコピー"), () => new[] { selText });
            menu.Items.Add(new Separator());
        }
        var item = (e.OriginalSource as DependencyObject) is { } d ? ItemsControl.ContainerFromElement(Lines, d) as ListBoxItem : null;
        var line = item?.DataContext switch
        {
            DiffLine dl => dl,
            SideRow r => PickSide(r, item!),
            _ => null,
        };
        if (item == null || _diff == null || line == null)
        {
            if (menu.Items.Count > 0) menu.Items.RemoveAt(menu.Items.Count - 1);   // 末尾の区切り線
            if (menu.Items.Count == 0) e.Handled = true;
            return;
        }

        // 呼び出し側の追加メニュー (PR の行コメントなど)
        if (ExtraLineMenu?.Invoke(line, SelectedDiffLines()) is { } extra)
        {
            int before = menu.Items.Count;
            foreach (var mi in extra) menu.Items.Add(mi);
            if (menu.Items.Count > before) menu.Items.Add(new Separator());
        }

        int selected = SelectedDiffLines().Count;
        if (selected > 1)
        {
            AddCopy(menu, L($"選択した行をコピー ({selected} 行)"), () => SelectedDiffLines()
                .Where(l => l.Kind is DiffLineKind.Add or DiffLineKind.Delete or DiffLineKind.Context).Select(l => l.Text));
            menu.Items.Add(new Separator());
        }

        AddCopy(menu, L("この行をコピー"), () => new[] { line.Text });

        var block = ChangeBlock(line);
        var blockMenu = new MenuItem
        {
            Header = L("この変更ブロックをコピー"),
            IsEnabled = block.Count > 0,
            ToolTip = L("前後の変更されていない行で区切られた、連続した変更行 (+ / −) のまとまりです。") +
                      (block.Count == 0 ? L("\n(変更された行の上で右クリックすると使えます)") : L($"\n({block.Count} 行)")),
        };
        AddCopy(blockMenu, L("変更後の内容 (+ の行)"), () => block.Where(l => l.Kind == DiffLineKind.Add).Select(l => l.Text));
        AddCopy(blockMenu, L("変更前の内容 (− の行)"), () => block.Where(l => l.Kind == DiffLineKind.Delete).Select(l => l.Text));
        AddCopy(blockMenu, L("差分として (+ / − 付き)"), () => block.Select(l => l.Prefix + l.Text));
        menu.Items.Add(blockMenu);

        var hunk = line.HunkIndex >= 0 ? _lines.Where(l => l.HunkIndex == line.HunkIndex).ToList() : new List<DiffLine>();
        var hunkMenu = new MenuItem
        {
            Header = Terms.T(L("このハンクをコピー")),
            IsEnabled = hunk.Count > 0,
            ToolTip = Terms.Tip(L("ハンク"), L("@@ の見出しで区切られた単位で、前後の変更されていない行 (文脈) も含みます")),
        };
        var body = hunk.Where(l => l.Kind != DiffLineKind.Hunk).ToList();
        AddCopy(hunkMenu, L("変更後の内容"), () => body.Where(l => l.Kind is DiffLineKind.Context or DiffLineKind.Add).Select(l => l.Text));
        AddCopy(hunkMenu, L("変更前の内容"), () => body.Where(l => l.Kind is DiffLineKind.Context or DiffLineKind.Delete).Select(l => l.Text));
        AddCopy(hunkMenu, L("パッチとして (@@ 見出し付き)"), () => hunk.Select(l => l.Kind switch
        {
            DiffLineKind.Hunk => l.Text,
            DiffLineKind.Info => "\\ No newline at end of file",
            _ => l.Prefix + l.Text,
        }));
        menu.Items.Add(hunkMenu);
    }

    /// <summary>左右表示では、クリックした側 (左 = 変更前 / 右 = 変更後) の行を使う。</summary>
    private static DiffLine? PickSide(SideRow r, ListBoxItem item)
    {
        if (r.IsHunk) return r.Hunk;
        bool left = Mouse.GetPosition(item).X < item.ActualWidth / 2;
        return left ? r.Left ?? r.Right : r.Right ?? r.Left;
    }

    /// <summary>クリックした行を含む、連続した変更行 (同じハンク内)。変更行でなければ空。</summary>
    private List<DiffLine> ChangeBlock(DiffLine line)
    {
        var result = new List<DiffLine>();
        if (!line.IsChange) return result;
        int i = _lines.IndexOf(line);
        if (i < 0) return result;
        int s = i, t = i;
        while (s > 0 && _lines[s - 1].IsChange && _lines[s - 1].HunkIndex == line.HunkIndex) s--;
        while (t < _lines.Count - 1 && _lines[t + 1].IsChange && _lines[t + 1].HunkIndex == line.HunkIndex) t++;
        for (int k = s; k <= t; k++) result.Add(_lines[k]);
        return result;
    }

    private static void AddCopy(ItemsControl parent, string header, Func<IEnumerable<string>> lines)
    {
        var mi = new MenuItem { Header = Terms.T(header) };
        mi.Click += (_, _) =>
        {
            var text = string.Join(Environment.NewLine, lines());
            try { Clipboard.SetText(text.Length == 0 ? " " : text); } catch { }
        };
        parent.Items.Add(mi);
    }

    private void CopySelection()
    {
        var text = string.Join(Environment.NewLine, SelectedDiffLines()
            .Where(l => l.Kind is DiffLineKind.Add or DiffLineKind.Delete or DiffLineKind.Context)
            .Select(l => l.Text));
        if (text.Length > 0)
        {
            try { Clipboard.SetText(text); } catch { }
        }
    }

    /// <summary>指定した行を選んで見える位置にスクロールする。</summary>
    public void ScrollTo(DiffLine line)
    {
        object? item = _sideBySide ? Lines.Items.OfType<SideRow>().FirstOrDefault(r => r.Left == line || r.Right == line) : line;
        if (item == null) return;
        int i = Lines.Items.IndexOf(item);
        if (i < 0) return;
        Lines.SelectedItem = item;
        // 前後も見えるように、少し先までスクロールしてから戻す
        Lines.ScrollIntoView(Lines.Items[Math.Min(Lines.Items.Count - 1, i + 6)]);
        Lines.ScrollIntoView(Lines.Items[Math.Max(0, i - 3)]);
    }

    /// <summary>次 (+1) / 前 (-1) のハンク見出しへ移動して選択する。</summary>
    public void JumpHunk(int direction)
    {
        var items = Lines.Items;
        if (items.Count == 0) return;
        bool IsHunk(object o) => o is DiffLine { Kind: DiffLineKind.Hunk } || o is SideRow { IsHunk: true };
        int start = Lines.SelectedIndex;
        for (int i = start + direction; i >= 0 && i < items.Count; i += direction)
        {
            if (!IsHunk(items[i])) continue;
            Lines.SelectedIndex = i;
            Lines.ScrollIntoView(items[i]);
            // 見出しの直後の行も見えるように少し先までスクロール
            Lines.ScrollIntoView(items[Math.Min(items.Count - 1, i + 8)]);
            Lines.ScrollIntoView(items[i]);
            return;
        }
    }

    // ---- テスト用: 変更行を n 行選択した状態にする
    public void SelectChangeLinesForTest(int count)
    {
        Lines.UnselectAll();
        foreach (var item in Lines.Items)
        {
            bool isChange = item is DiffLine { IsChange: true } || (item is SideRow r && r.Lines.Any(l => l.IsChange));
            if (!isChange) continue;
            Lines.SelectedItems.Add(item);
            if (--count <= 0) break;
        }
    }
}
