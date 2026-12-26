using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Views;

namespace Edamichi.Linux.Views;

/// <summary>
/// クイック起動: ブランチ・操作・コマンド・コミットなどを 1 つの入力欄で検索して実行する (ウィンドウの上に重ねて出す)。
/// 検索は Core の QuickSearch。QuickItem.Glyph には Icons の名前を入れる。
/// </summary>
public sealed class QuickLaunchPanel : Panel
{
    private readonly TextBox _query = new() { PlaceholderText = L("ブランチ・操作・コミットなどを検索 (> でコマンドだけ)"), FontSize = 15, BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly ListBox _results = new() { SelectionMode = SelectionMode.Single, MaxHeight = 440 };
    private readonly TextBlock _empty = new() { Text = L("見つかりません"), Foreground = Palette.TextDim, Margin = new Thickness(16, 14), IsVisible = false };
    private List<QuickItem> _items = new();
    private List<QuickRow> _rows = new();

    public QuickLaunchPanel()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Colors.Black, 0.35);
        PointerPressed += (_, _) => Close();   // 外側を押すと閉じる
        _results.ItemTemplate = new FuncDataTemplate<QuickRow>((r, _) => r == null ? new Panel() : Row(r), supportsRecycling: false);
        _results.Tapped += async (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is QuickRow { IsHeader: false }) await RunSelectedAsync();
        };
        _query.TextChanged += (_, _) => Refresh();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        var box = new Border
        {
            Width = 640, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 70, 0, 0),
            Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true,
            BoxShadow = BoxShadows.Parse("0 6 24 0 #60000000"),
            Child = new StackPanel
            {
                Children =
                {
                    new Border { Padding = new Thickness(8, 6), BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Child = _query },
                    _empty,
                    new Border { Padding = new Thickness(4), Child = _results },
                },
            },
        };
        box.PointerPressed += (_, e) => e.Handled = true;
        Children.Add(box);
    }

    internal TextBox Query => _query;
    internal IReadOnlyList<QuickRow> Rows => _rows;

    public void Open(IEnumerable<QuickItem> items, string query = "")
    {
        _items = items.ToList();
        IsVisible = true;
        _query.Text = query;
        Refresh();
        _query.Focus();
        _query.CaretIndex = query.Length;
    }

    public void Close()
    {
        IsVisible = false;
        _items = new();
        _results.ItemsSource = null;
    }

    private void Refresh()
    {
        if (!IsVisible) return;
        _rows = QuickSearch.Search(_items, _query.Text ?? "");
        _results.ItemsSource = _rows;
        _empty.IsVisible = _rows.Count == 0;
        Select(Next(-1, 1));
    }

    private int Next(int from, int step)
    {
        for (int i = from + step; i >= 0 && i < _rows.Count; i += step) if (!_rows[i].IsHeader) return i;
        return from;
    }

    private void Select(int i)
    {
        if (i < 0 || i >= _rows.Count) { _results.SelectedIndex = -1; return; }
        _results.SelectedIndex = i;
        _results.ScrollIntoView(i <= 1 ? 0 : i);   // 先頭の項目では、見出しも見せる
    }

    private async void OnKey(object? sender, KeyEventArgs e)
    {
        int step = e.Key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 8, Key.PageUp => -8, _ => 0 };
        if (step != 0)
        {
            e.Handled = true;
            for (int k = 0; k < Math.Abs(step); k++) Select(Next(_results.SelectedIndex, Math.Sign(step)));
        }
        else if (e.Key == Key.Enter) { e.Handled = true; await RunSelectedAsync(); }
        else if (e.Key == Key.Escape) { e.Handled = true; Close(); }
    }

    private async Task RunSelectedAsync()
    {
        if (_results.SelectedItem is not QuickRow { Item: { } item }) return;
        Close();
        await item.Run();
    }

    private static Control Row(QuickRow r)
    {
        if (r.IsHeader) return new TextBlock { Text = r.HeaderText, Foreground = Palette.TextDim, FontSize = 11.5, Margin = new Thickness(10, 8, 0, 3), IsHitTestVisible = false };
        var row = new DockPanel { Height = 30, Margin = new Thickness(10, 0), Background = Brushes.Transparent };
        var icon = r.BranchIcon ? "branch" : r.Glyph;
        var iconBox = new Border { Width = 24, Child = Icons.Has(icon) ? Icons.Create(icon, 13, Palette.TextDim) : null, HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(iconBox, Dock.Left);
        row.Children.Add(iconBox);
        if (r.HasShortcut)
        {
            var key = Palette.Label(r.Shortcut, 11.5, Palette.TextDim);
            DockPanel.SetDock(key, Dock.Right);
            row.Children.Add(key);
        }
        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis, Inlines = new InlineCollection() };
        if (r.Pre.Length > 0) title.Inlines.Add(new Run(r.Pre));
        if (r.Match.Length > 0) title.Inlines.Add(new Run(r.Match) { FontWeight = FontWeight.Bold, TextDecorations = TextDecorations.Underline });
        if (r.Post.Length > 0) title.Inlines.Add(new Run(r.Post));
        if (r.Desc.Length > 0) title.Inlines.Add(new Run("   " + r.Desc) { Foreground = Palette.TextDim, FontSize = 11.5 });
        row.Children.Add(title);
        return row;
    }
}
