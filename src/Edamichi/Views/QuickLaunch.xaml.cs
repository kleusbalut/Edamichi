using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Edamichi.Views;

/// <summary>Ctrl+P のクイック起動。ブランチ・操作・コマンド・コミットなどを 1 つの入力欄で検索して実行する。</summary>
public partial class QuickLaunch : UserControl
{
    private List<QuickItem> _items = new();
    private List<QuickRow> _rows = new();

    public QuickLaunch()
    {
        InitializeComponent();
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    public void Open(IEnumerable<QuickItem> items, string query = "")
    {
        _items = items.ToList();
        Visibility = Visibility.Visible;
        Query.Text = query;
        Refresh();
        Query.CaretIndex = Query.Text.Length;
        Dispatcher.BeginInvoke(() => { Query.Focus(); Keyboard.Focus(Query); });
    }

    /// <summary>閉じたとき (隠していた WebView2 を戻すため)。</summary>
    public event Action? Closed;

    public void Close()
    {
        if (Visibility == Visibility.Visible) Closed?.Invoke();
        Visibility = Visibility.Collapsed;
        _items = new();
        Results.ItemsSource = null;
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        var rows = QuickSearch.Search(_items, Query.Text);
        ModeText.Text = QuickSearch.IsCommandsOnly(Query.Text) ? L("コマンドのみ") : L("すべて");
        _rows = rows;
        Results.ItemsSource = rows;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectIndex(NextSelectable(-1, +1));
    }

    private int NextSelectable(int from, int step)
    {
        for (int i = from + step; i >= 0 && i < _rows.Count; i += step)
            if (!_rows[i].IsHeader) return i;
        return from;
    }

    private void SelectIndex(int i)
    {
        if (i < 0 || i >= _rows.Count) { Results.SelectedIndex = -1; return; }
        Results.SelectedIndex = i;
        Results.ScrollIntoView(_rows[i]);
    }

    private void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                SelectIndex(NextSelectable(Results.SelectedIndex, +1));
                e.Handled = true;
                break;
            case Key.Up:
                SelectIndex(NextSelectable(Results.SelectedIndex, -1));
                e.Handled = true;
                break;
            case Key.PageDown:
                for (int k = 0; k < 8; k++) SelectIndex(NextSelectable(Results.SelectedIndex, +1));
                e.Handled = true;
                break;
            case Key.PageUp:
                for (int k = 0; k < 8; k++) SelectIndex(NextSelectable(Results.SelectedIndex, -1));
                e.Handled = true;
                break;
            case Key.Enter:
                e.Handled = true;
                _ = RunSelectedAsync();
                break;
            case Key.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }

    private void OnResultsClick(object sender, MouseButtonEventArgs e)
    {
        var item = (e.OriginalSource as DependencyObject) is { } d ? ItemsControl.ContainerFromElement(Results, d) as ListBoxItem : null;
        if (item?.DataContext is QuickRow { IsHeader: false } row)
        {
            Results.SelectedItem = row;
            _ = RunSelectedAsync();
        }
    }

    private async Task RunSelectedAsync()
    {
        if (Results.SelectedItem is not QuickRow { Item: { } it }) return;
        Close();
        await it.Run();
    }

    private void OnBackdropClick(object sender, MouseButtonEventArgs e) => Close();

    // パネル内のクリックで背景の「閉じる」が走らないように
    private void OnPanelClick(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
