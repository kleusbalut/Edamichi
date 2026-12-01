using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Edamichi.Dialogs;

/// <summary>コードで組み立てる汎用ダイアログ (入力欄・チェック・ラジオ・説明文)。</summary>
public class PromptDialog : Window
{
    private readonly StackPanel _body = new() { Margin = new Thickness(18, 14, 18, 6) };
    /// <summary>AddText などの追加先 (既定は本体。設定画面のようにタブで分けるときは SetTarget で切り替える)。</summary>
    private Panel _target = null!;
    private readonly Button _ok;
    private readonly List<Func<string?>> _validators = new();
    private Control? _firstFocus;

    public PromptDialog(Window? owner, string title, string okText = "OK", bool danger = false, double width = 460)
    {
        _target = _body;
        Title = Terms.T(title);
        Owner = owner;
        Width = width;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        Background = (Brush)Application.Current.FindResource("Bg1");
        Foreground = (Brush)Application.Current.FindResource("Text");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        FontSize = 12.5;
        UseLayoutRounding = true;
        NativeMethods.UseDarkTitleBar(this);

        var root = new DockPanel();
        var footer = new Border
        {
            Background = (Brush)Application.Current.FindResource("Bg2"),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 10, 14, 10),
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        _ok = new Button
        {
            Content = Terms.T(okText),
            IsDefault = true,
            MinWidth = 88,
            Style = (Style)Application.Current.FindResource("AccentButton"),
        };
        if (danger)
        {
            _ok.Background = new SolidColorBrush(Color.FromRgb(0xC2, 0x3B, 0x45));
            _ok.BorderBrush = _ok.Background;
        }
        _ok.Click += (_, _) => Accept();
        // UI テスト (tests/Edamichi.UiTests) から探すための名前
        System.Windows.Automation.AutomationProperties.SetAutomationId(_ok, "OkButton");
        var cancel = new Button
        {
            Content = L("キャンセル"),
            IsCancel = true,
            MinWidth = 88,
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)Application.Current.FindResource("FlatButton"),
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(cancel, "CancelButton");
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);
        _footerRow = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(buttons, Dock.Right);
        _footerRow.Children.Add(buttons);
        footer.Child = _footerRow;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(_body);
        Content = root;
        _root = root;

