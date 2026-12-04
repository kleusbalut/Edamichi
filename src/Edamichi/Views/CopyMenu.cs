using System.Windows;
using System.Windows.Controls;

namespace Edamichi.Views;

/// <summary>メッセージ (エラーなど) を右クリックでコピーできるようにする。</summary>
public static class CopyMenu
{
    /// <summary>右クリックに「コピー」を付ける。text は開いたときの内容を返す (空なら項目を無効に)。</summary>
    public static void Attach(FrameworkElement target, Func<string?> text, string? header = null)
    {
        header ??= L("メッセージをコピー");
        var menu = new ContextMenu();
        target.ContextMenu = menu;
        target.ContextMenuOpening += (_, e) =>
        {
            menu.Items.Clear();
            var t = text();
            var mi = new MenuItem { Header = header, IsEnabled = !string.IsNullOrWhiteSpace(t) };
            mi.Click += (_, _) => Copy(t ?? "");
            menu.Items.Add(mi);
        };
    }

    /// <summary>TextBlock の文字 (とツールチップの詳細) をコピーできるようにする。</summary>
    public static void AttachText(TextBlock tb) =>
        Attach(tb, () => tb.ToolTip is string tip && tip.Length > 0 && tip != tb.Text ? tb.Text + Environment.NewLine + Environment.NewLine + tip : tb.Text);

    /// <summary>
    /// リンク (見出しのタイトル・アカウント名・ラベルなど) の右クリックに「ブラウザで開く」「リンクのアドレスをコピー」を付ける。
    /// url は開いたときの GitHub のページのアドレスを返す (null ならメニューを出さない)。
    /// </summary>
    public static void AttachLink(FrameworkContentElement target, Func<string?> url)
    {
        var menu = new ContextMenu();
        target.ContextMenu = menu;
        target.ContextMenuOpening += (_, e) => { if (!Fill(menu, url())) e.Handled = true; };
    }

    /// <inheritdoc cref="AttachLink(FrameworkContentElement, Func{string?})"/>
    public static void AttachLink(FrameworkElement target, Func<string?> url)
    {
        var menu = new ContextMenu();
        target.ContextMenu = menu;
        target.ContextMenuOpening += (_, e) => { if (!Fill(menu, url())) e.Handled = true; };
    }

    private static bool Fill(ContextMenu menu, string? url)
    {
        menu.Items.Clear();
        if (string.IsNullOrEmpty(url)) return false;
        var open = new MenuItem { Header = L("ブラウザで開く") };
        open.Click += (_, _) => GitHubView.OpenUrl(url);
        var copy = new MenuItem { Header = L("リンクのアドレスをコピー") };
        copy.Click += (_, _) => Copy(url);
        menu.Items.Add(open);
        menu.Items.Add(copy);
        return true;
    }

    public static void Copy(string text)
    {
        try { Clipboard.SetText(text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine)); } catch { }
    }
}
