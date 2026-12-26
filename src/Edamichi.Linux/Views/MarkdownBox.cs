using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.GitHub;

namespace Edamichi.Linux.Views;

/// <summary>「書く / プレビュー」を切り替えられる Markdown の入力欄 (Windows 版の MarkdownBox に相当)。</summary>
public sealed class MarkdownBox : DockPanel
{
    private readonly ToggleButton _write, _show;
    private readonly ScrollViewer _preview = new() { IsVisible = false };
    private readonly GitHubRepoRef? _repo;
    private readonly bool _document;

    public TextBox Editor { get; }
    /// <summary>送信キーを押した。</summary>
    public event Action? Submitted;

    /// <param name="document">長い文章の欄 (本文など): 「Enter で送信」の設定でも Enter は改行にする。</param>
    public MarkdownBox(GitHubRepoRef? repo, string text = "", double height = 160, string? placeholder = null, bool document = false)
    {
        (_repo, _document) = (repo, document);
        _write = IntegrateDialog.SegButton(L("書く"), L("Markdown が使えます"));
        _show = IntegrateDialog.SegButton(L("プレビュー"), L("GitHub に近い見た目で表示します"));
        foreach (var b in new[] { _write, _show }) b.Padding = new Thickness(10, 1);
        _write.Click += (_, _) => ShowPreview(false);
        _show.Click += (_, _) => ShowPreview(true);
        var tabs = new Border
        {
            CornerRadius = new CornerRadius(4), BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), Background = Palette.Bg0, Padding = new Thickness(1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _write, _show } },
        };
        var hint = Palette.Label(L("Markdown が使えます ・ ") + (SendsWithEnter ? L("Enter で送信 ・ Shift+Enter で改行") : L($"{MainWindow.Shortcut("Ctrl+Enter")} で送信")), 11, Palette.TextDim);
        hint.Margin = new Thickness(10, 0, 0, 0);
        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6), Children = { tabs, hint } };
        SetDock(top, Dock.Top);
        Children.Add(top);

        Editor = new TextBox
        {
            Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine), PlaceholderText = placeholder ?? L("Markdown が使えます"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Height = height, FontFamily = Palette.MonoFont, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Top,
        };
        Editor.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Children.Add(new Panel
        {
            Children = { Editor, new Border { [!IsVisibleProperty] = _preview[!IsVisibleProperty], Height = height, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 8), Background = Palette.Bg0, Child = _preview } },
        });
        Margin = new Thickness(0, 0, 0, 10);
        ShowPreview(false);
    }

    private bool SendsWithEnter => Program.AppSettings.EnterToSend && !_document;

    public string Text { get => Editor.Text ?? ""; set => Editor.Text = value; }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (e.KeyModifiers != (MacIntegration.IsMac ? KeyModifiers.Meta : KeyModifiers.Control) && !(SendsWithEnter && e.KeyModifiers == KeyModifiers.None)) return;
        e.Handled = true;
        Submitted?.Invoke();
    }

    public void ShowPreview(bool preview)
    {
        (_write.IsChecked, _show.IsChecked) = (!preview, preview);
        (Editor.IsVisible, _preview.IsVisible) = (!preview, preview);
        if (preview)
            _preview.Content = string.IsNullOrWhiteSpace(Text) ? new TextBlock { Text = L("プレビューする内容がありません"), Foreground = Palette.TextDim }
                : MarkdownText.Create(Text, _repo, url => _ = (TopLevel.GetTopLevel(this) is { } top ? MainWindow.OpenUrlAsync(top, url) : Task.CompletedTask));
    }
}
