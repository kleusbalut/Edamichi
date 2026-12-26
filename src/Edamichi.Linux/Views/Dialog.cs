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
    private readonly List<Func<string?>> _validators = new();
    private readonly TextBlock _error = new() { Foreground = Palette.StDeleted, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 0, 0, 8) };
    private TextBox? _firstBox;
    public Button OkButton { get; }
    public Button CancelButton { get; }

    public Dialog(string title, string okText, double width = 560, string? cancelText = null, bool danger = false)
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
        if (danger) OkButton.Background = Palette.Danger;
        OkButton.Click += (_, _) => Accept();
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
            Child = new StackPanel { Children = { Palette.Label(title, 15, Palette.Text, FontWeight.SemiBold), new Border { Height = 12 }, _body, _error } },
        });
        Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(false); };
        Opened += (_, _) => { _firstBox?.Focus(); _firstBox?.SelectAll(); };
    }

    /// <summary>OK を押したときの確認。入力に問題があれば説明を出して閉じない。</summary>
    public void Accept()
    {
        if (!OkButton.IsEnabled) return;
        var problem = _validators.Select(v => v()).FirstOrDefault(m => m != null);
        _error.Text = problem;
        _error.IsVisible = problem != null;
        if (problem == null) Close(true);
    }

    private Panel? _target;

    /// <summary>このあとの部品を足す先 (設定画面のページなど)。null でダイアログの本体に戻す。</summary>
    public void SetTarget(Panel? target) => _target = target;

    public T Add<T>(T element) where T : Control
    {
        (_target ?? _body).Children.Add(element);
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

    /// <param name="validate">入力の問題の説明を返す (問題がなければ null)。</param>
    public TextBox AddTextBox(string label, string value, string? placeholder = null, Func<string, string?>? validate = null, bool multiline = false)
    {
        Add(new TextBlock { Text = label, Foreground = Palette.TextDim, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
        var box = new TextBox { Text = value, PlaceholderText = placeholder, Margin = new Thickness(0, 0, 0, 10) };
        if (multiline) { box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.Height = 72; }
        if (validate != null) _validators.Add(() => validate(box.Text ?? ""));
        _firstBox ??= box;
        return Add(box);
    }

    public CheckBox AddCheckBox(string label, bool isChecked) =>
        Add(new CheckBox { Content = new TextBlock { Text = Terms.T(label), TextWrapping = TextWrapping.Wrap }, IsChecked = isChecked, Margin = new Thickness(0, 0, 0, 6) });

    /// <summary>1 つ選ぶ選択肢 (見出しと説明)。戻り値は、選んでいる番号を返す関数。</summary>
    public Func<int> AddRadios(IReadOnlyList<(string Label, string Desc)> options, int selected, Action<int>? changed = null, bool translate = true)
    {
        string T(string s) => translate ? Terms.T(s) : s;
        var buttons = new List<RadioButton>();
        var group = Guid.NewGuid().ToString("N");
        foreach (var (label, desc) in options)
        {
            var text = new StackPanel { Children = { new TextBlock { Text = T(label), TextWrapping = TextWrapping.Wrap } } };
            if (desc.Length > 0) text.Children.Add(new TextBlock { Text = T(desc), TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Foreground = Palette.TextDim });
            int index = buttons.Count;
            var b = new RadioButton { GroupName = group, IsChecked = index == selected, Content = text, Margin = new Thickness(0, 0, 0, 8) };
            b.IsCheckedChanged += (_, _) => { if (b.IsChecked == true) changed?.Invoke(index); };
            buttons.Add(Add(b));
        }
        return () => Math.Max(0, buttons.FindIndex(b => b.IsChecked == true));
    }

    public async Task<bool> ShowAsync(Window owner) => await ShowDialog<bool?>(owner) == true;

    /// <summary>実行してよいかの確認。</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string okText, bool danger = false)
    {
        var d = new Dialog(Terms.T(title), Terms.T(okText), 520, danger: danger);
        d.AddText(Terms.T(message));
        return await d.ShowAsync(owner);
    }

    /// <summary>お知らせ (閉じるだけ)。</summary>
    public static async Task ShowMessageAsync(Window owner, string title, string message)
    {
        var d = new Dialog(title, "OK", 520);
        d.CancelButton.IsVisible = false;
        d.AddText(message);
        await d.ShowAsync(owner);
    }
}
