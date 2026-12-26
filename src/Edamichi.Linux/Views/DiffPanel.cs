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

namespace Edamichi.Linux.Views;

/// <summary>
/// 差分の表示 (統合表示)。見出しにファイル名・フォルダ・増減の行数、本文は行番号 (旧 / 新) と +/- の行。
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

        _lines.ItemTemplate = new FuncDataTemplate<DiffLine>((l, _) => l == null ? new Panel() : Row(l), supportsRecycling: false);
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
        _diff == null || _lines.SelectedItems == null ? new() : _lines.SelectedItems.OfType<DiffLine>().OrderBy(_diff.Lines.IndexOf).ToList();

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
        _lines.ItemsSource = diff.Lines;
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
        TextBlock No(string s) => new()
        {
            Text = s, FontFamily = Palette.MonoFont, FontSize = 12, Foreground = Palette.TextDim, Width = 44, Padding = new Thickness(0, 0, 8, 0),
            TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Background = bg, MinHeight = 21 };
        row.Children.Add(new Border { Background = noBg, Child = No(l.OldNoText) });
        row.Children.Add(new Border { Background = noBg, Child = No(l.NewNoText) });
        row.Children.Add(new TextBlock { Text = l.Prefix, FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = prefixFg, Width = 18, Padding = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = l.Text.Replace("\t", "    "), FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 0, 16, 0) });
        return new Panel { Children = { row, new Border { Classes = { "linesel" }, Background = Palette.LineSelect, IsHitTestVisible = false } } };
    }
}
