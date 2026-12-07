using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>ファイルブラウザのツリーの行 (フォルダ / ファイル)。</summary>
public sealed class FileNode : INotifyPropertyChanged
{
    public required string Name { get; init; }
    /// <summary>リポジトリのルートからのパス ("/" 区切り)。</summary>
    public required string Path { get; init; }
    public bool IsDir { get; init; }
    /// <summary>絞り込み中に出すフォルダ ("src/Views")。</summary>
    public string Desc { get; init; } = "";
    /// <summary>作業フォルダでの変更 ("M" 変更 / "A" 追加 / "?" 未追跡 / "" なし)。</summary>
    public string Status { get; set; } = "";
    public List<FileNode> Children { get; } = new();
    /// <summary>行の字下げ (TreeViewItem のテンプレートが使う)。絞り込み中は 0。</summary>
    public int Depth { get; init; }
    public GridLength Indent => new(Depth * 14);

    private bool _expanded;
    public bool IsExpanded
    {
        get => _expanded;
        set { _expanded = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded))); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Glyph))); }
    }

    private bool _selected;
    public bool IsSelected
    {
        get => _selected;
        set { _selected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
    }

    public string Glyph => IsDir ? (IsExpanded ? "" : "") : FileBrowser.IsImage(Path) ? "" : "";
    public string StatusText => Status switch { "M" => "M", "A" => "A", "?" => "U", _ => "" };
    public string StatusTip => Status switch { "M" => L("変更あり (まだコミットしていない)"), "A" => L("追加 (まだコミットしていない)"), "?" => L("未追跡 (Git にまだ追加していない)"), _ => "" };
    public Visibility StatusVisibility => Status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public int FileCount => IsDir ? Children.Sum(c => c.IsDir ? c.FileCount : 1) : 1;

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// ファイルブラウザ: リポジトリのファイルをフォルダのツリーで見て、選んだファイルの中身を右に表示する。
/// 作業フォルダ (追跡中 + 無視されていない未追跡) のほか、コミットの時点のファイルも見られる (履歴の右クリックから)。
/// </summary>
public sealed class FileBrowser : UserControl
{
    private readonly TreeView _tree = new();
    private readonly TextBox _filter = new();
    private readonly TextBlock _source = new();
    private readonly Button _backToWorking;
    private readonly TextBlock _count = new();
    private readonly TextBlock _path = new();
    private readonly TextBlock _info = new();
    private readonly StackPanel _fileActions = new() { Orientation = Orientation.Horizontal };
    private readonly ListBox _lines = new();
    private readonly ListTextSelection _textSel;
    /// <summary>Markdown・HTML・SVG・画像の見た目のプレビュー。</summary>
    private readonly FilePreview _preview = new() { Visibility = Visibility.Collapsed };
    /// <summary>プレビューできるファイルで「ソース」を選んでいる (アプリを閉じるまで覚える)。</summary>
    private static bool s_showSource;
    private readonly TextBlock _message = new();

    private GitRepo? _repo;
    /// <summary>表示中のコミット (null = 作業フォルダ)。</summary>
    private string? _rev;
    private string _revLabel = "";
    private List<string> _files = new();
    private Dictionary<string, string> _status = new();
    private List<FileNode> _roots = new();
    private string? _selectedPath;
    private int _loadVersion;

    /// <summary>.gitignore をダブルクリックしたとき (パスを渡す。エディタで開いたら true)。</summary>
    public Func<string, bool>? GitIgnoreDoubleClick { get; set; }
    /// <summary>右クリックの「.gitignore のエディタで開く」。</summary>
    public Action<string>? GitIgnoreOpen { get; set; }

    public FileBrowser()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340), MinWidth = 200 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 200 });
        Content = grid;

        // ---- 左: どの時点か + 絞り込み + ツリー
        var left = new DockPanel();
        left.SetResourceReference(Panel.BackgroundProperty, "Bg1");
        grid.Children.Add(left);

        var header = new Border { Padding = new Thickness(10, 5, 10, 5), BorderThickness = new Thickness(0, 0, 0, 1) };
        header.SetResourceReference(Border.BackgroundProperty, "Bg2");
        header.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var headerRow = new DockPanel();
        _backToWorking = new Button { Content = L("作業フォルダに戻る"), FontSize = 11.5, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed, ToolTip = L("いまの作業フォルダのファイルを表示します") };
        _backToWorking.SetResourceReference(StyleProperty, "LinkButton");
        _backToWorking.Click += async (_, _) => await ShowAsync(null, null);
        DockPanel.SetDock(_backToWorking, Dock.Right);
        headerRow.Children.Add(_backToWorking);
        _source.SetResourceReference(StyleProperty, "SectionHeader");
        _source.TextTrimming = TextTrimming.CharacterEllipsis;
        headerRow.Children.Add(_source);
        header.Child = headerRow;
        DockPanel.SetDock(header, Dock.Top);
        left.Children.Add(header);

        var filterHost = new Grid { Margin = new Thickness(8, 6, 8, 6) };
        _filter.Tag = L("ファイル名で絞り込み");
        _filter.Padding = new Thickness(24, 0, 6, 0);
        _filter.Height = 26;   // ほかの検索欄・ボタンと同じ高さ
        _filter.VerticalContentAlignment = VerticalAlignment.Center;
        _filter.ToolTip = L("ファイル名・パスの一部で絞り込み (Esc でクリア、↓ で一覧へ)");
        _filter.TextChanged += (_, _) => Rebuild();
        _filter.PreviewKeyDown += OnFilterKey;
        filterHost.Children.Add(_filter);
        var search = new TextBlock { Text = "", FontSize = 11, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        search.SetResourceReference(StyleProperty, "Icon");
        search.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        filterHost.Children.Add(search);
        DockPanel.SetDock(filterHost, Dock.Top);
        left.Children.Add(filterHost);

        _count.FontSize = 11.5;
        _count.Margin = new Thickness(10, 4, 10, 6);
        _count.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        DockPanel.SetDock(_count, Dock.Bottom);
        left.Children.Add(_count);

        _tree.BorderThickness = new Thickness(0);
        _tree.Background = Brushes.Transparent;
        VirtualizingPanel.SetIsVirtualizing(_tree, true);
        VirtualizingPanel.SetVirtualizationMode(_tree, VirtualizationMode.Recycling);
        _tree.ItemTemplate = BuildTemplate();
        var itemStyle = new Style(typeof(TreeViewItem), (Style)Application.Current.FindResource(typeof(TreeViewItem)));
        itemStyle.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(FileNode.IsExpanded)) { Mode = BindingMode.TwoWay }));
        itemStyle.Setters.Add(new Setter(TreeViewItem.IsSelectedProperty, new Binding(nameof(FileNode.IsSelected)) { Mode = BindingMode.TwoWay }));
        _tree.ItemContainerStyle = itemStyle;
        _tree.SelectedItemChanged += async (_, _) => { if (_tree.SelectedItem is FileNode { IsDir: false } f) await ShowFileAsync(f.Path); };
        _tree.ContextMenu = new ContextMenu();
        _tree.ContextMenuOpening += OnTreeMenu;
        // .gitignore のダブルクリック: 設定によって .gitignore のエディタで開く (作業フォルダを表示しているときだけ)
        _tree.MouseDoubleClick += (_, e) =>
        {
            if (_rev == null && _tree.SelectedItem is FileNode { IsDir: false } f && GitIgnoreDoubleClick?.Invoke(f.Path) == true) e.Handled = true;
        };
        _tree.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (RepoView.FindAncestorOf<TreeViewItem>(e.OriginalSource as DependencyObject) is { } item) { item.IsSelected = true; item.Focus(); }
        };
        left.Children.Add(_tree);

        var split = new GridSplitter();
        split.SetResourceReference(StyleProperty, "VSplit");
        Grid.SetColumn(split, 1);
        grid.Children.Add(split);

        // ---- 右: パス + 中身
        var right = new DockPanel();
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        var fileHeader = new Border { Padding = new Thickness(12, 6, 12, 6), BorderThickness = new Thickness(0, 0, 0, 1) };
        fileHeader.SetResourceReference(Border.BackgroundProperty, "Bg2");
        fileHeader.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var fileRow = new DockPanel();
        DockPanel.SetDock(_fileActions, Dock.Right);
        fileRow.Children.Add(_fileActions);
        _path.FontWeight = FontWeights.SemiBold;
        _path.TextTrimming = TextTrimming.CharacterEllipsis;
        _path.VerticalAlignment = VerticalAlignment.Center;
        _path.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFont");
        _info.FontSize = 11.5;
        _info.Margin = new Thickness(12, 0, 10, 0);
        _info.VerticalAlignment = VerticalAlignment.Center;
        _info.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        DockPanel.SetDock(_info, Dock.Right);
        fileRow.Children.Add(_info);
        fileRow.Children.Add(_path);
        fileHeader.Child = fileRow;
        DockPanel.SetDock(fileHeader, Dock.Top);
        right.Children.Add(fileHeader);

        var body = new Grid();
        right.Children.Add(body);
        _lines.ItemTemplate = BuildLineTemplate();
        _lines.BorderThickness = new Thickness(0);
        _lines.SetResourceReference(BackgroundProperty, "Bg0");
        _lines.SetResourceReference(FontFamilyProperty, "MonoFont");
        _lines.FontSize = 12.5;
        _lines.SelectionMode = SelectionMode.Extended;
        VirtualizingPanel.SetIsVirtualizing(_lines, true);
        VirtualizingPanel.SetVirtualizationMode(_lines, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(_lines, ScrollBarVisibility.Auto);
        // ドラッグで文字列を選んでコピーできる (クリックは行の選択)
        _textSel = new ListTextSelection(_lines, (item, _) => (item as FileLine)?.Text, _ => "text");
        _lines.KeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { if (!_textSel.Copy()) CopySelectedLines(); e.Handled = true; }
        };
        var linesMenu = new ContextMenu();
        var copyText = new MenuItem { Header = L("選択した文字列をコピー"), InputGestureText = "Ctrl+C" };
        copyText.Click += (_, _) => _textSel.Copy();
        var copyLines = new MenuItem { Header = L("選択した行をコピー") };
        copyLines.Click += (_, _) => CopySelectedLines();
        linesMenu.Items.Add(copyText);
        linesMenu.Items.Add(copyLines);
        linesMenu.Opened += (_, _) =>
        {
            copyText.Visibility = _textSel.HasSelection ? Visibility.Visible : Visibility.Collapsed;
            copyLines.InputGestureText = _textSel.HasSelection ? "" : "Ctrl+C";
        };
        _lines.ContextMenu = linesMenu;
        body.Children.Add(_lines);

        body.Children.Add(_preview);

        _message.HorizontalAlignment = HorizontalAlignment.Center;
        _message.VerticalAlignment = VerticalAlignment.Center;
        _message.TextAlignment = TextAlignment.Center;
        _message.TextWrapping = TextWrapping.Wrap;
        _message.Margin = new Thickness(24);
        _message.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        body.Children.Add(_message);
        ShowMessage(L("左のツリーからファイルを選ぶと、ここに中身を表示します"));
    }

    public static bool IsImage(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico" or ".webp" or ".tif" or ".tiff";

    /// <summary>表示中の時点 (null = 作業フォルダ)。</summary>
    public string? Rev => _rev;
    public bool HasRepo => _repo != null;

    /// <summary>
    /// ファイルの一覧を読み込んで表示する。rev が null なら作業フォルダ、あればそのコミット (label はヘッダーに出す短い説明)。
    /// status は作業フォルダの変更 (パス → "M" / "A" / "?")。開いていたフォルダと選んでいたファイルはそのまま残す。
    /// </summary>
    public async Task ShowAsync(GitRepo? repo, string? rev, string? label = null, IReadOnlyDictionary<string, string>? status = null)
    {
        if (repo != null) _repo = repo;
        if (_repo == null) return;
        int version = ++_loadVersion;
        bool sameSource = _rev == rev && _files.Count > 0;
        var expanded = sameSource ? ExpandedPaths(_roots) : new HashSet<string>();
        _rev = rev;
        _revLabel = label ?? "";
        _source.Text = rev == null ? Terms.T(L("作業フォルダのファイル")) : Terms.T(L($"コミット {_revLabel} の時点のファイル"));
        _source.ToolTip = rev == null ? Terms.T(L("いまの作業フォルダ (Git が追跡しているファイルと、無視されていない未追跡のファイル)")) : rev;
        _backToWorking.Visibility = rev == null ? Visibility.Collapsed : Visibility.Visible;
        var files = await _repo.ListFilesAsync(rev);
        if (version != _loadVersion) return;
        _files = files;
        _status = rev == null && status != null ? new Dictionary<string, string>(status) : new();
        Rebuild(expanded);
        if (!sameSource) _selectedPath = null;
        if (_selectedPath != null && _files.Contains(_selectedPath)) { Select(_selectedPath); await ShowFileAsync(_selectedPath); }
        else ShowMessage(_files.Count == 0 ? L("ファイルがありません") : L("左のツリーからファイルを選ぶと、ここに中身を表示します"));
    }

    private static HashSet<string> ExpandedPaths(IEnumerable<FileNode> nodes)
    {
        var set = new HashSet<string>();
        void Walk(IEnumerable<FileNode> ns) { foreach (var n in ns) if (n.IsDir) { if (n.IsExpanded) set.Add(n.Path); Walk(n.Children); } }
        Walk(nodes);
        return set;
    }

    private void Rebuild() => Rebuild(ExpandedPaths(_roots));

    private void Rebuild(HashSet<string> expanded)
    {
        var filter = _filter.Text.Trim();
        _roots = filter.Length > 0 ? BuildFiltered(_files, filter, _status) : BuildTree(_files, _status, expanded);
        _tree.ItemsSource = _roots;
        int shown = filter.Length > 0 ? _roots.Count : _files.Count;
        _count.Text = filter.Length > 0
            ? L($"{_files.Count} ファイルのうち {shown} 件が一致") + (shown >= FilterLimit ? L($" (最初の {FilterLimit} 件)") : "")
            : L($"{_files.Count} ファイル") + (_status.Count > 0 ? L($" ・ 変更あり {_status.Count}") : "");
    }

    public const int FilterLimit = 500;

    /// <summary>フォルダの階層どおりのツリー (同じ階層ではフォルダを先に、名前の順)。</summary>
    public static List<FileNode> BuildTree(IEnumerable<string> files, IReadOnlyDictionary<string, string>? status = null, ISet<string>? expanded = null)
    {
        var root = new FileNode { Name = "", Path = "", IsDir = true };
        var dirs = new Dictionary<string, FileNode>(StringComparer.Ordinal) { [""] = root };
        foreach (var f in files.OrderBy(f => f, FileTree.PathComparer.Instance))
        {
            int slash = f.LastIndexOf('/');
            var parent = Dir(slash < 0 ? "" : f[..slash]);
            parent.Children.Add(new FileNode { Name = f[(slash + 1)..], Path = f, Depth = f.Count(ch => ch == '/'), Status = status != null && status.TryGetValue(f, out var s) ? s : "" });
        }
        // 変更のあるファイルを含むフォルダにも印を付ける
        if (status is { Count: > 0 }) Mark(root);
        return root.Children;

        FileNode Dir(string path)
        {
            if (dirs.TryGetValue(path, out var d)) return d;
            int slash = path.LastIndexOf('/');
            var parent = Dir(slash < 0 ? "" : path[..slash]);
            d = new FileNode { Name = path[(slash + 1)..], Path = path, IsDir = true, Depth = path.Count(ch => ch == '/'), IsExpanded = expanded?.Contains(path) == true };
            parent.Children.Add(d);
            dirs[path] = d;
            return d;
        }

        static bool Mark(FileNode n)
        {
            if (!n.IsDir) return n.Status.Length > 0;
            bool any = false;
            foreach (var c in n.Children) any |= Mark(c);
            if (any && n.Path.Length > 0) n.Status = "M";
            return any;
        }
    }

    /// <summary>絞り込み: ファイル名 (なければパス) に一致するファイルを平らに並べる (ファイル名に一致するものを先に)。</summary>
    public static List<FileNode> BuildFiltered(IEnumerable<string> files, string filter, IReadOnlyDictionary<string, string>? status = null)
    {
        static string NameOf(string f) => f[(f.LastIndexOf('/') + 1)..];
        return files
            .Select(f => (f, name: NameOf(f).Contains(filter, StringComparison.OrdinalIgnoreCase), path: f.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .Where(x => x.name || x.path)
            .OrderBy(x => x.name ? 0 : 1).ThenBy(x => x.f, FileTree.PathComparer.Instance)
            .Take(FilterLimit)
            .Select(x =>
            {
                int slash = x.f.LastIndexOf('/');
                return new FileNode
                {
                    Name = x.f[(slash + 1)..], Path = x.f, Desc = slash < 0 ? "" : x.f[..slash],
                    Status = status != null && status.TryGetValue(x.f, out var s) ? s : "",
                };
            })
            .ToList();
    }

    /// <summary>ファイルを選んだ状態にする (途中のフォルダを開く)。</summary>
    public void Select(string path)
    {
        FileNode? found = null;
        void Walk(IEnumerable<FileNode> ns)
        {
            foreach (var n in ns)
            {
                if (found != null) return;
                if (!n.IsDir && n.Path == path) { found = n; return; }
                if (n.IsDir && path.StartsWith(n.Path + "/", StringComparison.Ordinal)) { n.IsExpanded = true; Walk(n.Children); }
            }
        }
        Walk(_roots);
        if (found != null) found.IsSelected = true;
    }

    private void OnFilterKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _filter.Text.Length > 0) { _filter.Clear(); e.Handled = true; }
        else if (e.Key is Key.Down or Key.Enter && _roots.Count > 0)
        {
            e.Handled = true;
            var first = _roots.FirstOrDefault(n => !n.IsDir) ?? _roots[0];
            first.IsSelected = true;
            _tree.UpdateLayout();
            if (_tree.ItemContainerGenerator.ContainerFromItem(first) is TreeViewItem item) item.Focus();
        }
    }

    public string? SelectedPath => _selectedPath;

    /// <summary>ファイルを表示した (戻る / 進むの履歴に使う)。</summary>
    public event Action<string>? FileShown;

    private async Task ShowFileAsync(string path)
    {
        if (_repo == null) return;
        bool changed = _selectedPath != path;
        _selectedPath = path;
        if (changed) FileShown?.Invoke(path);
        int version = ++_loadVersion;
        _path.Text = path;
        _path.ToolTip = path;
        _info.Text = "";
        BuildFileActions(path);
        var data = await _repo.ReadFileAsync(_rev, path);
        if (version != _loadVersion) return;
        if (data is not { } d) { ShowMessage(L("ファイルを読み込めませんでした")); return; }
        _info.Text = FormatSize(d.Size);

        var kind = FilePreview.KindOf(path);
        if (kind == FilePreview.Kind.Image || kind != FilePreview.Kind.None && !s_showSource)
        {
            _lines.Visibility = Visibility.Collapsed;
            _message.Visibility = Visibility.Collapsed;
            _preview.Visibility = Visibility.Visible;
            var rev = _rev;
            await _preview.ShowAsync(path, d.Bytes, async p => (await _repo.ReadFileAsync(rev, p, 32 * 1024 * 1024))?.Bytes);
            if (version != _loadVersion) return;
            _info.Text = (_preview.Info.Length > 0 ? _preview.Info + L(" ・ ") : "") + FormatSize(d.Size);
            return;
        }
        if (LooksBinary(d.Bytes)) { ShowMessage(L($"バイナリファイルのため表示できません ({FormatSize(d.Size)})")); return; }

        var (text, encoding) = Decode(d.Bytes);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length > 1 && lines[^1].Length == 0) lines = lines[..^1];
        int width = lines.Length.ToString(CultureInfo.InvariantCulture).Length;
        _lines.ItemsSource = lines.Select((l, i) => new FileLine((i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width), l.Replace("\t", "    "))).ToList();
        _textSel.Reset();
        _info.Text = L($"{lines.Length} 行 ・ {encoding} ・ {FormatSize(d.Size)}") + (d.Size > d.Bytes.Length ? L(" (先頭だけ表示)") : "");
        HidePreview();
        _message.Visibility = Visibility.Collapsed;
        _lines.Visibility = Visibility.Visible;
        _lines.ScrollIntoView(_lines.Items.Count > 0 ? _lines.Items[0] : null);
    }

    public sealed record FileLine(string No, string Text);

    private void ShowMessage(string text)
    {
        _message.Text = text;
        _message.Visibility = Visibility.Visible;
        _lines.Visibility = Visibility.Collapsed;
        HidePreview();
        if (_selectedPath == null) { _path.Text = ""; _info.Text = ""; _fileActions.Children.Clear(); }
    }

    private void HidePreview()
    {
        _preview.Visibility = Visibility.Collapsed;
        _preview.Clear();
    }

    /// <summary>ポップアップを開いている間はプレビュー (WebView2) を隠す。</summary>
    public void SetWebHidden(bool hidden) => _preview.SetWebHidden(hidden);

    private void BuildFileActions(string path)
    {
        _fileActions.Children.Clear();
        // Markdown・HTML・SVG は「プレビュー / ソース」を切り替えられる (画像はプレビューだけ)
        var kind = FilePreview.KindOf(path);
        if (kind is FilePreview.Kind.Markdown or FilePreview.Kind.Html or FilePreview.Kind.Svg)
        {
            var seg = new StackPanel { Orientation = Orientation.Horizontal };
            var frame = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(1), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Child = seg };
            frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            frame.SetResourceReference(Border.BackgroundProperty, "Bg0");
            var group = "fbmode" + GetHashCode();
            RadioButton Seg(string text, string tip, bool source)
            {
                var r = new RadioButton { Content = new TextBlock { Text = text, FontSize = 11 }, GroupName = group, ToolTip = tip, IsChecked = s_showSource == source };
                r.SetResourceReference(StyleProperty, "SegItem");
                r.Checked += async (_, _) =>
                {
                    if (s_showSource == source) return;
                    s_showSource = source;
                    await ShowFileAsync(path);
                };
                seg.Children.Add(r);
                return r;
            }
            Seg(L("プレビュー"), L("表示したときの見た目 (差分ではなく、このファイルそのもの)"), false);
            Seg(L("ソース"), L("ファイルの中身をそのまま (行番号付き)"), true);
            _fileActions.Children.Add(frame);
        }
        Button Action(string glyph, string tip, Action run)
        {
            var b = new Button { Cursor = Cursors.Hand, ToolTip = tip, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(4, 2, 4, 2) };
            b.SetResourceReference(StyleProperty, "LinkButton");
            var t = new TextBlock { Text = glyph, FontSize = 13 };
            t.SetResourceReference(StyleProperty, "Icon");
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
            b.Content = t;
            b.Click += (_, _) => run();
            _fileActions.Children.Add(b);
            return b;
        }
        Action("", L("パスをコピー"), () => CopyMenu.Copy(path));
        if (_rev == null)
        {
            Action("", L("エクスプローラーで表示"), () => RevealInExplorer(path));
            Action("", L("既定のアプリで開く"), () => OpenWithDefault(path));
        }
    }

    private string FullPath(string path) => System.IO.Path.Combine(_repo!.Root, path.Replace('/', '\\'));

    private void RevealInExplorer(string path)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{FullPath(path)}\""); } catch { }
    }

    private void OpenWithDefault(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FullPath(path)) { UseShellExecute = true }); } catch { }
    }

    private void OnTreeMenu(object sender, ContextMenuEventArgs e)
    {
        var menu = _tree.ContextMenu!;
        menu.Items.Clear();
        if (_tree.SelectedItem is not FileNode n) { e.Handled = true; return; }
        void Item(string header, Action run)
        {
            var mi = new MenuItem { Header = Terms.T(header) };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
        }
        Item(L("パスをコピー"), () => CopyMenu.Copy(n.Path));
        Item(L("ファイル名をコピー"), () => CopyMenu.Copy(n.Name));
        if (_rev == null)
        {
            menu.Items.Add(new Separator());
            Item(L("エクスプローラーで表示"), () => RevealInExplorer(n.Path));
            if (!n.IsDir && n.Name == ".gitignore" && GitIgnoreOpen != null) Item(L(".gitignore のエディタで開く"), () => GitIgnoreOpen(n.Path));
            if (!n.IsDir) Item(L("既定のアプリで開く"), () => OpenWithDefault(n.Path));
            if (!n.IsDir && File.Exists(FullPath(n.Path)))
                EditorMenu.Add(menu, _repo!.Root, FullPath(n.Path), ex => MessageBox.Show(ex.Message));
        }
        if (n.IsDir)
        {
            menu.Items.Add(new Separator());
            Item(L("すべて展開"), () => SetExpanded(n, true));
            Item(L("すべて折りたたむ"), () => SetExpanded(n, false));
        }
    }

    private static void SetExpanded(FileNode n, bool expanded)
    {
        n.IsExpanded = expanded;
        foreach (var c in n.Children.Where(c => c.IsDir)) SetExpanded(c, expanded);
    }

    // ---- テスト (スクリーンショット) 用: 行 fromRow の fromOffset から、行 toRow の toOffset までの文字列を選ぶ
    public string? SelectTextForTest(int fromRow, int fromOffset, int toRow, int toOffset) =>
        _textSel.SelectForTest(fromRow, fromOffset, toRow, toOffset);

    private void CopySelectedLines()
    {
        var sel = _lines.SelectedItems.OfType<FileLine>().OrderBy(l => int.Parse(l.No, CultureInfo.InvariantCulture)).Select(l => l.Text).ToList();
        if (sel.Count > 0) CopyMenu.Copy(string.Join(Environment.NewLine, sel));
    }

    public static string FormatSize(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes / 1024.0 / 1024.0:0.#} MB";

    /// <summary>NUL を含むものはバイナリとみなす (git と同じく先頭 8000 バイトを見る)。</summary>
    public static bool LooksBinary(byte[] bytes) => bytes.AsSpan(0, Math.Min(bytes.Length, 8000)).IndexOf((byte)0) >= 0;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>UTF-8 (BOM あり / なし) として読み、読めなければ Shift-JIS。</summary>
    public static (string Text, string Encoding) Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "UTF-8 (BOM)");
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "UTF-16");
        try { return (StrictUtf8.GetString(bytes), "UTF-8"); }
        catch (DecoderFallbackException) { return (Encoding.GetEncoding(932).GetString(bytes), "Shift-JIS"); }
    }

    // ---- テンプレート (ツリーの行 / 中身の行)

    private static HierarchicalDataTemplate BuildTemplate()
    {
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        row.SetValue(MarginProperty, new Thickness(0, 1, 0, 1));
        row.SetBinding(ToolTipProperty, new Binding(nameof(FileNode.Path)));

        var icon = new FrameworkElementFactory(typeof(TextBlock));
        icon.SetResourceReference(StyleProperty, "Icon");
        icon.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileNode.Glyph)));
        icon.SetValue(TextBlock.FontSizeProperty, 13.0);
        icon.SetValue(MarginProperty, new Thickness(0, 0, 7, 0));
        icon.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        icon.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        row.AppendChild(icon);

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileNode.Name)));
        name.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        row.AppendChild(name);

        var desc = new FrameworkElementFactory(typeof(TextBlock));
        desc.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileNode.Desc)));
        desc.SetValue(TextBlock.FontSizeProperty, 11.5);
        desc.SetValue(MarginProperty, new Thickness(8, 0, 0, 0));
        desc.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        desc.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        row.AppendChild(desc);

        var status = new FrameworkElementFactory(typeof(TextBlock));
        status.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileNode.StatusText)));
        status.SetBinding(VisibilityProperty, new Binding(nameof(FileNode.StatusVisibility)));
        status.SetBinding(ToolTipProperty, new Binding(nameof(FileNode.StatusTip)));
        status.SetValue(TextBlock.FontSizeProperty, 11.0);
        status.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        status.SetValue(MarginProperty, new Thickness(8, 0, 0, 0));
        status.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        status.SetResourceReference(TextBlock.ForegroundProperty, "St.Modified");
        row.AppendChild(status);

        return new HierarchicalDataTemplate { VisualTree = row, ItemsSource = new Binding(nameof(FileNode.Children)) };
    }

    private static DataTemplate BuildLineTemplate()
    {
        var root = new FrameworkElementFactory(typeof(Grid));
        // ドラッグで選んだ文字列の背景 (ListTextSelection が描く)
        var sel = new FrameworkElementFactory(typeof(Canvas)) { Name = "selLayer" };
        sel.SetValue(IsHitTestVisibleProperty, false);
        root.AppendChild(sel);
        var row = new FrameworkElementFactory(typeof(StackPanel));
        root.AppendChild(row);
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var no = new FrameworkElementFactory(typeof(TextBlock));
        no.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileLine.No)));
        no.SetValue(MarginProperty, new Thickness(4, 0, 14, 0));
        no.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        row.AppendChild(no);
        var text = new FrameworkElementFactory(typeof(TextBlock)) { Name = "text" };
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileLine.Text)));
        text.SetValue(CursorProperty, Cursors.IBeam);
        row.AppendChild(text);
        return new DataTemplate { VisualTree = root };
    }
}