        Loaded += (_, _) =>
        {
            if (_firstFocus != null)
            {
                _firstFocus.Focus();
                if (_firstFocus is TextBox tb) tb.SelectAll();
            }
            else _ok.Focus();
        };
    }

    public Button OkButton => _ok;

    private readonly DockPanel _footerRow;

    /// <summary>ボタンの行の左側に置く (控えめなリンクなど)。</summary>
    public void SetFooterLeft(UIElement e)
    {
        DockPanel.SetDock(e, Dock.Left);
        _footerRow.Children.Add(e);
    }

    private readonly DockPanel _root;

    /// <summary>
    /// 内容が画面より高くなりうるダイアログ: 高さを画面 (作業領域) までにして、本文をスクロールできるようにする (ボタンの行はいつも見える)。
    /// </summary>
    public void FitToScreen()
    {
        if (_body.Parent is ScrollViewer) return;
        _root.Children.Remove(_body);
        _root.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        MaxHeight = SystemParameters.WorkArea.Height - 24;
    }

    /// <summary>これ以降の AddText などの追加先を変える (null で本体に戻す)。</summary>
    public void SetTarget(Panel? target) => _target = target ?? _body;

    /// <summary>本体 (ダイアログの中身の一番外側のパネル)。</summary>
    public StackPanel Body => _body;

    /// <summary>OK と同じ (入力の確認をしてから閉じる)。</summary>
    public void Accept()
    {
        foreach (var v in _validators)
        {
            var err = v();
            if (err != null)
            {
                MessageDialog.Show(this, Title, err);
                return;
            }
        }
        DialogResult = true;
    }

    public TextBlock AddText(string text, bool dim = false, bool mono = false)
    {
        var tb = new TextBlock
        {
            Text = Terms.T(text),
            ToolTip = Terms.Tip(text),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            Margin = new Thickness(0, 0, 0, 10),
            Foreground = (Brush)Application.Current.FindResource(dim ? "TextDim" : "Text"),
        };
        if (mono) tb.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
        _target.Children.Add(tb);
        return tb;
    }

    public TextBox AddTextBox(string label, string value = "", string? placeholder = null,
        Func<string, string?>? validate = null, bool multiline = false, Button? actionButton = null)
    {
        if (!string.IsNullOrEmpty(label))
        {
            _target.Children.Add(new TextBlock
            {
                Text = Terms.T(label),
                Margin = new Thickness(0, 0, 0, 4),
                Foreground = (Brush)Application.Current.FindResource("TextDim"),
                FontSize = 11.5,
            });
        }
        var tb = new TextBox { Text = value, Tag = placeholder != null ? Terms.T(placeholder) : null, Margin = new Thickness(0, 0, 0, 12) };
        if (multiline)
        {
            tb.AcceptsReturn = true;
            tb.TextWrapping = TextWrapping.Wrap;
            tb.Height = 80;
            tb.VerticalContentAlignment = VerticalAlignment.Top;
        }
        if (actionButton == null) _target.Children.Add(tb);
        else
        {
            var row = new Grid { Margin = tb.Margin };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tb.Margin = new Thickness(0);
            Grid.SetColumn(actionButton, 1);
            row.Children.Add(tb);
            row.Children.Add(actionButton);
            _target.Children.Add(row);
        }
        _firstFocus ??= tb;
        if (validate != null) _validators.Add(() => validate(tb.Text));
        return tb;
    }

    public CheckBox AddCheckBox(string label, bool isChecked = false)
    {
        var cb = new CheckBox { Content = Terms.T(label), ToolTip = Terms.Tip(label), IsChecked = isChecked, Margin = new Thickness(0, 2, 0, 8) };
        _target.Children.Add(cb);
        return cb;
    }

    /// <summary>説明付きのチェックボックス: ラベルの横の (i) にマウスを合わせる (またはクリックする) と説明が出る。</summary>
    public CheckBox AddCheckBox(string label, bool isChecked, string info)
    {
        var cb = new CheckBox { IsChecked = isChecked, Margin = new Thickness(0, 2, 0, 8) };
        var text = new TextBlock { Text = Terms.T(label), VerticalAlignment = VerticalAlignment.Center };
        cb.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, InfoIcon(info) } };
        _target.Children.Add(cb);
        return cb;
    }

    /// <summary>(i) のアイコン。マウスを合わせると説明 (長めに表示)、クリックでも開く。</summary>
    public static FrameworkElement InfoIcon(string info)
    {
        var tip = new ToolTip
        {
            Content = new TextBlock { Text = Terms.T(info), TextWrapping = TextWrapping.Wrap, MaxWidth = 420, LineHeight = 19 },
        };
        var icon = new TextBlock
        {
            Text = char.ConvertFromUtf32(0xE946),   // Info
            FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
            FontSize = 13,
            Foreground = (Brush)Application.Current.FindResource("Accent"),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Help,
            Background = Brushes.Transparent,
            ToolTip = tip,
        };
        ToolTipService.SetInitialShowDelay(icon, 150);
        ToolTipService.SetShowDuration(icon, 60000);
        icon.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;   // チェックボックスの切り替えにしない
            tip.PlacementTarget = icon;
            tip.IsOpen = !tip.IsOpen;
        };
        icon.MouseLeave += (_, _) => tip.IsOpen = false;
        return icon;
    }

    public Func<int> AddRadios(IReadOnlyList<(string Label, string Desc)> options, int selected, Action<int>? onChanged = null, bool translate = true)
    {
        var group = "g" + Guid.NewGuid().ToString("N");
        var radios = new List<RadioButton>();
        for (int i = 0; i < options.Count; i++)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = translate ? Terms.T(options[i].Label) : options[i].Label, FontWeight = FontWeights.SemiBold });
            if (!string.IsNullOrEmpty(options[i].Desc))
                sp.Children.Add(new TextBlock
                {
                    Text = translate ? Terms.T(options[i].Desc) : options[i].Desc,
                    Foreground = (Brush)Application.Current.FindResource("TextDim"),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                });
            var rb = new RadioButton { Content = sp, ToolTip = translate ? Terms.Tip(options[i].Label + " " + options[i].Desc) : null, GroupName = group, IsChecked = i == selected, Margin = new Thickness(0, 3, 0, 5) };
            int index = i;
            if (onChanged != null) rb.Checked += (_, _) => onChanged(index);
            radios.Add(rb);
            _target.Children.Add(rb);
        }
        LastRadios = radios;
        return () => radios.FindIndex(r => r.IsChecked == true);
    }

    public ComboBox AddCombo(string label, IEnumerable<string> items, string? selected)
    {
        _target.Children.Add(new TextBlock
        {
            Text = Terms.T(label),
            Margin = new Thickness(0, 0, 0, 4),
            Foreground = (Brush)Application.Current.FindResource("TextDim"),
            FontSize = 11.5,
        });
        var cb = new ComboBox { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var i in items) cb.Items.Add(i);
        cb.SelectedItem = selected;
        if (cb.SelectedIndex < 0 && cb.Items.Count > 0) cb.SelectedIndex = 0;
        _target.Children.Add(cb);
        return cb;
    }

    public void AddElement(UIElement e) => _target.Children.Add(e);

    /// <summary>build の中で追加した要素 (ラベルを含む) をまとめて返す。選択に応じて表示を切り替える部分に使う。</summary>
    public List<UIElement> AddGroup(Action build)
    {
        int n = _target.Children.Count;
        build();
        return _target.Children.Cast<UIElement>().Skip(n).ToList();
    }

    public static void ShowGroup(IEnumerable<UIElement> group, bool visible)
    {
        foreach (var e in group) e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>OK を押したときの確認 (エラーの文言を返すと閉じない)。</summary>
    public void AddValidator(Func<string?> validate) => _validators.Add(validate);

    /// <summary>直前の AddRadios で作ったラジオボタン (有効/無効の切替用)。</summary>
    public List<RadioButton> LastRadios { get; private set; } = new();

    /// <summary>ダイアログに「実行するコマンド」を表示するか (いまは表示しない。表示に戻すときは true)。</summary>
    public static bool ShowCommandPreview { get; set; }

    /// <summary>
    /// 実行される git コマンドを表示する欄。<see cref="ShowCommandPreview"/> が false なら何も追加しない。
    /// 戻り値に引数を渡すと表示が更新される。
    /// </summary>
    public Action<IReadOnlyList<string>> AddCommandPreview()
    {
        if (!ShowCommandPreview) return _ => { };
        _target.Children.Add(new TextBlock
        {
            Text = L("実行するコマンド"),
            Margin = new Thickness(0, 2, 0, 4),
            Foreground = (Brush)Application.Current.FindResource("TextDim"),
            FontSize = 11,
        });
        var tb = new TextBlock
        {
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            Foreground = (Brush)Application.Current.FindResource("Text"),
        };
        _target.Children.Add(new Border
        {
            Background = (Brush)Application.Current.FindResource("Bg0"),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 0, 10),
            Child = tb,
            ToolTip = L("困ったときは、ターミナルで同じコマンドを実行して確認できます"),
        });
        return args => tb.Text = "$ " + Git.GitRunner.Display(args);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
        base.OnKeyDown(e);
    }

    /// <summary>Ctrl+Enter はどの入力欄にいても OK (複数行の入力欄でも確定できる)。</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && _ok.IsEnabled)
        {
            e.Handled = true;
            Accept();
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>確認ダイアログ。</summary>
    public static bool Confirm(Window? owner, string title, string message, string okText = "OK", bool danger = false)
    {
        var d = new PromptDialog(owner, title, okText, danger);
        d.AddText(message);
        return d.ShowDialog() == true;
    }
}

