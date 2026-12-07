using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// .gitignore のエディタ (別ウィンドウ。メインの画面を操作したまま開いておける)。
/// Windows の環境変数のダイアログのように、一覧 + 右のボタン (新規・編集・参照・削除・上へ・下へ…) で編集する。
/// ローカル変更の一覧・エクスプローラーからファイルやフォルダをドロップすると、パターンとして追加する。
/// 「適用」でファイルに書く。閉じるときに適用していない変更があれば確認する。
/// </summary>
public sealed class GitIgnoreEditor : Window
{
    private readonly GitRepo _repo;
    private readonly Func<Task> _onApplied;

    private readonly ComboBox _fileCombo = new() { MinWidth = 320 };
    private readonly ListBox _list = new();
    private readonly TextBox _raw = new();
    private readonly Button _apply;
    private readonly Button _close;
    private readonly Button _rawToggle;
    /// <summary>テキストで編集しているか。</summary>
    private bool _rawMode;
    private readonly TextBlock _status = new();
    private readonly TextBlock _matchHeader = new();
    private readonly ListBox _matches = new();
    private readonly DockPanel _trackedRow = new();
    private readonly TextBlock _trackedText = new();
    private readonly List<Button> _listButtons = new();
    /// <summary>フッター以外 (ファイルの選択・一覧・ボタン)。最初のファイルを読み込むまで無効。</summary>
    private readonly DockPanel _body;

    /// <summary>一覧の対象のファイル (フルパス) と、そのファイルのフォルダ (パターンの基準)。</summary>
    private string _path = "";
    private string _baseDir = "";
    private GitIgnoreDocument _doc = new();
    /// <summary>最後に読み込んだ・適用したときの内容 (変更の有無の判定)。</summary>
    private string _savedText = "";
    private bool _hasBom;
    private bool _switchingFile;

    /// <summary>パターンごとの一致 (baseDir ごと)。作業フォルダは変わるので、ウィンドウに戻ってきたときに捨てる。</summary>
    private readonly Dictionary<string, (List<string> Untracked, List<string> Tracked)> _matchCache = new();
    private CancellationTokenSource? _countCts;
    private readonly Dictionary<GitIgnoreLine, TextBlock> _countCells = new();
    /// <summary>複数行の見出し: 一覧の行 (先頭の行) → まとまりの全部の行。</summary>
    private readonly Dictionary<GitIgnoreLine, List<GitIgnoreLine>> _blocks = new();

    private sealed record FileChoice(string Label, string FullPath, string BaseDir);

    public GitIgnoreEditor(Window? owner, GitRepo repo, Func<Task> onApplied)
    {
        _repo = repo;
        _onApplied = onApplied;
        Owner = owner;
        Title = L($".gitignore の編集 — {System.IO.Path.GetFileName(repo.Root.TrimEnd('\\', '/'))}");
        Width = 800;
        Height = 600;
        MinWidth = 600;
        MinHeight = 420;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Background = Res("Bg1");
        Foreground = Res("Text");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 12.5;
        UseLayoutRounding = true;
        NativeMethods.UseDarkTitleBar(this);
        AutomationProperties.SetAutomationId(this, "GitIgnoreEditor");

        var root = new DockPanel();

        // ---- 下: 状態 + 適用 / 閉じる
        var footer = new Border { Background = Res("Bg2"), BorderBrush = Res("BorderBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 10, 14, 10) };
        var footerRow = new DockPanel();
        _close = new Button { Content = L("閉じる"), MinWidth = 88, Margin = new Thickness(8, 0, 0, 0), Style = AppStyle("FlatButton"), IsCancel = true };
        AutomationProperties.SetAutomationId(_close, "CloseButton");
        _close.Click += (_, _) => Close();
        _apply = new Button { Content = L("適用"), MinWidth = 88, Style = AppStyle("AccentButton"), IsEnabled = false, ToolTip = L("変更を .gitignore に書き込みます (Ctrl+S)") };
        AutomationProperties.SetAutomationId(_apply, "ApplyButton");
        _apply.Click += async (_, _) => await ApplyAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _apply, _close } };
        DockPanel.SetDock(buttons, Dock.Right);
        footerRow.Children.Add(buttons);
        _status.Foreground = Res("TextDim");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        footerRow.Children.Add(_status);
        footer.Child = footerRow;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // ファイルを読み込むまでは操作できないようにする (読み込み前は対象のファイルとフォルダが決まっていないので、
        // 補完が効かない・追加したパターンが読み込みで消える)
        var body = new DockPanel { Margin = new Thickness(14, 12, 14, 10), IsEnabled = false };
        _body = body;
        root.Children.Add(body);

        // ---- 上: どのファイルか
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        top.Children.Add(Dim(L("ファイル"), new Thickness(0, 0, 8, 0)));
        var newFile = new Button { Content = L("新しい .gitignore…"), Style = AppStyle("FlatButton"), Margin = new Thickness(8, 0, 0, 0), ToolTip = L("サブフォルダに .gitignore を作ります (そのフォルダの中だけに効きます)") };
        newFile.Click += async (_, _) => await NewFileAsync();
        DockPanel.SetDock(newFile, Dock.Right);
        top.Children.Add(newFile);
        AutomationProperties.SetAutomationId(_fileCombo, "GitIgnoreFile");
        _fileCombo.SelectionChanged += async (_, e) => await OnFileChosenAsync(e);
        top.Children.Add(_fileCombo);
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);

        // ---- 下: 選んだパターンに一致するファイル
        var detail = BuildDetail();
        DockPanel.SetDock(detail, Dock.Bottom);
        body.Children.Add(detail);

