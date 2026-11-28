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

    public static void Copy(string text)
    {
        try { Clipboard.SetText(text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine)); } catch { }
    }
}
