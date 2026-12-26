using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace Edamichi.Linux.Views;

/// <summary>
/// リンクを含む文章 (選んでコピーできる)。リンクも文章の一部として折り返す。
/// 押すと LinkClicked、右クリックで「リンクのアドレスをコピー」。
/// </summary>
public sealed class LinkText : SelectableTextBlock
{
    private readonly record struct Link(int Start, int Length, string Url, string? Tip);
    private readonly List<Link> _links = new();
    private int _length;
    private Link? _pressed, _hover;

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    public LinkText()
    {
        TextWrapping = TextWrapping.Wrap;
        Foreground = Palette.Text;
        Inlines = new InlineCollection();
        ContextRequested += (_, e) =>
        {
            if (_hover is not { } link || AddressOf(link.Url) is not { } address) return;   // リンクの上でなければ、文章のコピーのメニュー
            e.Handled = true;
            var menu = RepoView.Menu(
                RepoView.Item(L("リンクのアドレスをコピー"), () => TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(address) ?? Task.CompletedTask),
                RepoView.Item(L("ブラウザで開く"), () => TopLevel.GetTopLevel(this) is { } top ? MainWindow.OpenUrlAsync(top, address) : Task.CompletedTask));
            RepoView.LastMenu = menu;
            menu.Open(this);
        };
    }

    public event Action<string>? LinkClicked;
    /// <summary>画面の中の操作のリンク (edamichi:…) に対応するページのアドレス。</summary>
    public Func<string, string?>? AddressResolver { get; set; }

    private string? AddressOf(string url) => url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? url : AddressResolver?.Invoke(url);

    public bool IsEmpty => _length == 0;
    internal IEnumerable<string> Urls => _links.Select(l => l.Url);

    /// <summary>文章を足す。url があればリンク。</summary>
    public Run Append(string text, string? url = null, string? tip = null)
    {
        text = text.Replace("\r\n", "\n");
        var run = new Run(text);
        if (url != null)
        {
            _links.Add(new Link(_length, text.Length, url, tip));
            run.Foreground = Palette.Accent;
        }
        Inlines!.Add(run);
        _length += text.Length;
        return run;
    }

    /// <summary>文章の途中に部品を置く (ラベルの札など。1 文字として数える)。</summary>
    public void Append(Control control)
    {
        Inlines!.Add(new InlineUIContainer(control) { BaselineAlignment = BaselineAlignment.Center });
        _length++;
    }

    /// <summary>リンクを押したことにする。</summary>
    internal void Follow(string url) => LinkClicked?.Invoke(url);

    private Link? LinkAt(Point p)
    {
        if (_links.Count == 0) return null;
        var hit = TextLayout.HitTestPoint(p - new Point(Padding.Left, Padding.Top));
        if (!hit.IsInside) return null;
        int at = hit.CharacterHit.FirstCharacterIndex;
        foreach (var l in _links)
            if (at >= l.Start && at < l.Start + l.Length) return l;
        return null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var link = LinkAt(e.GetPosition(this));
        if (link == _hover) return;
        _hover = link;
        Cursor = new Cursor(link != null ? StandardCursorType.Hand : StandardCursorType.Ibeam);
        ToolTip.SetTip(this, link is { } l ? l.Tip ?? AddressOf(l.Url) : null);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? LinkAt(e.GetPosition(this)) : null;
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressed is not { } link) return;
        _pressed = null;
        // 文字を選ぶためのドラッグでは開かない
        if (SelectionStart == SelectionEnd && LinkAt(e.GetPosition(this)) == link) LinkClicked?.Invoke(link.Url);
    }
}
