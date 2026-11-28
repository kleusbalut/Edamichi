using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Edamichi.Views;

/// <summary>
/// GitHub のコメント欄と同じ「書く / プレビュー」の切り替えができる Markdown 入力欄。
/// プレビューは GitHub の Markdown API で変換し、GitHub と同じ見た目で表示する。
/// </summary>
public sealed class MarkdownBox : UserControl
{
    private readonly TextBox _text;
    private readonly MarkdownView _preview = new() { Visibility = Visibility.Collapsed };
    private readonly RadioButton _write, _show;
    private readonly TextBlock _hint;

    public MarkdownBox(Func<string, Task<string>> render, string text = "", double height = 160, string? placeholder = null)
    {
        placeholder ??= L("Markdown が使えます");
        Render = render;
        _write = new RadioButton { Content = new TextBlock { Text = L("書く"), FontSize = 11.5 }, Style = (Style)FindResource("SegItem"), IsChecked = true };
        _show = new RadioButton { Content = new TextBlock { Text = L("プレビュー"), FontSize = 11.5 }, Style = (Style)FindResource("SegItem"),
            ToolTip = L("GitHub と同じ見た目で表示します") };
        _write.Checked += async (_, _) => await SwitchAsync(preview: false);
        _show.Checked += async (_, _) => await SwitchAsync(preview: true);
        var tabs = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            Background = (Brush)FindResource("Bg0"),
            Padding = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _write, _show } },
        };
        _hint = new TextBlock
        {
            Text = HintText,
            Foreground = (Brush)FindResource("TextDim"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        top.Children.Add(tabs);
        top.Children.Add(_hint);

        _text = new TextBox
        {
            Text = text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
            Tag = placeholder,
            AcceptsReturn = true,
            AcceptsTab = false,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = (FontFamily)FindResource("MonoFont"),
            FontSize = 12.5,
        };
        // 送信キー (既定 Ctrl+Enter、設定で Enter に変更可)。コメント欄なら送信、ダイアログの中なら OK と同じ
        _text.PreviewKeyDown += (_, e) =>
        {
            if (!SubmitKey.IsSubmit(e)) return;
            if (IsDocument && Keyboard.Modifiers != ModifierKeys.Control) return;   // 本文などの長い文章は Enter で送らない
            if (SubmitRequested != null) { e.Handled = true; SubmitRequested(); }
            else if (Window.GetWindow(this) is Dialogs.PromptDialog d) { e.Handled = true; d.Accept(); }
        };
        var body = new Border
        {
            Height = height,
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(0),
            Child = new Grid { Children = { _text, new Border { BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = _preview, Visibility = Visibility.Collapsed } } },
        };
        _previewFrame = (Border)((Grid)body.Child).Children[1];

        var root = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(body);
        Content = root;
    }

    private readonly Border _previewFrame;

    public Func<string, Task<string>> Render { get; }

    private string HintText => L("Markdown が使えます ・ ") + (IsDocument ? L("Ctrl+Enter で確定") : SubmitKey.Hint);

    /// <summary>本文など長い文章の欄: 「Enter で送信」の設定でも Enter は改行 (確定は Ctrl+Enter)。</summary>
    public bool IsDocument
    {
        get => _isDocument;
        init { _isDocument = value; _hint.Text = HintText; }
    }
    private readonly bool _isDocument;

    /// <summary>送信キー (Ctrl+Enter など) が押された (コメントの送信など)。</summary>
    public event Action? SubmitRequested;

    public string Text
    {
        get => _text.Text;
        set => _text.Text = value;
    }

    public TextBox Editor => _text;
    public MarkdownView Preview => _preview;

    public void ShowWrite() => _write.IsChecked = true;

    private async Task SwitchAsync(bool preview)
    {
        _text.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        _previewFrame.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        _preview.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        if (!preview) { _text.Focus(); _hint.Text = HintText; return; }
        await ShowPreviewAsync();
    }

    public async Task ShowPreviewAsync()
    {
        _show.IsChecked = true;
        string? html = null;
        if (!string.IsNullOrWhiteSpace(_text.Text))
        {
            _hint.Text = L("変換しています…");
            try { html = await Render(_text.Text); _hint.Text = L("GitHub と同じ見た目のプレビューです"); }
            catch (Exception ex) { _hint.Text = L("プレビューできませんでした: ") + ex.Message; }
        }
        await _preview.ShowAsync(MarkdownHtml.Fragment(html, html == null ? _text.Text : null, App.IsDark));
    }
}
