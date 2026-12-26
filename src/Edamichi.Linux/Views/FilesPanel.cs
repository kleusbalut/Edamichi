using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Edamichi.Git;
using Edamichi.Views;

namespace Edamichi.Linux.Views;

/// <summary>
/// ファイルの画面 (Windows 版の FileBrowser に相当): 左にフォルダのツリー、右に選んだファイルの中身。
/// 作業フォルダ (追跡中 + 無視されていない未追跡) のほか、コミットの時点のファイルも見られる。ツリーの組み立ては Edamichi.Core (FileNode)。
/// </summary>
public sealed class FilesPanel : Grid
{
    private readonly RepoView _view;
    private readonly ListBox _tree = new();
    private readonly TextBox _filter = new() { PlaceholderText = L("ファイル名で絞り込み"), Margin = new Thickness(8, 6), MinHeight = 0, Height = 28 };
    private readonly TextBlock _source = Palette.Label("", 11.5, Palette.TextDim), _count = Palette.Label("", 11.5, Palette.TextDim), _info = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBlock _path = Palette.Label("", 12.5, Palette.Text, FontWeight.SemiBold);
    private readonly Button _back;
    private readonly ListBox _lines = new() { SelectionMode = SelectionMode.Multiple };
    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(24) };
    private readonly TextBlock _message = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Foreground = Palette.TextDim, Margin = new Thickness(24) };

    private GitRepo? _repo;
    private string? _rev;
    private List<string> _paths = new();
    private Dictionary<string, string> _status = new();
    private List<FileNode> _roots = new();
    private int _loads, _shows;
    private bool _syncing;

    private sealed record Line(string No, string Text);

    public string? SelectedPath { get; private set; }
    /// <summary>ファイルを表示した (戻る / 進むの履歴に使う)。</summary>
    public event Action<string>? FileShown;

    public FilesPanel(RepoView view)
    {
        _view = view;
        ColumnDefinitions = new ColumnDefinitions("340,5,*");
        _back = Palette.LinkButton(L("作業フォルダに戻る"), async () => await _view.ShowFilesAtAsync(null), L("いまの作業フォルダのファイルを表示します"));
        _path.FontFamily = Palette.MonoFont;
        _count.Margin = new Thickness(10, 4, 10, 6);
        _info.Margin = new Thickness(12, 0, 0, 0);

        static Border Bar(Control side, Control main)
        {
            DockPanel.SetDock(side, Dock.Right);
            return new Border { Background = Palette.Bg2, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(12, 0), Height = 32, [DockPanel.DockProperty] = Dock.Top, Child = new DockPanel { Children = { side, main } } };
        }
        DockPanel.SetDock(_filter, Dock.Top);
        DockPanel.SetDock(_count, Dock.Bottom);
        Children.Add(new DockPanel { Background = Palette.Bg1, Children = { Bar(_back, _source), _filter, _count, _tree } });
        var split = new GridSplitter { Background = Palette.Bg1, ResizeDirection = GridResizeDirection.Columns };
        SetColumn(split, 1);
        Children.Add(split);
        var right = new DockPanel { Background = Palette.Bg0, Children = { Bar(_info, _path), new Panel { Children = { _lines, _image, _message } } } };
        SetColumn(right, 2);
        Children.Add(right);

        _tree.ItemTemplate = new FuncDataTemplate<FileNode>((n, _) => n == null ? new Panel() : Row(n), supportsRecycling: false);
        _tree.SelectionChanged += async (_, _) => { if (!_syncing && _tree.SelectedItem is FileNode { IsDir: false } f) await ShowFileAsync(f.Path); };
        _tree.DoubleTapped += async (_, _) =>
        {
            if (_tree.SelectedItem is not FileNode n) return;
            if (n.IsDir) Toggle(n, !n.IsExpanded);
            else if (_rev == null) await _view.OpenGitIgnoreOnDoubleTapAsync(n.Path);
        };
        _tree.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (_tree.SelectedItem is not FileNode { IsDir: true } n || !(e.Key == Key.Left && n.IsExpanded || e.Key == Key.Right && !n.IsExpanded)) return;
            e.Handled = true;
            Toggle(n, e.Key == Key.Right);
        }, RoutingStrategies.Tunnel);
        _filter.TextChanged += (_, _) => Rebuild(FileNode.ExpandedPaths(_roots));
        _filter.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && !string.IsNullOrEmpty(_filter.Text)) { e.Handled = true; _filter.Text = ""; }
            else if (e.Key is Key.Down or Key.Enter && _tree.ItemCount > 0) { e.Handled = true; _tree.SelectedIndex = 0; _tree.Focus(); }
        }, RoutingStrategies.Tunnel);

        _lines.ItemTemplate = new FuncDataTemplate<Line>((l, _) => l == null ? new Panel() : LineRow(l), supportsRecycling: false);
        ScrollViewer.SetHorizontalScrollBarVisibility(_lines, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);
        _lines.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.C || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
            e.Handled = true;
            var all = _lines.Items.ToList();
            var text = string.Join(Environment.NewLine, _lines.SelectedItems!.OfType<Line>().OrderBy(l => all.IndexOf(l)).Select(l => l.Text));
            if (text.Length > 0 && TopLevel.GetTopLevel(this)?.Clipboard is { } cb) await cb.SetTextAsync(text);
        };
        Say(L("左のツリーからファイルを選ぶと、ここに中身を表示します"));
    }

    /// <summary>ファイルの一覧を読み込む (rev = null なら作業フォルダ)。開いていたフォルダと選んでいたファイルは残す。</summary>
    public async Task ShowAsync(GitRepo repo, string? rev, string label, Dictionary<string, string>? status)
    {
        int load = ++_loads;
        bool same = _repo != null && _rev == rev;
        var files = await repo.ListFilesAsync(rev);
        if (load != _loads) return;
        var expanded = same ? FileNode.ExpandedPaths(_roots) : new HashSet<string>();
        (_repo, _rev, _paths, _status) = (repo, rev, files, status ?? new());
        _source.Text = Terms.T(rev == null ? L("作業フォルダのファイル") : L($"コミット {label} の時点のファイル"));
        _back.IsVisible = rev != null;
        Rebuild(expanded);
        if (SelectedPath is { } path && files.Contains(path)) await SelectAsync(path, force: true);
        else
        {
            SelectedPath = null;
            Say(files.Count == 0 ? L("ファイルがありません") : L("左のツリーからファイルを選ぶと、ここに中身を表示します"));
        }
    }

    /// <summary>ファイルを選んで表示する (途中のフォルダを開く)。</summary>
    public async Task SelectAsync(string path, bool force = false)
    {
        FileNode? found = null;
        void Walk(IEnumerable<FileNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (!n.IsDir && n.Path == path) found = n;
                else if (n.IsDir && path.StartsWith(n.Path + "/", StringComparison.Ordinal)) { n.IsExpanded = true; Walk(n.Children); }
            }
        }
        Walk(_roots);
        if (found == null) return;
        SetRows();
        _syncing = true;
        _tree.SelectedItem = found;
        _tree.ScrollIntoView(found);
        _syncing = false;
        if (force || SelectedPath != path) await ShowFileAsync(path);
    }

    private void Rebuild(HashSet<string> expanded)
    {
        var filter = _filter.Text?.Trim() ?? "";
        _roots = filter.Length > 0 ? FileNode.BuildFiltered(_paths, filter, _status) : FileNode.BuildTree(_paths, _status, expanded);
        SetRows();
        _count.Text = filter.Length > 0
            ? L($"{_paths.Count} ファイルのうち {_roots.Count} 件が一致") + (_roots.Count >= FileNode.FilterLimit ? L($" (最初の {FileNode.FilterLimit} 件)") : "")
            : L($"{_paths.Count} ファイル") + (_status.Count > 0 ? L($" ・ 変更あり {_status.Count}") : "");
    }

    /// <summary>開いているフォルダの中身までを、上から並べる。</summary>
    private void SetRows()
    {
        var rows = new List<FileNode>();
        void Walk(IEnumerable<FileNode> nodes) { foreach (var n in nodes) { rows.Add(n); if (n.IsDir && n.IsExpanded) Walk(n.Children); } }
        Walk(_roots);
        var selected = _tree.SelectedItem;
        _syncing = true;
        _tree.ItemsSource = rows;
        if (selected != null && rows.Contains(selected)) _tree.SelectedItem = selected;
        _syncing = false;
    }

    private void Toggle(FileNode n, bool expand)
    {
        n.IsExpanded = expand;
        SetRows();
    }

    private Control Row(FileNode n)
    {
        var row = new DockPanel { Height = 24, Margin = new Thickness(6 + n.Indent, 0, 10, 0), Background = Brushes.Transparent };
        if (n.StatusText.Length > 0)
        {
            var status = Palette.Label(n.StatusText, 11, Palette.StModified, FontWeight.SemiBold);
            ToolTip.SetTip(status, n.StatusTip);
            DockPanel.SetDock(status, Dock.Right);
            row.Children.Add(status);
        }
        var chevron = new Border { Width = 16, Height = 24, Background = Brushes.Transparent };
        if (n.IsDir)
        {
            chevron.Child = Icons.Create(n.IsExpanded ? "down" : "right", 8, Palette.TextDim, 1.6);
            chevron.PointerPressed += (_, e) => { e.Handled = true; Toggle(n, !n.IsExpanded); };
        }
        row.Children.Add(chevron);
        row.Children.Add(new Border { Width = 20, Child = Icons.Create(n.IsDir ? "open" : "file", 12, Palette.TextDim) });
        var name = Palette.Label(n.Name);
        row.Children.Add(name);
        if (n.Desc.Length > 0) row.Children.Add(new TextBlock { Text = n.Desc, FontSize = 11.5, Foreground = Palette.TextDim, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        ToolTip.SetTip(row, n.Path);
        RepoView.LazyMenu(row, () =>
        {
            var items = new List<Control> { RepoView.Item(L("パスをコピー"), () => _view.CopyAsync(n.Path)) };
            if (!n.IsDir && _rev == null)
            {
                if (RepoView.IsGitIgnoreFile(n.Path)) items.Add(RepoView.Item(L(".gitignore のエディタで開く"), () => _view.OpenGitIgnoreEditorAsync(n.Path)));
                items.AddRange(_view.OpenFileItems(n.Path));
            }
            return RepoView.Menu(items.ToArray());
        });
        return row;
    }

    private static Control LineRow(Line l)
    {
        TextBlock T(string text, IBrush fg) => new() { Text = text, FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = fg, VerticalAlignment = VerticalAlignment.Center };
        var text = T(l.Text, Palette.Text);
        text.Margin = new Thickness(14, 0, 16, 0);
        return new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 20, Margin = new Thickness(10, 0, 0, 0), Children = { T(l.No, Palette.TextDim), text } };
    }

    private async Task ShowFileAsync(string path)
    {
        if (_repo == null) return;
        bool changed = SelectedPath != path;
        SelectedPath = path;
        if (changed) FileShown?.Invoke(path);
        int show = ++_shows;
        _path.Text = path;
        _info.Text = "";
        bool image = FileText.IsImage(path);
        var data = await _repo.ReadFileAsync(_rev, path, image ? 32 * 1024 * 1024 : 2 * 1024 * 1024);
        if (show != _shows) return;
        if (data is not { } d) { Say(L("ファイルを読み込めませんでした")); return; }
        _info.Text = FileText.FormatSize(d.Size);
        if (image && Decode(d.Bytes) is { } bitmap)
        {
            Only(_image);
            _image.Source = bitmap;
            _info.Text = $"{bitmap.PixelSize.Width} × {bitmap.PixelSize.Height}" + L(" ・ ") + _info.Text;
            return;
        }
        if (FileText.LooksBinary(d.Bytes)) { Say(L($"バイナリファイルのため表示できません ({FileText.FormatSize(d.Size)})")); return; }
        var (text, encoding) = FileText.Decode(d.Bytes);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length > 1 && lines[^1].Length == 0) lines = lines[..^1];
        int width = lines.Length.ToString(CultureInfo.InvariantCulture).Length;
        Only(_lines);
        _lines.ItemsSource = lines.Select((l, i) => new Line((i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width), l.Replace("\t", "    "))).ToList();
        _info.Text = L($"{lines.Length} 行 ・ {encoding} ・ {FileText.FormatSize(d.Size)}") + (d.Size > d.Bytes.Length ? L(" (先頭だけ表示)") : "");
    }

    /// <summary>画像として読む (壊れている・対応していない形式なら null)。</summary>
    internal static Bitmap? Decode(byte[] bytes)
    {
        try { return new Bitmap(new MemoryStream(bytes)); }
        catch (Exception) { return null; }   // 形式ごとに違う例外が出る
    }

    private void Say(string text)
    {
        Only(_message);
        _message.Text = text;
        if (SelectedPath == null) _path.Text = _info.Text = "";
    }

    private void Only(Control shown)
    {
        foreach (var c in new Control[] { _lines, _image, _message }) c.IsVisible = c == shown;
        if (shown != _image) { (_image.Source as Bitmap)?.Dispose(); _image.Source = null; }
        if (shown != _lines) _lines.ItemsSource = null;
    }
}
