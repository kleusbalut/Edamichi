using System.Windows.Input;

namespace Edamichi.Views;

/// <summary>
/// コメントの送信・コミットを確定するキー (設定で変更できる)。
/// 既定は Ctrl+Enter (Enter は改行)。「Enter で送信」にすると Shift+Enter で改行。
/// 日本語入力の変換確定の Enter (ImeProcessed) では送信しない。
/// </summary>
public static class SubmitKey
{
    /// <summary>true = Enter で送信 / false (既定) = Ctrl+Enter で送信。</summary>
    public static bool EnterSends { get; set; }

    public static bool IsSubmit(KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return false;
        var m = Keyboard.Modifiers;
        return m == ModifierKeys.Control || (EnterSends && m == ModifierKeys.None);
    }

    /// <summary>ボタンのツールチップなどに出すキー。</summary>
    public static string Gesture => EnterSends ? "Enter" : "Ctrl+Enter";

    /// <summary>入力欄の横に出す説明。</summary>
    public static string Hint => EnterSends ? L("Enter で送信 ・ Shift+Enter で改行") : L("Ctrl+Enter で送信");
}
