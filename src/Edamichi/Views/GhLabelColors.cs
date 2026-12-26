using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>
/// ラベルの色を GitHub と同じ見せ方にする。
/// ライト: ラベルの色をそのまま背景にし、文字は明るさで黒か白。
/// ダーク: ラベルの色を薄く背景と枠に敷き、文字はその色を明るくしたもの (GitHub のダークテーマと同じ)。
/// </summary>
public static class GhLabelColors
{
    private static Color Rgb((byte R, byte G, byte B) c) => Color.FromRgb(c.R, c.G, c.B);
    public static Color Parse(string? hex) => Rgb(GhLabelRgb.Parse(hex));

    public static Brush Background(string? hex, bool dark)
    {
        var c = Parse(hex);
        return Freeze(dark ? new SolidColorBrush(Color.FromArgb(0x2E, c.R, c.G, c.B)) : new SolidColorBrush(c));
    }

    public static Brush Border(string? hex, bool dark)
    {
        var c = Parse(hex);
        return Freeze(dark ? new SolidColorBrush(Color.FromArgb(0x4D, c.R, c.G, c.B)) : new SolidColorBrush(Color.FromArgb(0, c.R, c.G, c.B)));
    }

    public static Brush Foreground(string? hex, bool dark) => Freeze(new SolidColorBrush(Rgb(GhLabelRgb.Foreground(hex, dark))));

    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    /// <summary>ラベル 1 つ (丸い札)。onClick があればクリックでそのラベルに絞り込む。</summary>
    public static Border Pill(GhLabel label, Action<GhLabel>? onClick, double fontSize = 11.5)
    {
        var pill = new Border
        {
            Background = Background(label.Color, App.IsDark),
            BorderBrush = Border(label.Color, App.IsDark),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(7, 0, 7, 1),
            Margin = new Thickness(0, 2, 5, 2),
            Child = new TextBlock { Text = label.Name, FontSize = fontSize, FontWeight = FontWeights.SemiBold, Foreground = Foreground(label.Color, App.IsDark) },
        };
        if (onClick != null)
        {
            pill.Cursor = Cursors.Hand;
            pill.ToolTip = L($"ラベル「{label.Name}」で絞り込む");
            // 一覧の行の上でも、押したときに行の選択にしない
            pill.PreviewMouseLeftButtonDown += (_, e) => e.Handled = true;
            pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(label); };
        }
        return pill;
    }
}

/// <summary>一覧の行のラベル (XAML から使う): GhLabel の色を背景・枠・文字のブラシにする。ConverterParameter = bg / border / fg。</summary>
public sealed class GhLabelBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var hex = (value as GhLabel)?.Color ?? value as string;
        return (parameter as string) switch
        {
            "border" => GhLabelColors.Border(hex, App.IsDark),
            "fg" => GhLabelColors.Foreground(hex, App.IsDark),
            _ => GhLabelColors.Background(hex, App.IsDark),
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
