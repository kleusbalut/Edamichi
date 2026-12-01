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
    public static Color Parse(string? hex)
    {
        try { return (Color)ColorConverter.ConvertFromString("#" + (hex ?? "888888").TrimStart('#')); }
        catch { return Color.FromRgb(0x88, 0x88, 0x88); }
    }

    private static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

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

    public static Brush Foreground(string? hex, bool dark)
    {
        var c = Parse(hex);
        if (!dark) return Freeze(new SolidColorBrush(Luminance(c) > 0.55 ? Color.FromRgb(0x1F, 0x23, 0x28) : Colors.White));
        // ダーク: 暗い色は明るくして、背景の上でも読めるようにする
        double t = Math.Clamp(0.72 - Luminance(c), 0, 0.72);
        byte Mix(byte v) => (byte)(v + (255 - v) * t);
        return Freeze(new SolidColorBrush(Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B))));
    }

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
