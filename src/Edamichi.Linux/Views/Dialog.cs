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
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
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
        if (danger) ColorOk(Palette.Danger);
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(false);

        _buttons.Children.Add(OkButton);
        _buttons.Children.Add(CancelButton);
        var footer = new Border
        {
            Background = Palette.Bg0, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 12), Child = _buttons,
        };
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new Border
        {
            Padding = new Thickness(20, 16, 20, 10),
            Child = new DockPanel
            {
                Children =
                {
                    new StackPanel { [DockPanel.DockProperty] = Dock.Top, Children = { Palette.Label(title, 15, Palette.Text, FontWeight.SemiBold), new Border { Height = 12 } } },
                    new Border { [DockPanel.DockProperty] = Dock.Bottom, Child = _error },
                    new ScrollViewer { Content = _body },   // 画面より高くなる内容は、ボタンを残したままスクロールする
                },
            },
        });
        Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(false); };
        Opened += (_, _) => { _firstBox?.Focus(); if (_firstBox?.AcceptsReturn == false) _firstBox.SelectAll(); };
    }

    /// <summary>入力に問題がないときの、最後の確認 (上書きプッシュなど)。false なら閉じない。</summary>
    public Func<Task<bool>>? Confirming { get; set; }
    private bool _confirming;

    /// <summary>OK を押したときの確認。入力に問題があれば説明を出して閉じない。</summary>
    public async void Accept()
    {
        if (!OkButton.IsEnabled || _confirming) return;
        var problem = _validators.Select(v => v()).FirstOrDefault(m => m != null);
        ShowError(problem);
        if (problem != null) return;
        if (Confirming != null)
        {
            _confirming = true;
            try { if (!await Confirming()) return; }
            finally { _confirming = false; }
        }
        Close(true);
    }

    public void ShowError(string? message)
    {
        _error.Text = message;
        _error.IsVisible = message != null;
    }

    public void AddValidator(Func<string?> validate) => _validators.Add(validate);

    /// <summary>OK の左に足すボタン。</summary>
    public Button AddFooterButton(string text, Action onClick)
    {
        var b = new Button { Content = text, MinWidth = 96, Margin = new Thickness(0, 0, 8, 0), HorizontalContentAlignment = HorizontalAlignment.Center };
        b.Click += (_, _) => onClick();
        _buttons.Children.Insert(_buttons.Children.IndexOf(OkButton), b);
        return b;
    }

    private Panel? _target;

    /// <summary>このあとの部品を足す先 (設定画面のページなど)。null でダイアログの本体に戻す。</summary>
    public void SetTarget(Panel? target) => _target = target;

    public T Add<T>(T element) where T : Control
    {
        (_target ?? _body).Children.Add(element);
        return element;
    }

    /// <summary>まとめて出し入れする部品の組。</summary>
    public StackPanel AddGroup(Action build)
    {
        var group = Add(new StackPanel());
        var outer = _target;
        _target = group;
        build();
        _target = outer;
        return group;
    }

    public ComboBox AddCombo(string label, IReadOnlyList<string> items, string? selected)
    {
        AddLabel(label);
        return Add(new ComboBox { ItemsSource = items, SelectedItem = selected, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 10) });
    }

    /// <summary>Markdown の入力欄 (書く / プレビュー)。送信キーで OK。</summary>
    public MarkdownBox AddMarkdown(GitHub.GitHubRepoRef? repo, string text, double height, string? placeholder = null, bool document = false)
    {
        var box = Add(new MarkdownBox(repo, text, height, placeholder, document));
        box.Submitted += Accept;
        _firstBox ??= box.Editor;
        return box;
    }

    /// <summary>OK のボタンの色を変える (アクセントの色はテーマのリソースなので、そのボタンだけ差し替える)。</summary>
    public void ColorOk(IBrush brush)
    {
        foreach (var state in new[] { "", "PointerOver", "Pressed" }) OkButton.Resources["AccentButtonBackground" + state] = brush;
    }

    public void AddLabel(string label) => Add(new TextBlock { Text = Terms.T(label), Foreground = Palette.TextDim, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });

    /// <summary>枠で囲んだ一覧 (ファイル名など)。</summary>
    public Border AddBox(Control content) => Add(new Border
    {
        Background = Palette.Bg0, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
        Padding = new Thickness(10, 6), Margin = new Thickness(0, 0, 0, 10), Child = content,
    });

    /// <summary>リンク風のボタン。</summary>
    public Button AddLink(string text, Action onClick)
    {
        var b = Palette.LinkButton(Terms.T(text), onClick);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Margin = new Thickness(-4, 0, 0, 8);
        return Add(b);
    }

    public TextBlock AddText(string text, bool dim = false, bool mono = false)
    {
        var t = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Foreground = dim ? Palette.TextDim : Palette.Text,
            Margin = new Thickness(0, 0, 0, 10),
        };
        if (mono) t.FontFamily = Palette.MonoFont;
        return Add(t);
    }

    /// <param name="validate">入力の問題の説明を返す (問題がなければ null)。</param>
    public TextBox AddTextBox(string label, string value, string? placeholder = null, Func<string, string?>? validate = null, bool multiline = false)
    {
        AddLabel(label);
        var box = new TextBox { Text = value, PlaceholderText = placeholder, Margin = new Thickness(0, 0, 0, 10) };
        if (multiline) { box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.Height = 72; }
        if (validate != null) _validators.Add(() => validate(box.Text ?? ""));
        if (_target?.IsVisible != false) _firstBox ??= box;
        return Add(box);
    }

    public CheckBox AddCheckBox(string label, bool isChecked, string? tip = null)
    {
        var c = Add(new CheckBox { Content = new TextBlock { Text = Terms.T(label), TextWrapping = TextWrapping.Wrap }, IsChecked = isChecked, Margin = new Thickness(0, 0, 0, 6) });
        if (tip != null) ToolTip.SetTip(c, Terms.T(tip));
        return c;
    }

    /// <summary>最後に足した選択肢 (使えないものを無効にするときなど)。</summary>
    public IReadOnlyList<RadioButton> LastRadios { get; private set; } = Array.Empty<RadioButton>();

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
        LastRadios = buttons;
        return () => Math.Max(0, buttons.FindIndex(b => b.IsChecked == true));
    }

    public async Task<bool> ShowAsync(Window owner)
    {
        if (owner.Screens.ScreenFromWindow(owner) is { } screen) MaxHeight = Math.Max(400, screen.WorkingArea.Height / screen.Scaling - 60);
        return await ShowDialog<bool?>(owner) == true;
    }

    /// <summary>実行してよいかの確認。</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string okText, bool danger = false)
    {
        var d = new Dialog(Terms.T(title), Terms.T(okText), 520, danger: danger);
        d.AddText(Terms.T(message));
        return await d.ShowAsync(owner);
    }

    /// <summary>お知らせ (閉じるだけ)。</summary>
    public static async Task ShowMessageAsync(Window owner, string title, string message, string? details = null)
    {
        var d = new Dialog(title, "OK", details != null ? 640 : 520);
        d.CancelButton.IsVisible = false;
        d.AddText(message);
        if (details != null)
            d.AddBox(new ScrollViewer { MaxHeight = 200, Content = new SelectableTextBlock { Text = details, FontFamily = Palette.MonoFont, FontSize = 11.5, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap } });
        await d.ShowAsync(owner);
    }
}