        // ---- 右: ボタン
        var side = new StackPanel { Width = 136, Margin = new Thickness(10, 0, 0, 0) };
        SideButton(side, L("新規…"), "NewButton", async () => await NewRuleAsync());
        SideButton(side, L("編集…"), "EditButton", async () => await EditSelectedAsync(), needsSelection: true);
        SideButton(side, L("参照…"), "BrowseButton", () => { BrowseMenu().IsOpen = true; return Task.CompletedTask; });
        SideButton(side, L("削除"), "DeleteButton", () => { DeleteSelected(); return Task.CompletedTask; }, needsSelection: true);
        side.Children.Add(new Border { Height = 8 });
        SideButton(side, L("上へ"), "UpButton", () => { MoveSelected(-1); return Task.CompletedTask; }, needsSelection: true);
        SideButton(side, L("下へ"), "DownButton", () => { MoveSelected(1); return Task.CompletedTask; }, needsSelection: true);
        SideButton(side, L("見出しを追加…"), "HeadingButton", async () => await AddHeadingAsync());
        side.Children.Add(new Border { Height = 8 });
        SideButton(side, L("テンプレート ▾"), "TemplateButton", () => { TemplateMenu().IsOpen = true; return Task.CompletedTask; });
        _rawToggle = new Button { Content = L("テキストで編集"), Style = AppStyle("FlatButton"), HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6), ToolTip = L("ファイルの中身をそのままテキストで編集します (もう一度押すと一覧に戻ります)") };
        AutomationProperties.SetAutomationId(_rawToggle, "RawToggle");
        _rawToggle.Click += (_, _) => SetRawMode(!_rawMode);
        side.Children.Add(_rawToggle);
        DockPanel.SetDock(side, Dock.Right);
        body.Children.Add(side);

        // ---- 中央: 一覧 (テキストの編集と切り替え)
        var center = new Grid();
        _list.SelectionMode = SelectionMode.Extended;
        _list.BorderBrush = Res("BorderBrush");
        _list.BorderThickness = new Thickness(1);
        _list.Background = Res("Bg0");
        _list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetAutomationId(_list, "GitIgnoreList");
        _list.SelectionChanged += (_, _) => { UpdateButtons(); _ = ShowDetailAsync(); };
        _list.MouseDoubleClick += async (_, e) =>
        {
            if (RepoView.FindAncestorOf<ListBoxItem>(e.OriginalSource as DependencyObject) != null && RepoView.FindAncestorOf<CheckBox>(e.OriginalSource as DependencyObject) == null)
                await EditSelectedAsync();
        };
        _list.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Delete) { DeleteSelected(); e.Handled = true; }
            else if (e.Key == Key.Enter) { await EditSelectedAsync(); e.Handled = true; }
            else if (e.Key == Key.Space && Selected().Where(l => l.IsRule).ToList() is { Count: > 0 } rules) { ToggleEnabled(rules); e.Handled = true; }
        };
        _list.AllowDrop = true;
        _list.DragOver += OnDragOver;
        _list.DragLeave += (_, _) => SetDropHighlight(false);
        _list.Drop += OnDrop;
        center.Children.Add(_list);

        _raw.AcceptsReturn = true;
        _raw.AcceptsTab = true;
        _raw.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
        _raw.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _raw.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _raw.VerticalContentAlignment = VerticalAlignment.Top;
        _raw.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(_raw, "GitIgnoreText");
        _raw.TextChanged += (_, _) => { if (_rawMode) UpdateDirty(); };
        center.Children.Add(_raw);
        body.Children.Add(center);

        Content = root;

        Activated += async (_, _) => await OnActivatedAsync();
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; await ApplyAsync(); }
        };
    }

    // ================================================================== 開く・ファイルの選択

    /// <summary>
    /// ファイルの一覧を読み、relPath (ルートからのパス。null ならルートの .gitignore) を開く。
    /// select: 開いたあとに選ぶパターン (追加した行など)。
    /// </summary>
    public async Task OpenAsync(string? relPath, IEnumerable<string>? select = null)
    {
        var target = Path.GetFullPath(Path.Combine(_repo.Root, (relPath ?? ".gitignore").Replace('/', '\\')));
        if (_path.Length > 0 && !string.Equals(target, _path, StringComparison.OrdinalIgnoreCase))
        {
            if (!ConfirmLeave()) return;
        }
        await LoadChoicesAsync(target);
        if (select != null) SelectPatterns(select);
    }

    private async Task LoadChoicesAsync(string selectPath)
    {
        var files = await _repo.ListGitIgnoreFilesAsync();
        var choices = new List<FileChoice>();
        var rootIgnore = Path.Combine(_repo.Root, ".gitignore");
        choices.Add(new FileChoice(L(".gitignore (ルート) ・リポジトリで共有"), rootIgnore, _repo.Root));
        foreach (var f in files.Where(f => f != ".gitignore"))
        {
            var full = Path.GetFullPath(Path.Combine(_repo.Root, f.Replace('/', '\\')));
            choices.Add(new FileChoice(f, full, Path.GetDirectoryName(full)!));
        }
        if (!choices.Any(c => string.Equals(c.FullPath, selectPath, StringComparison.OrdinalIgnoreCase)) && Path.GetFileName(selectPath) == ".gitignore")
        {
            var rel = Path.GetRelativePath(_repo.Root, selectPath).Replace('\\', '/');
            choices.Add(new FileChoice(rel, selectPath, Path.GetDirectoryName(selectPath)!));
        }
        if (await _repo.GitPathAsync("info/exclude") is { } exclude)
            choices.Add(new FileChoice(L(".git/info/exclude ・自分だけ (共有されない)"), exclude, _repo.Root));

        _switchingFile = true;
        _fileCombo.Items.Clear();
        foreach (var c in choices)
            _fileCombo.Items.Add(new ComboBoxItem { Content = c.Label, Tag = c, ToolTip = c.FullPath });
        var index = choices.FindIndex(c => string.Equals(c.FullPath, selectPath, StringComparison.OrdinalIgnoreCase));
        _fileCombo.SelectedIndex = Math.Max(0, index);
        _switchingFile = false;
        await LoadFileAsync((FileChoice)((ComboBoxItem)_fileCombo.SelectedItem).Tag);
    }

    private async Task OnFileChosenAsync(SelectionChangedEventArgs e)
    {
        if (_switchingFile || _fileCombo.SelectedItem is not ComboBoxItem { Tag: FileChoice c }) return;
        if (string.Equals(c.FullPath, _path, StringComparison.OrdinalIgnoreCase)) return;
        if (!ConfirmLeave())
        {
            // 元のファイルに戻す
            _switchingFile = true;
            _fileCombo.SelectedItem = e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null;
            _switchingFile = false;
            return;
        }
        await LoadFileAsync(c);
    }

    private async Task LoadFileAsync(FileChoice c)
    {
        _path = c.FullPath;
        _baseDir = c.BaseDir;
        string text = "";
        _hasBom = false;
        try
        {
            if (File.Exists(_path))
            {
                var bytes = await File.ReadAllBytesAsync(_path);
                _hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                text = System.Text.Encoding.UTF8.GetString(bytes, _hasBom ? 3 : 0, bytes.Length - (_hasBom ? 3 : 0));
            }
        }
        catch (IOException ex) { _status.Text = ex.Message; }
        _savedText = text;
        _doc = GitIgnoreDocument.Parse(text);
        if (_rawMode) _raw.Text = text;
        Rebuild();
        UpdateDirty();
        _status.Text = File.Exists(_path) ? "" : L("まだファイルがありません。パターンを追加して「適用」で作ります");
        _body.IsEnabled = true;
    }

    private async Task NewFileAsync()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L(".gitignore を作るフォルダ"), InitialDirectory = _repo.Root };
        if (dlg.ShowDialog(this) != true) return;
        var dir = Path.GetFullPath(dlg.FolderName);
        if (!IsUnder(dir, _repo.Root))
        {
            MessageDialog.Show(this, L("新しい .gitignore"), L("リポジトリの中のフォルダを選んでください。"));
            return;
        }
        var path = Path.Combine(dir, ".gitignore");
        if (!ConfirmLeave()) return;
        await LoadChoicesAsync(path);
    }

    // ================================================================== 一覧

    private void Rebuild(IEnumerable<GitIgnoreLine>? select = null)
    {
        var keep = (select ?? Selected()).ToHashSet();
        _countCells.Clear();
        _list.Items.Clear();
        _blocks.Clear();
        foreach (var unit in Units())
        {
            var line = unit[0];
            if (unit.Count > 1) _blocks[line] = unit;
            var item = new ListBoxItem { Content = RowFor(line), Tag = line, Padding = new Thickness(0) };
            _list.Items.Add(item);
            if (unit.Any(keep.Contains)) item.IsSelected = true;
        }
        if (_list.Items.Count == 0)
            _list.Items.Add(new ListBoxItem { Content = EmptyHint(), IsEnabled = false, Focusable = false });
        UpdateButtons();
        _ = CountMatchesAsync();
    }

    private FrameworkElement EmptyHint() => new TextBlock
    {
        Text = L("パターンがありません。「新規」で追加するか、ローカル変更の一覧・エクスプローラーからファイルやフォルダをここにドロップしてください。"),
        TextWrapping = TextWrapping.Wrap,
        Foreground = Res("TextDim"),
        Margin = new Thickness(12),
    };

    /// <summary>一覧の 1 行ずつの単位 (空行は飛ばす)。続けて書いた見出し・説明 (# の行) は 1 つにまとめる。</summary>
    private List<List<GitIgnoreLine>> Units() => UnitsOf(_doc.Lines);

    public static List<List<GitIgnoreLine>> UnitsOf(IEnumerable<GitIgnoreLine> lines)
    {
        var units = new List<List<GitIgnoreLine>>();
        GitIgnoreLine? prev = null;
        foreach (var line in lines)
        {
            if (line.Type == GitIgnoreLineType.Blank) { prev = line; continue; }
            if (line.Type == GitIgnoreLineType.Comment && prev?.Type == GitIgnoreLineType.Comment) units[^1].Add(line);
            else units.Add(new List<GitIgnoreLine> { line });
            prev = line;
        }
        return units;
    }

    /// <summary>行を含む一覧の単位 (複数行の見出しならその全部)。</summary>
    private List<GitIgnoreLine> BlockOf(GitIgnoreLine line) =>
        _blocks.TryGetValue(line, out var b) ? b : _blocks.Values.FirstOrDefault(v => v.Contains(line)) ?? new List<GitIgnoreLine> { line };

    private FrameworkElement RowFor(GitIgnoreLine line)
    {
        if (line.Type == GitIgnoreLineType.Comment)
        {
            var block = BlockOf(line);
            return new Border
            {
                Background = Res("Bg2"),
                Padding = new Thickness(10, 3, 10, 3),
                Child = new TextBlock
                {
                    Text = string.Join("\n", block.Select(l => l.Text)),
                    Foreground = Res("TextDim"),
                    FontSize = 11.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = string.Join("\n", block.Select(l => "# " + l.Text)),
                },
            };
        }
        var g = new Grid { Margin = new Thickness(6, 2, 8, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bool enabled = line.Type == GitIgnoreLineType.Rule;
        var check = new CheckBox { IsChecked = enabled, VerticalAlignment = VerticalAlignment.Center, Focusable = false, ToolTip = L("オフにすると行の先頭に # を付けて無効にします (行は残ります)") };
        check.Click += (_, _) => ToggleEnabled(new[] { line });
        g.Children.Add(check);
        var icon = KindIcon(line.Kind);
        Grid.SetColumn(icon, 1);
        g.Children.Add(icon);
        var text = new TextBlock
        {
            Text = line.Text,
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = enabled ? Res("Text") : Res("TextDim"),
            ToolTip = KindLabel(line.Kind) + "  " + line.Text,
        };
        if (!enabled) text.TextDecorations = TextDecorations.Strikethrough;
        Grid.SetColumn(text, 2);
        g.Children.Add(text);
        var count = new TextBlock { Foreground = Res("TextDim"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), MinWidth = 40, TextAlignment = TextAlignment.Right };
        if (line.Kind == GitIgnoreKind.Negate)
        {
            count.Text = L("除外");
            count.Foreground = Res("St.Added");
            count.ToolTip = L("! で始まるパターン: ほかのパターンで無視したファイルを、無視しないように戻します");
        }
        else if (enabled) _countCells[line] = count;
        Grid.SetColumn(count, 3);
        g.Children.Add(count);
        return g;
    }

    private static FrameworkElement KindIcon(GitIgnoreKind kind)
    {
        var (glyph, color) = kind switch
        {
            GitIgnoreKind.Folder => ("", "Text"),
            GitIgnoreKind.Extension => ("", "Accent"),
            GitIgnoreKind.Wildcard => ("", "Accent"),
            GitIgnoreKind.Negate => ("", "St.Added"),
            _ => ("", "TextDim"),
        };
        var tb = new TextBlock { Text = glyph, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = Res(color), ToolTip = KindLabel(kind) };
        tb.SetResourceReference(StyleProperty, "Icon");
        return tb;
    }

    public static string KindLabel(GitIgnoreKind kind) => kind switch
    {
        GitIgnoreKind.Folder => L("フォルダ"),
        GitIgnoreKind.Extension => L("拡張子"),
        GitIgnoreKind.Wildcard => L("ワイルドカード"),
        GitIgnoreKind.Negate => L("除外 (無視しない)"),
        _ => L("ファイル"),
    };

    /// <summary>選んだ行 (複数行の見出しはその全部の行)。</summary>
    private List<GitIgnoreLine> Selected() =>
        _list.SelectedItems.OfType<ListBoxItem>().Select(i => i.Tag).OfType<GitIgnoreLine>().SelectMany(BlockOf).ToList();

    private void SelectPatterns(IEnumerable<string> patterns)
    {
        var set = patterns.ToHashSet(StringComparer.Ordinal);
        var lines = _doc.Lines.Where(l => l.IsRule && set.Contains(l.Text)).ToList();
        if (lines.Count == 0) return;
        Rebuild(lines);
        if (_list.SelectedItem != null) _list.ScrollIntoView(_list.SelectedItem);
    }

    private void UpdateButtons()
    {
        bool any = Selected().Count > 0 && !_rawMode;
        foreach (var b in _listButtons) if (b.Tag is true) b.IsEnabled = any;
    }

    private void SideButton(Panel side, string text, string id, Func<Task> run, bool needsSelection = false)
    {
        var b = new Button { Content = text, Style = AppStyle("FlatButton"), HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6), Tag = needsSelection };
        AutomationProperties.SetAutomationId(b, id);
        b.Click += async (_, _) => await run();
        _listButtons.Add(b);
        side.Children.Add(b);
    }

    // ================================================================== 編集

    private void Changed(IEnumerable<GitIgnoreLine>? select = null)
    {
        Rebuild(select);
        UpdateDirty();
    }

    private string CurrentText() => _rawMode ? _raw.Text : _doc.Render();

    private bool IsDirty => CurrentText() != _savedText;

    private void UpdateDirty()
    {
        _apply.IsEnabled = IsDirty;
        Title = (IsDirty ? "● " : "") + L($".gitignore の編集 — {System.IO.Path.GetFileName(_repo.Root.TrimEnd('\\', '/'))}");
    }

    /// <summary>選んだ行の後ろ (なければ最後) に足す位置。</summary>
    private int InsertIndex()
    {
        var sel = Selected();
        if (sel.Count == 0) return _doc.Lines.Count;
        return sel.Select(l => _doc.Lines.IndexOf(l)).Max() + 1;
    }

    /// <summary>パターンを足す (すでにある有効なパターンは足さない)。足した行。</summary>
    private List<GitIgnoreLine> AddPatterns(IEnumerable<string> patterns)
    {
        var have = _doc.Lines.Where(l => l.Type == GitIgnoreLineType.Rule).Select(l => l.Text).ToHashSet(StringComparer.Ordinal);
        int at = InsertIndex();
        var added = new List<GitIgnoreLine>();
        foreach (var p in patterns)
        {
            if (string.IsNullOrWhiteSpace(p) || !have.Add(p)) continue;
            var line = new GitIgnoreLine { Type = GitIgnoreLineType.Rule, Text = p };
            _doc.Lines.Insert(at++, line);
            added.Add(line);
        }
        return added;
    }

    private async Task NewRuleAsync()
    {
        if (_rawMode) return;
        var p = await PatternDialog.AskAsync(this, _repo, _baseDir, L("パターンを追加"), "");
        if (p == null) return;
        var added = AddPatterns(new[] { p });
        if (added.Count == 0) { _status.Text = L($"{p} はすでにあります"); SelectPatterns(new[] { p }); return; }
        Changed(added);
    }

    private async Task EditSelectedAsync()
    {
        var line = Selected().FirstOrDefault();
        if (line == null || _rawMode) return;
        if (line.Type == GitIgnoreLineType.Comment)
        {
            EditHeading(BlockOf(line));
            return;
        }
        var p = await PatternDialog.AskAsync(this, _repo, _baseDir, L("パターンを編集"), line.Text);
        if (p == null || p == line.Text) return;
        line.Text = p;
        Changed(new[] { line });
    }

    /// <summary>見出し・説明 (続けて書いた # の行のまとまり) を、複数行のまま編集する。1 行ずつが # の行になる。</summary>
    private void EditHeading(List<GitIgnoreLine> block)
    {
        var d = new PromptDialog(this, L("見出しを編集"), "OK");
        var tb = d.AddTextBox(L("見出し・説明 (1 行ずつ # の行になります)"), string.Join(Environment.NewLine, block.Select(l => l.Text)), multiline: true);
        HeadingBoxStyle(tb);
        if (DialogTestHook is { } hook) { hook(d); return; }
        if (d.ShowDialog() != true) return;
        var lines = HeadingLines(tb.Text);
        int at = _doc.Lines.IndexOf(block[0]);
        foreach (var l in block) _doc.Lines.Remove(l);
        if (lines.Count == 0)
        {
            // すべて消したら見出しを削除する
            Changed(_doc.Lines.Skip(at).FirstOrDefault(l => l.Type != GitIgnoreLineType.Blank) is { } next ? new[] { next } : null);
            return;
        }
        var result = new List<GitIgnoreLine>();
        for (int i = 0; i < lines.Count; i++)
        {
            // 変えていない行は元の行 (## の数など) を残す
            var line = i < block.Count && block[i].Text == lines[i] ? block[i] : new GitIgnoreLine { Type = GitIgnoreLineType.Comment, Text = lines[i] };
            _doc.Lines.Insert(at + i, line);
            result.Add(line);
        }
        Changed(result);
    }

    /// <summary>複数行の入力を # の行の文に分ける (前後の空行は除く。先頭に書いた # は取る)。</summary>
    public static List<string> HeadingLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim().TrimStart('#').Trim()).ToList();
        while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines;
    }

    private static void HeadingBoxStyle(TextBox tb)
    {
        tb.TextWrapping = TextWrapping.NoWrap;
        tb.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        tb.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        tb.Height = 130;
        tb.MinWidth = 420;
        tb.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
    }

    private void DeleteSelected()
    {
        var sel = Selected();
        if (sel.Count == 0 || _rawMode) return;
        int first = sel.Select(l => _doc.Lines.IndexOf(l)).Min();
        foreach (var l in sel) _doc.Lines.Remove(l);
        var next = _doc.Lines.Skip(first).FirstOrDefault(l => l.Type != GitIgnoreLineType.Blank)
                   ?? _doc.Lines.LastOrDefault(l => l.Type != GitIgnoreLineType.Blank);
        Changed(next != null ? new[] { next } : null);
    }

    /// <summary>選んだ行を、表示している隣の行 (空行は飛ばす。複数行の見出しは 1 つ) と入れ替える。</summary>
    private void MoveSelected(int dir)
    {
        var selLines = Selected();
        if (selLines.Count == 0 || _rawMode) return;
        var units = Units();
        var sel = units.Where(u => u.Any(selLines.Contains)).ToList();
        // 動かす方向の端から順に
        foreach (var u in dir < 0 ? sel : Enumerable.Reverse(sel))
        {
            int ui = units.IndexOf(u), uj = ui + dir;
            if (uj < 0 || uj >= units.Count || sel.Contains(units[uj])) break;
            var (first, second) = dir < 0 ? (units[uj], u) : (u, units[uj]);
            // first と second を入れ替える (間の空行はそのまま)
            int start = _doc.Lines.IndexOf(first[0]);
            int gapStart = _doc.Lines.IndexOf(first[^1]) + 1, gapEnd = _doc.Lines.IndexOf(second[0]);
            var gap = _doc.Lines.GetRange(gapStart, gapEnd - gapStart);
            _doc.Lines.RemoveRange(start, _doc.Lines.IndexOf(second[^1]) + 1 - start);
            _doc.Lines.InsertRange(start, second.Concat(gap).Concat(first));
            (units[ui], units[uj]) = (units[uj], units[ui]);
        }
        Changed(selLines);
    }

    private void ToggleEnabled(IEnumerable<GitIgnoreLine> lines)
    {
        var list = lines.Where(l => l.IsRule).ToList();
        if (list.Count == 0) return;
        bool enable = list.Any(l => l.Type == GitIgnoreLineType.Disabled);
        foreach (var l in list) l.Type = enable ? GitIgnoreLineType.Rule : GitIgnoreLineType.Disabled;
        Changed(Selected());
    }

    private async Task AddHeadingAsync()
    {
        if (_rawMode) return;
        var d = new PromptDialog(this, L("見出しを追加"), L("追加"));
        var tb = d.AddTextBox(L("見出し・説明 (1 行ずつ # の行として書きます)"), "", L("例: ビルドの出力"), v => HeadingLines(v).Count == 0 ? L("見出しを入力してください。") : null, multiline: true);
        HeadingBoxStyle(tb);
        if (d.ShowDialog() != true) return;
        int at = InsertIndex();
        // 見出しの前は 1 行空ける (先頭以外)
        if (at > 0 && _doc.Lines[at - 1].Type != GitIgnoreLineType.Blank)
            _doc.Lines.Insert(at++, new GitIgnoreLine { Type = GitIgnoreLineType.Blank });
        var lines = HeadingLines(tb.Text).Select(t => new GitIgnoreLine { Type = GitIgnoreLineType.Comment, Text = t }).ToList();
        _doc.Lines.InsertRange(at, lines);
        Changed(lines);
    }

    private void SetRawMode(bool raw)
    {
        _rawMode = raw;
        _rawToggle.Content = raw ? L("一覧で編集") : L("テキストで編集");
        if (raw)
        {
            _raw.Text = _doc.Render();
            _raw.Visibility = Visibility.Visible;
            _list.Visibility = Visibility.Collapsed;
            _raw.Focus();
        }
        else
        {
            _doc = GitIgnoreDocument.Parse(_raw.Text);
            _raw.Visibility = Visibility.Collapsed;
            _list.Visibility = Visibility.Visible;
            Rebuild();
        }
        UpdateButtons();
        UpdateDirty();
    }

    // ================================================================== 参照・テンプレート

    private ContextMenu BrowseMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _listButtons.First(b => AutomationProperties.GetAutomationId(b) == "BrowseButton"), Placement = PlacementMode.Bottom };
        var files = new MenuItem { Header = L("ファイルを選ぶ…") };
        files.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = L("無視するファイル"), InitialDirectory = _baseDir, Multiselect = true };
            if (dlg.ShowDialog(this) == true) AddPaths(dlg.FileNames, Array.Empty<string>());
        };
        var folders = new MenuItem { Header = L("フォルダを選ぶ…") };
        folders.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = L("無視するフォルダ"), InitialDirectory = _baseDir, Multiselect = true };
            if (dlg.ShowDialog(this) == true) AddPaths(Array.Empty<string>(), dlg.FolderNames);
        };
        menu.Items.Add(files);
        menu.Items.Add(folders);
        return menu;
    }

    private ContextMenu TemplateMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _listButtons.First(b => AutomationProperties.GetAutomationId(b) == "TemplateButton"), Placement = PlacementMode.Bottom };
        var suggestions = GitignoreTemplates.Detect(_baseDir).Select(s => (s.Name, s.Path)).ToList();
        foreach (var (name, path) in suggestions.Concat(GitignoreTemplates.Globals.Where(g => !suggestions.Any(s => s.Path == g.Path))).Take(12))
        {
            var mi = new MenuItem { Header = name, ToolTip = L($"GitHub の公式テンプレート (github/gitignore の {path}) を追加します") };
            var p = path;
            mi.Click += async (_, _) => await AddTemplateAsync(name, p);
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var more = new MenuItem { Header = L("ほかのテンプレート…") };
        more.Click += async (_, _) => await ChooseTemplateAsync();
        menu.Items.Add(more);
        return menu;
    }

    private async Task ChooseTemplateAsync()
    {
        List<string> names;
        try { names = await GitignoreTemplates.ListAsync(); }
        catch (Exception ex) { MessageDialog.Show(this, L("テンプレート"), ex.Message); return; }
        var d = new PromptDialog(this, L("テンプレートを追加"), L("追加"));
        var combo = d.AddCombo(L("テンプレート (github/gitignore)"), names, names.FirstOrDefault());
        if (d.ShowDialog() != true || combo.SelectedItem is not string path) return;
        await AddTemplateAsync(Path.GetFileNameWithoutExtension(path), path);
    }

    private async Task AddTemplateAsync(string name, string path)
    {
        if (_rawMode) SetRawMode(false);
        string text;
        try { text = await GitignoreTemplates.FetchAsync(path); }
        catch (Exception ex) { MessageDialog.Show(this, L("テンプレート"), ex.Message); return; }
        var tpl = GitIgnoreDocument.Parse(text);
        var have = _doc.Lines.Where(l => l.Type == GitIgnoreLineType.Rule).Select(l => l.Text).ToHashSet(StringComparer.Ordinal);
        int at = _doc.Lines.Count;
        if (at > 0 && _doc.Lines[^1].Type != GitIgnoreLineType.Blank) _doc.Lines.Add(new GitIgnoreLine { Type = GitIgnoreLineType.Blank });
        var heading = new GitIgnoreLine { Type = GitIgnoreLineType.Comment, Text = $"{name} (github/gitignore)" };
        _doc.Lines.Add(heading);
        int added = 0;
        foreach (var l in tpl.Lines)
        {
            if (l.Type == GitIgnoreLineType.Rule && !have.Add(l.Text)) continue;
            if (l.Type == GitIgnoreLineType.Rule) added++;
            _doc.Lines.Add(new GitIgnoreLine { Type = l.Type, Text = l.Text });
        }
        _status.Text = L($"{name} のテンプレートから {added} 件のパターンを追加しました (「適用」で保存)");
        Changed(new[] { heading });
        _list.ScrollIntoView(_list.SelectedItem);
    }

    // ================================================================== ドロップ

    private void OnDragOver(object sender, DragEventArgs e)
    {
        bool ok = !_rawMode &&
                  (e.Data.GetDataPresent(RepoView.ChangeDragData.Format) || e.Data.GetDataPresent(DataFormats.FileDrop));
        e.Effects = ok ? (e.Data.GetDataPresent(RepoView.ChangeDragData.Format) ? DragDropEffects.Move : DragDropEffects.Link) : DragDropEffects.None;
        e.Handled = true;
        SetDropHighlight(ok);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
        if (_rawMode) return;
        e.Handled = true;
        if (e.Data.GetData(RepoView.ChangeDragData.Format) is RepoView.ChangeDragData d)
        {
            string Full(string rel) => Path.GetFullPath(Path.Combine(_repo.Root, rel.Replace('/', '\\')));
            AddPaths(d.Files.Select(f => Full(f.Path)), d.Folders.Select(Full));
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            AddPaths(paths.Where(File.Exists), paths.Where(Directory.Exists));
        }
        Activate();
    }

    /// <summary>フルパスのファイル・フォルダを、この .gitignore のフォルダからのパターンにして足す。</summary>
    public void AddPaths(IEnumerable<string> files, IEnumerable<string> folders)
    {
        var outside = 0;
        string? Rel(string full)
        {
            full = Path.GetFullPath(full).TrimEnd('\\');
            if (!IsUnder(full, _baseDir) || string.Equals(full, _baseDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) { outside++; return null; }
            return Path.GetRelativePath(_baseDir, full).Replace('\\', '/');
        }
        var dirRels = folders.Select(Rel).OfType<string>().ToList();
        var fileRels = files.Select(Rel).OfType<string>().ToList();
        var added = AddPatterns(GitIgnore.PatternsFor(dirRels, fileRels));
        _status.Text = (added.Count > 0 ? L($"{added.Count} 件のパターンを追加しました (「適用」で保存)") : L("追加するパターンはありません (すでにあります)"))
                       + (outside > 0 ? L($"。この .gitignore のフォルダの外の {outside} 件は追加していません") : "");
        if (added.Count > 0) Changed(added);
        if (_list.SelectedItem != null) _list.ScrollIntoView(_list.SelectedItem);
    }

    private void SetDropHighlight(bool on)
    {
        if (on) { _list.BorderBrush = Res("Accent"); _list.BorderThickness = new Thickness(2); }
        else { _list.BorderBrush = Res("BorderBrush"); _list.BorderThickness = new Thickness(1); }
    }

    // ================================================================== 一致するファイル

    private FrameworkElement BuildDetail()
    {
        var panel = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        _matchHeader.Foreground = Res("TextDim");
        _matchHeader.FontSize = 11.5;
        _matchHeader.Margin = new Thickness(0, 0, 0, 4);
        _matchHeader.Text = L("パターンを選ぶと、一致するファイルを表示します");
        DockPanel.SetDock(_matchHeader, Dock.Top);
        panel.Children.Add(_matchHeader);

        var stop = new Button { Content = L("追跡をやめる…"), Style = AppStyle("LinkButton"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(stop, "StopTrackingButton");
        stop.Click += async (_, _) => await StopTrackingSelectedAsync();
        DockPanel.SetDock(stop, Dock.Right);
        _trackedRow.Children.Add(stop);
        _trackedText.Foreground = Res("St.Modified");
        _trackedText.TextWrapping = TextWrapping.Wrap;
        _trackedRow.Children.Add(_trackedText);
        _trackedRow.Margin = new Thickness(0, 4, 0, 0);
        _trackedRow.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_trackedRow, Dock.Bottom);
        panel.Children.Add(_trackedRow);

        _matches.Height = 96;
        _matches.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
        _matches.FontSize = 11.5;
        _matches.Background = Res("Bg0");
        _matches.BorderBrush = Res("BorderBrush");
        _matches.BorderThickness = new Thickness(1);
        AutomationProperties.SetAutomationId(_matches, "MatchList");
        panel.Children.Add(_matches);
        return panel;
    }

    private async Task<(List<string> Untracked, List<string> Tracked)> MatchAsync(string pattern)
    {
        var key = _baseDir + "\n" + pattern;
        if (_matchCache.TryGetValue(key, out var m)) return m;
        m = await _repo.MatchPatternAsync(_baseDir, pattern);
        // 中身がすべて無視されたフォルダは親も出てくる ("build/" と "build/out/")。内側だけを残す
        m.Untracked = m.Untracked.Where(u => !(u.EndsWith('/') && m.Untracked.Any(o => o != u && o.StartsWith(u, StringComparison.Ordinal)))).ToList();
        _matchCache[key] = m;
        return m;
    }

    /// <summary>一覧の「一致」の数 (有効なパターンを上から順に、後ろで)。</summary>
    private async Task CountMatchesAsync()
    {
        _countCts?.Cancel();
        var cts = _countCts = new CancellationTokenSource();
        foreach (var (line, cell) in _countCells.ToList())
        {
            if (cts.IsCancelled()) return;
            var (u, t) = await MatchAsync(line.Text);
            if (cts.IsCancelled()) return;
            cell.Text = u.Count.ToString(CultureInfo.InvariantCulture);
            if (t.Count > 0)
            {
                cell.Text += " ⚠";
                cell.Foreground = Res("St.Modified");
                cell.ToolTip = L($"一致するファイルのうち {t.Count} 件は追跡中のため、無視されません");
            }
            else cell.ToolTip = L($"無視される未追跡のファイル・フォルダ: {u.Count} 件");
        }
    }

    private List<string> _selectedTracked = new();

    private async Task ShowDetailAsync()
    {
        var line = Selected().FirstOrDefault(l => l.IsRule);
        _matches.Items.Clear();
        _trackedRow.Visibility = Visibility.Collapsed;
        _selectedTracked = new();
        if (line == null) { _matchHeader.Text = L("パターンを選ぶと、一致するファイルを表示します"); return; }
        if (line.Kind == GitIgnoreKind.Negate) { _matchHeader.Text = L($"{line.Text} は「無視しない」パターンです (ほかのパターンで無視したものを戻します)"); return; }
        _matchHeader.Text = L($"{line.Text} に一致するファイルを調べています…");
        var (u, t) = await MatchAsync(line.Text);
        if (Selected().FirstOrDefault(l => l.IsRule) != line) return;
        _matchHeader.Text = L($"{line.Text} で無視される未追跡のファイル・フォルダ ({u.Count})");
        foreach (var p in u.Take(300)) _matches.Items.Add(p);
        if (u.Count > 300) _matches.Items.Add(L($"… ほか {u.Count - 300} 件"));
        if (t.Count > 0)
        {
            _selectedTracked = t;
            _trackedText.Text = L($"⚠ 一致するファイルのうち {t.Count} 件は追跡中のため、無視されません ({string.Join(", ", t.Take(3))}{(t.Count > 3 ? " …" : "")})");
            _trackedRow.Visibility = Visibility.Visible;
        }
    }

    private async Task StopTrackingSelectedAsync()
    {
        if (_selectedTracked.Count == 0) return;
        var rel = Path.GetRelativePath(_repo.Root, _baseDir).Replace('\\', '/');
        var paths = _selectedTracked.Select(p => rel == "." ? p : rel + "/" + p).ToList();
        var names = string.Join("\n", paths.Take(8).Select(p => L("・") + p)) + (paths.Count > 8 ? L($"\n… ほか {paths.Count - 8} 件") : "");
        if (!PromptDialog.Confirm(this, L("追跡をやめる"), L($"次のファイルをリポジトリから外します。作業フォルダのファイルは残り、次のコミットで「削除」として記録されます。\n\n{names}"), L("リポジトリから外す")))
            return;
        try { await _repo.RemoveCachedAsync(paths); }
        catch (GitException ex) { MessageDialog.Show(this, L("追跡をやめる"), ex.Message); return; }
        _matchCache.Clear();
        await _onApplied();
        Rebuild(Selected());
        await ShowDetailAsync();
    }

    // ================================================================== 適用・閉じる

    public async Task<bool> ApplyAsync()
    {
        if (!IsDirty) return true;
        var text = CurrentText();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await File.WriteAllTextAsync(_path, text, new System.Text.UTF8Encoding(_hasBom));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageDialog.Show(this, L("適用"), ex.Message);
            return false;
        }
        _savedText = text;
        if (_rawMode) _doc = GitIgnoreDocument.Parse(text);
        UpdateDirty();
        _status.Text = L($"{Path.GetRelativePath(_repo.Root, _path).Replace('\\', '/')} に書き込みました");
        if (_fileCombo.Items.Count > 0 && !_fileCombo.Items.OfType<ComboBoxItem>().Any(i => i.Tag is FileChoice c && string.Equals(c.FullPath, _path, StringComparison.OrdinalIgnoreCase)))
            await LoadChoicesAsync(_path);
        await _onApplied();
        return true;
    }

    private bool _closingConfirmed;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closingConfirmed || !IsDirty)
        {
            // タスクバーに出さない子ウィンドウを閉じると、Windows はメインウィンドウではなく
            // ほかのアプリを前に出すことがある (メインウィンドウが後ろに隠れて、最小化したように見える)。
            // 閉じる前にメインウィンドウを前に出しておく
            if (!e.Cancel && Owner is { IsVisible: true } owner)
            {
                if (owner.WindowState == WindowState.Minimized) owner.WindowState = WindowState.Normal;
                owner.Activate();
            }
            return;
        }
        e.Cancel = true;
        switch (AskUnsaved(L("閉じる"), L("適用して閉じる"), L("適用せずに閉じる")))
        {
            case UnsavedChoice.Apply:
                _ = ApplyThenCloseAsync();
                break;
            case UnsavedChoice.Discard:
                _closingConfirmed = true;
                Dispatcher.BeginInvoke(Close);
                break;
        }
    }

    private async Task ApplyThenCloseAsync()
    {
        if (!await ApplyAsync()) return;
        _closingConfirmed = true;
        Close();
    }

    /// <summary>ファイルを切り替える前の確認 (適用していない変更があれば)。続けてよければ true。</summary>
    private bool ConfirmLeave()
    {
        if (!IsDirty) return true;
        switch (AskUnsaved(L("ファイルを切り替える"), L("適用して切り替える"), L("適用せずに切り替える")))
        {
            case UnsavedChoice.Apply:
                // 書き込みは同期で待てないので、ここで直接書く
                try
                {
                    File.WriteAllText(_path, CurrentText(), new System.Text.UTF8Encoding(_hasBom));
                    _savedText = CurrentText();
                    _ = _onApplied();
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    MessageDialog.Show(this, L("適用"), ex.Message);
                    return false;
                }
            case UnsavedChoice.Discard:
                return true;
            default:
                return false;
        }
    }

    public enum UnsavedChoice { Apply, Discard, Cancel }

    /// <summary>テスト用: 確認ダイアログを表示する代わりに呼ぶ。</summary>
    public Action<PromptDialog>? DialogTestHook { get; set; }

    /// <summary>適用していない変更の確認 (適用して～ / 適用せずに～ / キャンセル)。</summary>
    private UnsavedChoice AskUnsaved(string title, string applyText, string discardText)
    {
        var d = new PromptDialog(this, title, applyText);
        d.AddText(L($"{Path.GetRelativePath(_repo.Root, _path).Replace('\\', '/')} への変更をまだ適用していません。"));
        var choice = UnsavedChoice.Cancel;
        if (d.OkButton.Parent is StackPanel sp)
        {
            var discard = new Button { Content = discardText, MinWidth = 88, Margin = new Thickness(8, 0, 0, 0), Style = AppStyle("FlatButton") };
            AutomationProperties.SetAutomationId(discard, "DiscardButton");
            discard.Click += (_, _) => { choice = UnsavedChoice.Discard; d.DialogResult = true; };
            sp.Children.Insert(1, discard);
        }
        d.OkButton.Click += (_, _) => { if (choice == UnsavedChoice.Cancel) choice = UnsavedChoice.Apply; };
        if (DialogTestHook is { } hook) { hook(d); return UnsavedChoice.Cancel; }
        return d.ShowDialog() == true ? choice : UnsavedChoice.Cancel;
    }

    /// <summary>ウィンドウに戻ってきたとき: 作業フォルダが変わっているかもしれないので一致を数え直す。ファイルがほかで変わっていれば読み直す。</summary>
    private async Task OnActivatedAsync()
    {
        if (_path.Length == 0) return;
        _matchCache.Clear();
        string disk = "";
        try { if (File.Exists(_path)) disk = System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(_path)).TrimStart('﻿'); }
        catch (IOException) { return; }
        if (disk != _savedText)
        {
            if (!IsDirty)
            {
                var sel = Selected().Where(l => l.IsRule).Select(l => l.Text).ToList();
                var c = _fileCombo.SelectedItem is ComboBoxItem { Tag: FileChoice fc } ? fc : null;
                if (c != null) await LoadFileAsync(c);
                SelectPatterns(sel);
                _status.Text = L("ほかで変更されたので読み直しました");
                return;
            }
            _status.Text = L("⚠ このファイルはほかでも変更されています。「適用」するとほかの変更は上書きされます");
        }
        _ = CountMatchesAsync();
        await ShowDetailAsync();
    }

    // ================================================================== 小物

    private static bool IsUnder(string path, string dir)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var d = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    private static Style AppStyle(string key) => (Style)Application.Current.FindResource(key);

    private static TextBlock Dim(string text, Thickness margin) =>
        new() { Text = text, Foreground = Res("TextDim"), VerticalAlignment = VerticalAlignment.Center, Margin = margin };

    // ---- テスト (スクリーンショット) 用
    public void SelectPatternsForTest(params string[] patterns) => SelectPatterns(patterns);

    /// <summary>テスト用: 先頭に複数行の見出しを足して選ぶ。edit なら見出しの編集ダイアログを開く (DialogTestHook に渡す)。</summary>
    public void AddHeadingForTest(bool edit, params string[] lines)
    {
        var added = lines.Select(t => new GitIgnoreLine { Type = GitIgnoreLineType.Comment, Text = t }).ToList();
        _doc.Lines.InsertRange(0, added);
        Changed(added);
        if (edit) EditHeading(BlockOf(added[0]));
    }
}

internal static class CtsExtensions
{
    public static bool IsCancelled(this CancellationTokenSource cts) => cts.IsCancellationRequested;
}
