using System.Windows.Markup;

namespace Edamichi;

// XAML 用のマークアップ拡張 (Terms・Loc は Edamichi.Core にある)

/// <summary>XAML 用: Text="{l:T コミット}" → 表示言語に合わせた文言。</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) { Text = text; }
    public string Text { get; set; } = "";
    /// <summary>英語の画面ではこれを使う (同じ日本語でも場所によって訳を変えたいとき。例: 見出しは複数形)。</summary>
    public string? En { get; set; }
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.English && En != null ? En : Terms.T(Text);
}

/// <summary>XAML 用: ToolTip="{l:Tip プル, Extra='Ctrl+Shift+L'}" → 用語の説明 + 補足。</summary>
public sealed class TipExtension : MarkupExtension
{
    public TipExtension() { }
    public TipExtension(string text) { Text = text; }
    public string Text { get; set; } = "";
    public string? Extra { get; set; }
    public override object? ProvideValue(IServiceProvider serviceProvider) => Terms.Tip(Text, Extra);
}
