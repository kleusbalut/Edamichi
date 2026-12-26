using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Edamichi.Git;

namespace Edamichi.Linux.Views;

/// <summary>
/// .gitignore のエディタ (Windows 版の GitIgnoreEditor に相当): パターンの一覧で追加・編集・無効化・並べ替えをし、
/// それぞれに一致するファイルの数と中身を確かめられる。「適用」で書き込む。テキストのままの編集もできる。
/// </summary>
public sealed class GitIgnoreWindow : Window
{
    private sealed record Choice(string Label, string Path, string BaseDir) { public override string ToString() => Label; }

    private readonly GitRepo _repo;
    private readonly Func<Task> _applied;
    private readonly ComboBox _file = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), Background = Palette.Bg0 };
    private readonly TextBox _raw = new() { AcceptsReturn = true, AcceptsTab = true, FontFamily = Palette.MonoFont, IsVisible = false, VerticalContentAlignment = VerticalAlignment.Top };
    private readonly TextBlock _status = Palette.Label("", 12, Palette.TextDim), _matchHeader = Palette.Label("", 11.5, Palette.TextDim), _trackedText = Palette.Label("", 12, Palette.StModified);
    private readonly ListBox _matches = new() { Height = 96, Background = Palette.Bg0, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), FontFamily = Palette.MonoFont, FontSize = 11.5 };
    private readonly DockPanel _trackedRow = new() { IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _apply;
    private readonly Button _rawToggle;
    private readonly List<Button> _needSelection = new(), _listOnly = new();
    private readonly DockPanel _body;

    private GitIgnoreDocument _doc = GitIgnoreDocument.Parse("");
    private string _path = "", _baseDir = "", _saved = "";
    private bool _bom, _rawMode, _switching, _closing;
    private List<string> _tracked = new();
    private int _counts;
    private readonly Dictionary<string, (List<string> Untracked, List<string> Tracked)> _cache = new();

    public GitIgnoreWindow(GitRepo repo, Func<Task> applied)
    {
        (_repo, _applied) = (repo, applied);
        (Width, Height, MinWidth, MinHeight) = (820, 620, 620, 440);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Bg1;
        FontFamily = Palette.UiFont;
        FontSize = 13;

        _apply = new Button { Content = L("適用"), MinWidth = 88, Classes = { "accent" }, IsEnabled = false, HorizontalContentAlignment = HorizontalAlignment.Center };
        _apply.Click += async (_, _) => await ApplyAsync();
        var close = new Button { Content = L("閉じる"), MinWidth = 88, Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();
        var footer = new Border
        {
            Background = Palette.Bg0, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 10), [DockPanel.DockProperty] = Dock.Bottom,
            Child = new DockPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, [DockPanel.DockProperty] = Dock.Right, Children = { _apply, close } }, _status } },
        };

        var newFile = Palette.SmallButton(L("新しい .gitignore…"), async () => await NewFileAsync(), L("サブフォルダに .gitignore を作ります (そのフォルダの中だけに効きます)"));
        newFile.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(newFile, Dock.Right);
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10), [DockPanel.DockProperty] = Dock.Top, Children = { newFile, _file } };

        var side = new StackPanel { Width = 150, Margin = new Thickness(10, 0, 0, 0), Spacing = 6, [DockPanel.DockProperty] = Dock.Right };
        Button Side(string text, Func<Task> run, bool selection = false, bool listOnly = true)
        {
            var b = new Button { Content = new TextBlock { Text = text }, HorizontalAlignment = HorizontalAlignment.Stretch };
            b.Click += async (_, _) => await run();
            side.Children.Add(b);
            if (selection) _needSelection.Add(b);
            else if (listOnly) _listOnly.Add(b);
            return b;
        }
        Task Do(Action a) { a(); return Task.CompletedTask; }
        Side(L("新規…"), NewRuleAsync);
        Side(L("編集…"), EditAsync, selection: true);
        Side(L("ファイルを選ぶ…"), () => BrowseAsync(folders: false));
        Side(L("フォルダを選ぶ…"), () => BrowseAsync(folders: true));
        Side(L("削除"), () => Do(DeleteSelected), selection: true);
        Side(L("上へ"), () => Do(() => MoveSelected(-1)), selection: true);
        Side(L("下へ"), () => Do(() => MoveSelected(1)), selection: true);
        Side(L("見出しを追加…"), () => EditHeadingAsync(null));
        Button template = null!;
        template = Side(L("テンプレート ▾"), () => Do(() => { var menu = TemplateMenu(); RepoView.LastMenu = menu; menu.Open(template); }));
        _rawToggle = Side(L("テキストで編集"), () => Do(() => SetRaw(!_rawMode)), listOnly: false);

        _list.ItemTemplate = new FuncDataTemplate<List<GitIgnoreLine>>((u, _) => u == null ? new Panel() : Row(u), supportsRecycling: false);
        _list.SelectionChanged += async (_, _) => { UpdateButtons(); await ShowDetailAsync(); };
        _list.DoubleTapped += async (_, _) => await EditAsync();
        _list.AddHandler(KeyDownEvent, async (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Delete || e.Key == Key.Back && MacIntegration.IsMac) { e.Handled = true; DeleteSelected(); }
            else if (e.Key == Key.Enter) { e.Handled = true; await EditAsync(); }
            else if (e.Key == Key.Space) { e.Handled = true; Toggle(Selected()); }
        }, RoutingStrategies.Tunnel);
        _raw.TextChanged += (_, _) => { if (_rawMode) UpdateDirty(); };

        var stop = Palette.LinkButton(L("追跡をやめる…"), async () => await StopTrackingAsync());
        DockPanel.SetDock(stop, Dock.Right);
        _trackedRow.Children.Add(stop);
        _trackedRow.Children.Add(_trackedText);
        _matches.ItemTemplate = new FuncDataTemplate<string>((s, _) => new TextBlock { Text = s, Margin = new Thickness(8, 1), Foreground = Palette.Text }, supportsRecycling: false);
        _matchHeader.Margin = new Thickness(0, 10, 0, 4);
        var detail = new StackPanel { [DockPanel.DockProperty] = Dock.Bottom, Children = { _matchHeader, _matches, _trackedRow } };

        _body = new DockPanel { Margin = new Thickness(14, 12, 14, 10), IsEnabled = false, Children = { top, detail, side, new Panel { Children = { _list, _raw } } } };
        Content = new DockPanel { Children = { footer, _body } };
        _file.SelectionChanged += async (_, e) => await OnFileChosenAsync(e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null);
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.S && e.KeyModifiers == (MacIntegration.IsMac ? KeyModifiers.Meta : KeyModifiers.Control)) { e.Handled = true; await ApplyAsync(); }
        };
        Activated += async (_, _) => await OnActivatedAsync();
        Closing += async (_, e) =>
        {
            if (_closing || !IsDirty) return;
            e.Cancel = true;
            // Edamichi ごと閉じるとき: ここで止めると本体も閉じないので、確認のあとに本体から閉じ直す
            if (e.CloseReason != WindowCloseReason.WindowClosing && Owner is MainWindow main) { await main.CloseAfterConfirmAsync(); return; }
            if (!await ConfirmLeaveAsync(L("閉じる"))) return;
            _closing = true;
            Close();
        };
        UpdateDirty();
    }

    // ---- ファイル

    /// <summary>ファイルの一覧を読み、path (ルートからのパス。null ならルートの .gitignore) を開く。select: 開いたあとに選ぶパターン。</summary>
    public async Task OpenAsync(string? path, IReadOnlyCollection<string>? select = null)
    {
        var target = Path.GetFullPath(Path.Combine(_repo.Root, path ?? ".gitignore"));
        if (_path.Length > 0 && target != _path && !await ConfirmLeaveAsync(L("ファイルを切り替える"))) return;
        await LoadChoicesAsync(target);
        if (select == null) return;
        Changed(_doc.Lines.Where(l => l.IsRule && select.Contains(l.Text)).ToList());
    }

    private async Task LoadChoicesAsync(string target)
    {
        var choices = new List<Choice> { new(L(".gitignore (ルート) ・リポジトリで共有"), Path.GetFullPath(Path.Combine(_repo.Root, ".gitignore")), _repo.Root) };
        foreach (var f in (await _repo.ListGitIgnoreFilesAsync()).Where(f => f != ".gitignore"))
        {
            var full = Path.GetFullPath(Path.Combine(_repo.Root, f));
            choices.Add(new Choice(f, full, Path.GetDirectoryName(full)!));
        }
        if (choices.All(c => c.Path != target) && Path.GetFileName(target) == ".gitignore")
            choices.Add(new Choice(Path.GetRelativePath(_repo.Root, target).Replace('\\', '/'), target, Path.GetDirectoryName(target)!));
        if (await _repo.GitPathAsync("info/exclude") is { } exclude) choices.Add(new Choice(L(".git/info/exclude ・自分だけ (共有されない)"), exclude, _repo.Root));
        _switching = true;
        _file.ItemsSource = choices;
        _file.SelectedIndex = Math.Max(0, choices.FindIndex(c => c.Path == target));
        _switching = false;
        await LoadAsync((Choice)_file.SelectedItem!);
    }

    private async Task OnFileChosenAsync(object? previous)
    {
        if (_switching || _file.SelectedItem is not Choice c || c.Path == _path) return;
        if (await ConfirmLeaveAsync(L("ファイルを切り替える"))) { await LoadAsync(c); return; }
        _switching = true;
        _file.SelectedItem = previous;
        _switching = false;
    }

    private async Task LoadAsync(Choice c)
    {
        (_path, _baseDir, _bom) = (c.Path, c.BaseDir, false);
        string text = "", note = "";
        try
        {
            if (File.Exists(_path)) text = ReadText(await File.ReadAllBytesAsync(_path), out _bom);
            else note = L("まだファイルがありません。パターンを追加して「適用」で作ります");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { note = ex.Message; }
        _saved = text;
        _doc = GitIgnoreDocument.Parse(text);
        if (_rawMode) _raw.Text = text;
        _cache.Clear();
        Changed();
        _status.Text = note;
        _body.IsEnabled = true;
    }

    private static string ReadText(byte[] bytes, out bool bom)
    {
        bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        return Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
    }

    private async Task NewFileAsync()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L(".gitignore を作るフォルダ"), SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(_repo.Root) });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } chosen) return;
        var dir = MacIntegration.GitPath(chosen, MacIntegration.IsMac);
        if (Relative(_repo.Root, dir) == null && Path.GetFullPath(dir) != Path.GetFullPath(_repo.Root))
        {
            await Dialog.ShowMessageAsync(this, L("新しい .gitignore"), Terms.T(L("リポジトリの中のフォルダを選んでください。")));
            return;
        }
        if (await ConfirmLeaveAsync(L("ファイルを切り替える"))) await LoadChoicesAsync(Path.GetFullPath(Path.Combine(dir, ".gitignore")));
    }

    /// <summary>ほかで変更されていたら読み直す (編集の途中なら知らせるだけ)。</summary>
    private async Task OnActivatedAsync()
    {
        if (_path.Length == 0 || !_body.IsEnabled) return;
        string disk;
        try { disk = File.Exists(_path) ? ReadText(await File.ReadAllBytesAsync(_path), out _) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (disk == _saved) return;
        if (IsDirty) { _status.Text = L("⚠ このファイルはほかでも変更されています。「適用」するとほかの変更は上書きされます"); return; }
        await LoadAsync((Choice)_file.SelectedItem!);
        _status.Text = L("ほかで変更されたので読み直しました");
    }

    // ---- 一覧

    private List<GitIgnoreLine> Selected() => _list.SelectedItems!.OfType<List<GitIgnoreLine>>().SelectMany(u => u).ToList();

    /// <summary>一覧を作り直す (select: 選んでおく行。null なら今の選択)。</summary>
    private void Changed(IReadOnlyCollection<GitIgnoreLine>? select = null)
    {
        var keep = (select ?? Selected()).ToHashSet();
        var units = GitIgnoreDocument.UnitsOf(_doc.Lines);
        _counts++;
        _list.ItemsSource = units;
        foreach (var u in units.Where(u => u.Any(keep.Contains))) _list.SelectedItems!.Add(u);
        if (_list.SelectedItem != null) _list.ScrollIntoView(_list.SelectedItem);
        UpdateButtons();
        UpdateDirty();
        _ = ShowDetailAsync();
    }

    private Control Row(List<GitIgnoreLine> unit)
    {
        var line = unit[0];
        if (line.Type == GitIgnoreLineType.Comment)
            return new Border { Background = Palette.Bg2, Padding = new Thickness(10, 3), Child = Palette.Label(string.Join("\n", unit.Select(l => l.Text)), 11.5, Palette.TextDim) };
        bool on = line.Type == GitIgnoreLineType.Rule;
        var check = new CheckBox { IsChecked = on, Focusable = false, MinWidth = 0, MinHeight = 0, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        check.Click += (_, _) => Toggle(unit);
        ToolTip.SetTip(check, L("オフにすると行の先頭に # を付けて無効にします (行は残ります)"));
        var kind = Palette.Label(GitIgnore.KindLabel(line.Kind), 11, line.Kind == GitIgnoreKind.Negate ? Palette.StAdded : Palette.TextDim);
        kind.Width = 110;
        var count = Palette.Label("", 11.5, Palette.TextDim);
        count.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(count, Dock.Right);
        DockPanel.SetDock(kind, Dock.Right);
        DockPanel.SetDock(check, Dock.Left);
        if (on && line.Kind != GitIgnoreKind.Negate) _ = CountAsync(line.Text, count, _counts);
        var text = Palette.Label(line.Text, 12.5, on ? Palette.Text : Palette.TextDim);
        text.FontFamily = Palette.MonoFont;
        if (!on) text.TextDecorations = TextDecorations.Strikethrough;
        return new DockPanel { Margin = new Thickness(8, 3), Background = Brushes.Transparent, Children = { check, count, kind, text } };
    }

    private async Task CountAsync(string pattern, TextBlock cell, int version)
    {
        var (untracked, tracked) = await MatchAsync(pattern);
        if (version != _counts) return;
        cell.Text = untracked.Count.ToString(CultureInfo.InvariantCulture) + (tracked.Count > 0 ? " ⚠" : "");
        if (tracked.Count > 0) cell.Foreground = Palette.StModified;
        ToolTip.SetTip(cell, Terms.T(tracked.Count > 0 ? L($"一致するファイルのうち {tracked.Count} 件は追跡中のため、無視されません") : L($"無視される未追跡のファイル・フォルダ: {untracked.Count} 件")));
    }

    private void UpdateButtons()
    {
        bool any = !_rawMode && _list.SelectedItems!.Count > 0;
        foreach (var b in _needSelection) b.IsEnabled = any;
        foreach (var b in _listOnly) b.IsEnabled = !_rawMode;
    }

    // ---- 編集

    private string CurrentText() => _rawMode ? _raw.Text ?? "" : _doc.Render();
    private bool IsDirty => _path.Length > 0 && CurrentText() != _saved;

    private void UpdateDirty()
    {
        _apply.IsEnabled = IsDirty;
        Title = (IsDirty ? "● " : "") + L($".gitignore の編集 — {_repo.Name}");
    }

    private int InsertIndex() => Selected() is { Count: > 0 } sel ? sel.Max(_doc.Lines.IndexOf) + 1 : _doc.Lines.Count;

    private async Task NewRuleAsync()
    {
        if (await AskPatternAsync(L("パターンを追加"), "") is not { } p) return;
        var added = _doc.AddPatterns(InsertIndex(), new[] { p });
        Changed(added.Count > 0 ? added : _doc.Lines.Where(l => l.Text == p).ToList());
        if (added.Count == 0) _status.Text = L($"{p} はすでにあります");
    }

    private async Task EditAsync()
    {
        if (_list.SelectedItem is not List<GitIgnoreLine> unit) return;
        if (unit[0].Type == GitIgnoreLineType.Comment) { await EditHeadingAsync(unit); return; }
        if (await AskPatternAsync(L("パターンを編集"), unit[0].Text) is not { } p || p == unit[0].Text) return;
        unit[0].Text = p;
        Changed(unit);
    }

    /// <summary>見出し・説明 (続けて書いた # の行のまとまり) を足す (unit = null) / 編集する。1 行ずつが # の行になる。</summary>
    private async Task EditHeadingAsync(List<GitIgnoreLine>? unit)
    {
        var d = new Dialog(unit == null ? L("見出しを追加") : L("見出しを編集"), unit == null ? L("追加") : "OK");
        var box = d.AddTextBox(L("見出し・説明 (1 行ずつ # の行になります)"), string.Join("\n", unit?.Select(l => l.Text) ?? Array.Empty<string>()), L("例: ビルドの出力"),
            v => unit == null && GitIgnoreDocument.HeadingLines(v).Count == 0 ? L("見出しを入力してください。") : null, multiline: true);
        if (!await d.ShowAsync(this)) return;
        var lines = GitIgnoreDocument.HeadingLines(box.Text ?? "");
        int at = unit != null ? _doc.Lines.IndexOf(unit[0]) : InsertIndex();
        if (unit != null) foreach (var l in unit) _doc.Lines.Remove(l);
        // 見出しの前は 1 行空ける (先頭以外)
        else if (at > 0 && _doc.Lines[at - 1].Type != GitIgnoreLineType.Blank) _doc.Lines.Insert(at++, new GitIgnoreLine { Type = GitIgnoreLineType.Blank });
        // 変えていない行は元の行 (## の数など) を残す
        var result = lines.Select((t, i) => unit != null && i < unit.Count && unit[i].Text == t ? unit[i] : new GitIgnoreLine { Type = GitIgnoreLineType.Comment, Text = t }).ToList();
        _doc.Lines.InsertRange(at, result);
        Changed(result);
    }

    private void DeleteSelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        int first = sel.Min(_doc.Lines.IndexOf);
        foreach (var l in sel) _doc.Lines.Remove(l);
        var next = _doc.Lines.Skip(first).FirstOrDefault(l => l.Type != GitIgnoreLineType.Blank) ?? _doc.Lines.LastOrDefault(l => l.Type != GitIgnoreLineType.Blank);
        Changed(next != null ? new[] { next } : Array.Empty<GitIgnoreLine>());
    }

    private void MoveSelected(int dir)
    {
        var sel = Selected();
        _doc.Move(sel, dir);
        Changed(sel);
    }

    private void Toggle(IEnumerable<GitIgnoreLine> lines)
    {
        var rules = lines.Where(l => l.IsRule).ToList();
        if (rules.Count == 0) return;
        bool enable = rules.Any(l => l.Type == GitIgnoreLineType.Disabled);
        foreach (var l in rules) l.Type = enable ? GitIgnoreLineType.Rule : GitIgnoreLineType.Disabled;
        Changed();
    }

    private void SetRaw(bool raw)
    {
        if (raw) _raw.Text = _doc.Render();
        else _doc = GitIgnoreDocument.Parse(_raw.Text ?? "");
        _rawMode = raw;
        (_raw.IsVisible, _list.IsVisible) = (raw, !raw);
        ((TextBlock)_rawToggle.Content!).Text = raw ? L("一覧で編集") : L("テキストで編集");
        Changed();
    }

    private async Task BrowseAsync(bool folders)
    {
        var start = await StorageProvider.TryGetFolderFromPathAsync(_baseDir);
        IEnumerable<IStorageItem> picked = folders
            ? await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L("無視するフォルダ"), AllowMultiple = true, SuggestedStartLocation = start })
            : await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L("無視するファイル"), AllowMultiple = true, SuggestedStartLocation = start });
        AddPaths(picked.Select(p => p.TryGetLocalPath()).OfType<string>());
    }

    /// <summary>フルパスのファイル・フォルダを、この .gitignore のフォルダからのパターンにして足す。</summary>
    internal void AddPaths(IEnumerable<string> paths)
    {
        var all = paths.Select(p => (Dir: Directory.Exists(p), Rel: Relative(_baseDir, p))).ToList();
        int outside = all.Count(p => p.Rel == null);
        var added = _doc.AddPatterns(InsertIndex(), GitIgnore.PatternsFor(all.Where(p => p.Dir).Select(p => p.Rel).OfType<string>(), all.Where(p => !p.Dir).Select(p => p.Rel).OfType<string>()));
        if (added.Count > 0) Changed(added);
        if (all.Count > 0)
            _status.Text = (added.Count > 0 ? L($"{added.Count} 件のパターンを追加しました (「適用」で保存)") : L("追加するパターンはありません (すでにあります)"))
                + (outside > 0 ? L($"。この .gitignore のフォルダの外の {outside} 件は追加していません") : "");
    }

    /// <summary>dir からの相対パス ("/" 区切り)。dir の外か dir そのものなら null。</summary>
    private static string? Relative(string dir, string path)
    {
        // git はリンクをたどったパスを返すので、リンクを通って選んだもの (macOS の /var → /private/var など) は、たどってから比べる
        path = Path.GetFullPath(path);
        return RelativeCore(dir, path) ?? RelativeCore(Path.GetDirectoryName(RealPath(Path.Combine(dir, ".git")))!, RealPath(path));
    }

    /// <summary>途中のフォルダのシンボリックリンクをたどったパス (最後の名前がリンクなら、それはそのまま。リンク自体を無視するパターンにするため)。</summary>
    private static string RealPath(string path)
    {
        if (Path.GetDirectoryName(path) is not { } parent) return path;
        var folder = new DirectoryInfo(RealPath(parent));
        try
        {
            if (folder.ResolveLinkTarget(returnFinalTarget: true) is { } target) folder = new DirectoryInfo(RealPath(target.FullName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* たどれなければ、そのまま比べる */ }
        return Path.Combine(folder.FullName, Path.GetFileName(path));
    }

    private static string? RelativeCore(string dir, string path)
    {
        (dir, path) = (MacIntegration.GitPath(dir, MacIntegration.IsMac), MacIntegration.GitPath(path, MacIntegration.IsMac));
        var rel = Path.GetRelativePath(dir, path).Replace('\\', '/').TrimEnd('/');
        return rel is "." or ".." || rel.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? null : rel;
    }

    private ContextMenu TemplateMenu()
    {
        var found = GitignoreTemplates.Detect(_baseDir).Select(s => (s.Name, s.Path)).ToList();
        var items = found.Concat(GitignoreTemplates.Globals.Where(g => found.All(f => f.Path != g.Path))).Take(12)
            .Select(t => (Control)RepoView.Item(t.Name, () => AddTemplateAsync(t.Name, t.Path))).ToList();
        items.Add(new Separator());
        items.Add(RepoView.Item(L("ほかのテンプレート…"), async () =>
        {
            List<string> names;
            try { names = await GitignoreTemplates.ListAsync(); }
            catch (Exception ex) { await Dialog.ShowMessageAsync(this, L("テンプレート"), ex.Message); return; }
            var d = new Dialog(L("テンプレートを追加"), L("追加"));
            var combo = d.AddCombo(L("テンプレート (github/gitignore)"), names, names.FirstOrDefault());
            if (await d.ShowAsync(this) && combo.SelectedItem is string path) await AddTemplateAsync(Path.GetFileNameWithoutExtension(path), path);
        }));
        return RepoView.Menu(items.ToArray());
    }

    private async Task AddTemplateAsync(string name, string path)
    {
        string text;
        try { text = await GitignoreTemplates.FetchAsync(path); }
        catch (Exception ex) { await Dialog.ShowMessageAsync(this, L("テンプレート"), ex.Message); return; }
        var (heading, added) = _doc.AddTemplate(name, text);
        Changed(new[] { heading });
        _status.Text = L($"{name} のテンプレートから {added} 件のパターンを追加しました (「適用」で保存)");
    }

    // ---- パターンの入力 (パスを入れると、フォルダの中身を候補に出す)

    private async Task<string?> AskPatternAsync(string title, string initial)
    {
        bool negate = initial.StartsWith('!');
        var d = new Dialog(title, initial.Length == 0 ? L("追加") : "OK", 540);
        var box = d.AddTextBox(L("パターン (この .gitignore のフォルダからのパス)"), negate ? initial[1..] : initial, L("例: /build/  *.log  /secret.txt"), v => v.Trim().Length == 0 ? L("パターンを入力してください。") : null);
        box.FontFamily = Palette.MonoFont;
        var candidates = d.Add(new ListBox { MaxHeight = 160, IsVisible = false, Margin = new Thickness(0, -6, 0, 10), Background = Palette.Bg0, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1) });
        candidates.ItemTemplate = new FuncDataTemplate<PathCandidate>((c, _) => c == null ? new Panel() : new DockPanel
        {
            Margin = new Thickness(8, 2), Children = { new TextBlock { Text = c.Ignored ? L("無視済み") : "", FontSize = 11, Foreground = Palette.TextDim, [DockPanel.DockProperty] = Dock.Right }, Palette.Label(c.Name + (c.IsDir ? "/" : ""), 12.5, c.Ignored ? Palette.TextDim : Palette.Text) },
        }, supportsRecycling: false);
        var kind = d.AddText("", dim: true);
        var neg = d.AddCheckBox(L("無視しない (先頭に ! を付けて、ほかのパターンで無視したものを戻す)"), negate);
        d.AddText(Terms.T(L("先頭の / で、この .gitignore のフォルダの直下に限ります (付けないと、どの階層でも一致します)。末尾の / はフォルダだけに一致します。* は任意の文字、** は任意の階層です。")), dim: true);
        string Pattern()
        {
            var p = box.Text?.Trim() ?? "";
            return (neg.IsChecked == true ? "!" : "") + (p.StartsWith('!') ? p[1..] : p);
        }
        int version = 0;
        async Task RefreshAsync()
        {
            kind.Text = L($"種類: {GitIgnore.KindLabel(GitIgnore.KindOf(Pattern()))}");
            int v = ++version;
            var found = await PathCandidate.FindAsync(_repo, _baseDir, box.Text ?? "");
            if (v != version) return;
            candidates.ItemsSource = found;
            candidates.IsVisible = found.Count > 0;
        }
        void Take(PathCandidate c)
        {
            box.Text = PathCandidate.Complete(box.Text ?? "", c);
            box.CaretIndex = box.Text.Length;
            box.Focus();
        }
        box.TextChanged += async (_, _) => await RefreshAsync();
        neg.IsCheckedChanged += async (_, _) => await RefreshAsync();
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!candidates.IsVisible || candidates.ItemCount == 0) return;
            if (e.Key is Key.Down or Key.Up)
            {
                e.Handled = true;
                candidates.SelectedIndex = Math.Clamp(candidates.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, candidates.ItemCount - 1);
                candidates.ScrollIntoView(candidates.SelectedIndex);
            }
            // 候補を選んでいるときだけ Enter で確定する (選んでいなければ OK)
            else if (e.Key == Key.Tab || e.Key == Key.Enter && candidates.SelectedItem != null)
            {
                e.Handled = true;
                Take((PathCandidate)(candidates.SelectedItem ?? candidates.Items[0]!));
            }
        }, RoutingStrategies.Tunnel);
        candidates.Tapped += (_, _) => { if (candidates.SelectedItem is PathCandidate c) Take(c); };
        await RefreshAsync();
        return await d.ShowAsync(this) ? Pattern() : null;
    }

    // ---- 一致するファイル

    private async Task<(List<string> Untracked, List<string> Tracked)> MatchAsync(string pattern)
    {
        if (_cache.TryGetValue(pattern, out var hit)) return hit;
        var dir = _baseDir;
        var m = await _repo.MatchPatternAsync(dir, pattern);
        // 中身がすべて無視されたフォルダは親も出てくる ("build/" と "build/out/")。内側だけを残す
        m.Untracked = m.Untracked.Where(u => !(u.EndsWith('/') && m.Untracked.Any(o => o != u && o.StartsWith(u, StringComparison.Ordinal)))).ToList();
        if (dir == _baseDir) _cache[pattern] = m;
        return m;
    }

    private async Task ShowDetailAsync()
    {
        var line = _rawMode ? null : Selected().FirstOrDefault(l => l.IsRule);
        _matches.ItemsSource = null;
        _trackedRow.IsVisible = false;
        _tracked = new();
        if (line == null) { _matchHeader.Text = L("パターンを選ぶと、一致するファイルを表示します"); return; }
        if (line.Kind == GitIgnoreKind.Negate) { _matchHeader.Text = L($"{line.Text} は「無視しない」パターンです (ほかのパターンで無視したものを戻します)"); return; }
        var (untracked, tracked) = await MatchAsync(line.Text);
        if (Selected().FirstOrDefault(l => l.IsRule) != line) return;
        _matchHeader.Text = Terms.T(L($"{line.Text} で無視される未追跡のファイル・フォルダ ({untracked.Count})"));
        _matches.ItemsSource = untracked.Take(300).Concat(untracked.Count > 300 ? new[] { L($"… ほか {untracked.Count - 300} 件") } : Array.Empty<string>()).ToList();
        if (tracked.Count == 0) return;
        _tracked = tracked;
        _trackedText.Text = Terms.T(L($"⚠ 一致するファイルのうち {tracked.Count} 件は追跡中のため、無視されません ({string.Join(", ", tracked.Take(3))}{(tracked.Count > 3 ? " …" : "")})"));
        _trackedRow.IsVisible = true;
    }

    private async Task StopTrackingAsync()
    {
        var rel = Path.GetRelativePath(_repo.Root, _baseDir).Replace('\\', '/');
        var paths = _tracked.Select(p => rel == "." ? p : rel + "/" + p).ToList();
        if (paths.Count == 0) return;
        var names = string.Join("\n", paths.Take(8).Select(p => L("・") + p)) + (paths.Count > 8 ? L($"\n… ほか {paths.Count - 8} 件") : "");
        if (!await Dialog.ConfirmAsync(this, L("追跡をやめる"), L($"次のファイルをリポジトリから外します。作業フォルダのファイルは残り、次のコミットで「削除」として記録されます。\n\n{names}"), L("リポジトリから外す"))) return;
        try { await _repo.RemoveCachedAsync(paths); }
        catch (GitException ex) { await Dialog.ShowMessageAsync(this, L("追跡をやめる"), ex.Message); return; }
        _cache.Clear();
        await _applied();
        Changed();
    }

    // ---- 適用・閉じる

    internal async Task<bool> ApplyAsync()
    {
        if (!IsDirty) return true;
        var text = CurrentText();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await File.WriteAllTextAsync(_path, text, new UTF8Encoding(_bom));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialog.ShowMessageAsync(this, L("適用"), ex.Message);
            return false;
        }
        _saved = text;
        if (_rawMode) _doc = GitIgnoreDocument.Parse(text);
        _cache.Clear();
        UpdateDirty();
        _status.Text = L($"{Path.GetRelativePath(_repo.Root, _path).Replace('\\', '/')} に書き込みました");
        await _applied();
        return true;
    }

    /// <summary>Edamichi ごと閉じる前の確認。閉じてよければ true (まだ閉じない)。</summary>
    internal async Task<bool> ConfirmCloseAsync()
    {
        if (IsDirty) Activate();
        return await ConfirmLeaveAsync(L("閉じる"));
    }

    /// <summary>確認は済んだので、次は聞かずに閉じる。</summary>
    internal void AllowClose() => _closing = true;

    /// <summary>適用していない変更があれば、どうするかを聞く。進んでよければ true。</summary>
    private async Task<bool> ConfirmLeaveAsync(string title)
    {
        if (!IsDirty) return true;
        var d = new Dialog(title, L("適用する"));
        d.AddText(L("適用していない変更があります。"));
        bool discard = false;
        d.AddFooterButton(L("適用しない"), () => { discard = true; d.Close(true); });
        return await d.ShowAsync(this) && (discard || await ApplyAsync());
    }
}