/// <summary>メッセージ (+ 詳細テキスト) を表示するだけのダイアログ。</summary>
public static class MessageDialog
{
    public static void Show(Window? owner, string title, string message, string? details = null)
    {
        var d = new PromptDialog(owner, title, L("閉じる"), width: details != null ? 640 : 460);
        var msg = d.AddText(message);
        string All() => title + Environment.NewLine + message +
                        (!string.IsNullOrWhiteSpace(details) && details.Trim() != message.Trim() ? Environment.NewLine + Environment.NewLine + details.TrimEnd() : "");
        Views.CopyMenu.Attach(msg, All);
        if (!string.IsNullOrWhiteSpace(details) && details.Trim() != message.Trim())
        {
            var tb = new TextBox
            {
                Text = details,
                IsReadOnly = true,
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
                FontSize = 12,
                TextWrapping = TextWrapping.NoWrap,
                MaxHeight = 320,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(0, 0, 0, 10),
            };
            d.AddElement(tb);
        }
        // キャンセルの代わりに「コピー」(タイトル・メッセージ・詳細をまとめて)
        if (d.OkButton.Parent is StackPanel sp && sp.Children.Count > 1)
        {
            sp.Children.RemoveAt(1);
            var copy = new Button
            {
                Content = L("コピー"),
                MinWidth = 88,
                Margin = new Thickness(0, 0, 8, 0),
                Style = (Style)Application.Current.FindResource("FlatButton"),
                ToolTip = L("タイトル・メッセージ・詳細をクリップボードにコピーします"),
            };
            copy.Click += (_, _) => { Views.CopyMenu.Copy(All()); copy.Content = L("✓ コピーしました"); };
            sp.Children.Insert(0, copy);
        }
        d.ShowDialog();
    }
}
