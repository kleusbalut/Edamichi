using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Git;

namespace Edamichi.Linux.Views;

/// <summary>
/// 「新しいタブ」のリポジトリのフォルダ: 登録したフォルダの中の Git リポジトリを、階層のまま一覧して開く。
/// 前回見つけたものをすぐ出し、裏で探し直して更新する。
/// </summary>
public sealed class RepoFoldersPanel : DockPanel
{
    private readonly Settings _settings;
    private readonly TextBox _filter = new() { PlaceholderText = L("リポジトリを絞り込む") };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Single };
    private readonly TextBlock _status = new() { Foreground = Palette.TextDim, FontSize = 11.5, Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _empty = new() { Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 10) };
    private readonly HashSet<string> _collapsed = new();
    private Task? _scan;
    private bool _scanned;

    public event Func<string, Task>? OpenRequested;
    public event Func<Task>? AddRequested;
    public event Func<string, Task>? RevealRequested;

    public RepoFoldersPanel(Settings settings)
    {
        _settings = settings;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var add = Palette.SmallButton(L("追加…"), () => _ = AddRequested?.Invoke(), L("Git リポジトリが入っているフォルダを追加します"));
        var rescan = Palette.SmallButton(L("探し直す"), () => _ = ScanAsync());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { rescan, add } };
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        head.Children.Add(Palette.Label(Terms.T(L("リポジトリのフォルダ")), 13, Palette.Text, FontWeight.SemiBold));
        void Top(Control c, Dock dock = Dock.Top) { DockPanel.SetDock(c, dock); Children.Add(c); }
        Top(head);
        Top(_filter);
        Top(_status, Dock.Bottom);
        Children.Add(new Panel { Margin = new Thickness(0, 6, 0, 0), Children = { _list, _empty } });
        _list.ItemTemplate = new FuncDataTemplate<RepoFolderEntry>((n, _) => n == null ? new Panel() : Row(n), supportsRecycling: false);
        _filter.TextChanged += (_, _) => Rebuild();
        _filter.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape && _filter.Text?.Length > 0) { e.Handled = true; _filter.Text = ""; }
            else if (e.Key == Key.Down && _list.ItemCount > 0) { e.Handled = true; _list.SelectedIndex = 0; _list.ContainerFromIndex(0)?.Focus(); }
            // Enter で、絞り込みで最初に見つかったリポジトリを開く
            else if (e.Key == Key.Enter && _list.Items.OfType<RepoFolderEntry>().FirstOrDefault(n => n.IsRepo) is { } first) { e.Handled = true; await Open(first); }
        };
        _list.DoubleTapped += async (_, _) => { if (_list.SelectedItem is RepoFolderEntry n) await Activate(n); };
        _list.AddHandler(KeyDownEvent, async (_, e) => { if (e.Key == Key.Enter && _list.SelectedItem is RepoFolderEntry n) { e.Handled = true; await Activate(n); } }, RoutingStrategies.Tunnel);
        Rebuild();
    }

    internal bool IsScanning => _scan is { IsCompleted: false };
    internal IEnumerable<RepoFolderEntry> Rows => _list.Items.OfType<RepoFolderEntry>();
    internal TextBox Filter => _filter;

    private Task Open(RepoFolderEntry n) => OpenRequested?.Invoke(n.Path) ?? Task.CompletedTask;

    private Task Activate(RepoFolderEntry n)
    {
        if (n.IsRepo) return Open(n);
        Toggle(n);
        return Task.CompletedTask;
    }

    private void Toggle(RepoFolderEntry n)
    {
        if (!_collapsed.Remove(n.Path)) _collapsed.Add(n.Path);
        Rebuild();
    }

    /// <summary>表示したとき: 起動して最初なら、裏で探し直す。</summary>
    public void Shown()
    {
        Rebuild();
        if (!_scanned) _ = ScanAsync();
    }

    /// <summary>登録したフォルダの中を探し直す。</summary>
    public Task ScanAsync() => _scan is { IsCompleted: false } ? _scan : _scan = ScanCoreAsync();

    private async Task ScanCoreAsync()
    {
        _scanned = true;
        if (_settings.RepoFolders.Count > 0)
        {
            _status.Text = Terms.T(L("フォルダの中のリポジトリを探しています…"));
            foreach (var f in _settings.RepoFolders.ToList()) _settings.RepoFolderCache[f] = await RepoScanner.ScanAsync(f);
            foreach (var k in _settings.RepoFolderCache.Keys.Where(k => !_settings.RepoFolders.Contains(k)).ToList()) _settings.RepoFolderCache.Remove(k);
            _settings.Save();
        }
        _scan = null;
        Rebuild();
    }

    /// <summary>見つけてあるリポジトリ (クイック起動用)。</summary>
    public IEnumerable<string> Repos() => _settings.RepoFolders.SelectMany(f => _settings.RepoFolderCache.GetValueOrDefault(f) ?? new()).Distinct();

    public void Rebuild()
    {
        var filter = _filter.Text?.Trim() ?? "";
        var rows = new List<RepoFolderEntry>();
        void Add(RepoFolderEntry n)
        {
            rows.Add(n);
            if (filter.Length > 0 || !_collapsed.Contains(n.Path)) foreach (var c in n.Children) Add(c);
        }
        foreach (var f in _settings.RepoFolders)
        {
            var root = RepoFolderEntry.Build(f, _settings.RepoFolderCache.GetValueOrDefault(f) ?? new(), filter);
            if (filter.Length == 0 || root.Children.Count > 0 || root.IsRepo && root.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) Add(root);
        }
        _list.ItemsSource = rows;
        bool none = _settings.RepoFolders.Count == 0;
        _empty.IsVisible = rows.Count == 0;
        _empty.Text = none
            ? Terms.T(L("Git リポジトリをまとめて置いているフォルダを追加すると、その中のリポジトリをここから探して開けます。フォルダはいくつでも追加できます。"))
            : Terms.T(L($"「{filter}」に一致するリポジトリはありません"));
        _filter.IsVisible = !none;
        if (!IsScanning) _status.Text = none ? "" : Terms.T(L($"{_settings.RepoFolders.Count} 個のフォルダに {Repos().Count()} 個のリポジトリ ・ ダブルクリックか Enter で開く"));
    }

    private Control Row(RepoFolderEntry n)
    {
        var row = new DockPanel { Height = 27, Margin = new Thickness(6 + n.Depth * 16, 0, 6, 0), Background = Brushes.Transparent };
        if (!n.IsRepo)
        {
            var arrow = new Border { Width = 14, Height = 27, Background = Brushes.Transparent, Child = Icons.Create(_collapsed.Contains(n.Path) ? "right" : "down", 8, Palette.TextDim) };
            arrow.PointerPressed += (_, e) => { e.Handled = true; Toggle(n); };
            row.Children.Add(arrow);
        }
        row.Children.Add(new Border { Width = 22, Child = Icons.Create(n.IsRepo ? "branch" : "open", 12, n.IsRepo ? Palette.StAdded : Palette.TextDim) });
        if (n.Desc.Length > 0 && n.Desc != n.Path)
        {
            var desc = Palette.Label(n.Desc, 11.5, Palette.TextDim);
            desc.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(desc, Dock.Right);
            row.Children.Add(desc);
        }
        row.Children.Add(Palette.Label(n.Name, 13, Palette.Text, n.IsRepo || n.IsRoot ? FontWeight.SemiBold : FontWeight.Normal));
        ToolTip.SetTip(row, n.Path);
        RepoView.LazyMenu(row, () =>
        {
            var items = new List<Control>();
            if (n.IsRepo) items.Add(RepoView.Item(L("リポジトリを開く"), () => Open(n)));
            items.Add(RepoView.Item(FileManager, () => RevealRequested?.Invoke(n.Path) ?? Task.CompletedTask));
            items.Add(RepoView.Item(L("パスをコピー"), async () => { if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, n.Path); }));
            if (n.IsRoot)
            {
                items.Add(new Separator());
                items.Add(RepoView.Item(L("探し直す"), ScanAsync));
                items.Add(RepoView.Item(L("このフォルダを一覧から外す (フォルダは消えません)"), () =>
                {
                    _settings.RepoFolders.Remove(_settings.RepoFolders.FirstOrDefault(f => f.TrimEnd('/', '\\') == n.Path) ?? n.Path);
                    _settings.Save();
                    return ScanAsync();
                }));
            }
            return RepoView.Menu(items.ToArray());
        });
        return row;
    }

    /// <summary>「Finder で開く」「ファイルマネージャーで開く」。</summary>
    public static string FileManager => MacIntegration.IsMac ? L("Finder で開く") : L("ファイルマネージャーで開く");
}
