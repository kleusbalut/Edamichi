using System.Globalization;
using System.Windows.Data;

namespace Edamichi.Views;

public sealed class ShortShaConverter : IValueConverter
{
    public static readonly ShortShaConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string s && s.Length > 8 ? s[..8] : value;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>数値 (ピクセル) を左だけの余白 (Thickness) にする。</summary>
public sealed class LeftMarginConverter : IValueConverter
{
    public static readonly LeftMarginConverter Instance = new();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new System.Windows.Thickness(value is double d ? d : 0, 0, 0, 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// ツールチップの中身が文字列のときだけ折り返しの TextBlock で表示する。
/// (i) のように要素を入れたツールチップは、その要素をそのまま表示する。
/// </summary>
public sealed class StringTipTemplateSelector : System.Windows.Controls.DataTemplateSelector
{
    public static readonly StringTipTemplateSelector Instance = new();
    private static readonly System.Windows.DataTemplate StringTemplate = Build();

    private static System.Windows.DataTemplate Build()
    {
        var f = new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.TextBlock));
        f.SetBinding(System.Windows.Controls.TextBlock.TextProperty, new Binding());
        f.SetValue(System.Windows.Controls.TextBlock.TextWrappingProperty, System.Windows.TextWrapping.Wrap);
        f.SetValue(System.Windows.FrameworkElement.MaxWidthProperty, 440.0);
        f.SetValue(System.Windows.Controls.TextBlock.TextTrimmingProperty, System.Windows.TextTrimming.None);
        f.SetValue(System.Windows.Controls.TextBlock.LineHeightProperty, 18.0);
        var t = new System.Windows.DataTemplate { VisualTree = f };
        t.Seal();
        return t;
    }

    public override System.Windows.DataTemplate? SelectTemplate(object item, System.Windows.DependencyObject container) =>
        item is string ? StringTemplate : null;
}
