using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Edamichi.Linux.Views;

/// <summary>
/// コードで組み立てる汎用のダイアログ (Windows 版の Dialogs/PromptDialog に相当)。
/// 上から順に部品を足し、下に OK / キャンセル。ShowAsync で OK なら true。
/// </summary>
public sealed class Dialog : Window
{
    private readonly StackPanel _body = new() { Spacing = 0 };
    public Button OkButton { get; }
    public Button CancelButton { get; }

    public Dialog(string title, string okText, double width = 560, string? cancelText = null)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Bg1;
        FontFamily = Palette.UiFont;
        FontSize = 13;
        ShowInTaskbar = false;

        OkButton = new Button { Content = okText, MinWidth = 96, IsDefault = true, Classes = { "accent" }, HorizontalContentAlignment = HorizontalAlignment.Center };
        CancelButton = new Button { Content = cancelText ?? L("キャンセル"), MinWidth = 96, IsCancel = true, Margin = new Thickness(8, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        OkButton.Click += (_, _) => Close(true);
        CancelButton.Click += (_, _) => Close(false);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { OkButton, CancelButton } };
        var footer = new Border
        {
            Background = Palette.Bg0, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 12), Child = buttons,
        };
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new Border
        {
            Padding = new Thickness(20, 16, 20, 10),
            Child = new StackPanel { Children = { Palette.Label(title, 15, Palette.Text, FontWeight.SemiBold), new Border { Height = 12 }, _body } },
        });
        Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(false); };
    }

    public T Add<T>(T element) where T : Control
    {
        _body.Children.Add(element);
        return element;
    }

    public TextBlock AddText(string text, bool dim = false)
    {
        var t = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Foreground = dim ? Palette.TextDim : Palette.Text,
            Margin = new Thickness(0, 0, 0, 10),
        };
        return Add(t);
    }

    public TextBox AddTextBox(string label, string value)
    {
        Add(new TextBlock { Text = label, Foreground = Palette.TextDim, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
        var box = new TextBox { Text = value, Margin = new Thickness(0, 0, 0, 10) };
        return Add(box);
    }

    public async Task<bool> ShowAsync(Window owner) => await ShowDialog<bool?>(owner) == true;

    /// <summary>お知らせ (閉じるだけ)。</summary>
    public static async Task ShowMessageAsync(Window owner, string title, string message)
    {
        var d = new Dialog(title, "OK", 520);
        d.CancelButton.IsVisible = false;
        d.AddText(message);
        await d.ShowAsync(owner);
    }
}
