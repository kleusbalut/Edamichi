using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Edamichi.Linux;

/// <summary>
/// 配色と字体。Windows 版のダークテーマ (src/Edamichi/Themes/Colors.Dark.xaml) と同じ色にする。
/// Linux 版・macOS 版はダークテーマだけ。
/// </summary>
public static class Palette
{
    // macOS の字体は、どの Mac にも標準で入っているもの
    private static readonly bool Mac = OperatingSystem.IsMacOS();
    public static readonly string UiFontName = Mac ? "Hiragino Sans" : "Noto Sans CJK JP";
    public static readonly string[] FallbackFontNames = Mac ? new[] { "Hiragino Sans", "Helvetica Neue" } : new[] { "Noto Sans CJK JP", "DejaVu Sans" };
    public static readonly FontFamily UiFont = new(Mac ? "Hiragino Sans, Helvetica Neue" : "Noto Sans CJK JP, Noto Sans, DejaVu Sans, sans-serif");
    public static readonly FontFamily MonoFont = new(Mac ? "Menlo, Hiragino Sans" : "Noto Sans Mono CJK JP, DejaVu Sans Mono, Liberation Mono, monospace");

    public static readonly Color CBg0 = Color.Parse("#1E1F22");
    public static readonly Color CAccent = Color.Parse("#3D7EEB");

    public static readonly IBrush Bg0 = Brush("#1E1F22");
    public static readonly IBrush Bg1 = Brush("#26282C");
    public static readonly IBrush Bg2 = Brush("#2E3035");
    public static readonly IBrush Bg3 = Brush("#383B41");
    public static readonly IBrush BorderBrush = Brush("#3A3D43");
    public static readonly IBrush Text = Brush("#DCDDDE");
    public static readonly IBrush TextDim = Brush("#8E9297");
    public static readonly IBrush Accent = Brush("#3D7EEB");
    public static readonly IBrush Select = Brush("#2D4B7A");
    public static readonly IBrush Hover = Brush("#30333A");

    public static readonly IBrush DiffAddBg = Brush("#1F3A2A");
    public static readonly IBrush DiffDelBg = Brush("#45262B");
    public static readonly IBrush DiffAddNo = Brush("#18301F");
    public static readonly IBrush DiffDelNo = Brush("#3A1F23");
    public static readonly IBrush DiffHunkBg = Brush("#24324A");
    public static readonly IBrush DiffHunkFg = Brush("#8DB4EC");
    public static readonly IBrush DiffAddFg = Brush("#7BD69A");
    public static readonly IBrush DiffDelFg = Brush("#F08A90");

    public static readonly IBrush StAdded = Brush("#4FC97B");
    public static readonly IBrush StModified = Brush("#E3B341");
    public static readonly IBrush StDeleted = Brush("#F0636B");
    public static readonly IBrush StRenamed = Brush("#4EA1F7");
    public static readonly IBrush StConflict = Brush("#F07052");

    public static readonly IBrush BadgeLocal = Brush("#2F5E9E");
    public static readonly IBrush BadgeCurrent = Brush("#2E7D4F");
    public static readonly IBrush BadgeRemote = Brush("#55437E");
    public static readonly IBrush BadgeTag = Brush("#7A5A1E");
    public static readonly IBrush BadgeHead = Brush("#8A3B3B");

    public static readonly IBrush ConflictOursBg = Brush("#1D2E45");
    public static readonly IBrush ConflictOursHead = Brush("#284470");
    public static readonly IBrush ConflictTheirsBg = Brush("#3B2B14");
    public static readonly IBrush ConflictTheirsHead = Brush("#5E431A");
    public static readonly IBrush ConflictBlockBg = Brush("#2A2D33");
    public static readonly IBrush Danger = Brush("#B3383F");
    /// <summary>差分の行の選択 (追加・削除の色が見えるように重ねる)。</summary>
    public static readonly IBrush LineSelect = Brush("#553D7EEB");

    public static readonly IBrush BannerWarn = Brush("#4A3A16");
    public static readonly IBrush BannerError = Brush("#4A1F22");
    public static readonly IBrush StatusBadgeFg = Brush("#1E1F22");

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));

    /// <summary>ファイルの状態 (A M D R ? U) の色。</summary>
    public static IBrush StatusBrush(char status) => status switch
    {
        'A' or '?' => StAdded,
        'D' => StDeleted,
        'R' or 'C' => StRenamed,
        'U' => StConflict,
        _ => StModified,
    };

    // ---- 部品をコードで作るときの小さな助け

    public static TextBlock Label(string text, double size = 13, IBrush? fg = null, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = text, FontSize = size, Foreground = fg ?? Text, FontWeight = weight,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>行の中などに置く小さなボタン。</summary>
    public static Button SmallButton(string text, Action onClick, string? tip = null)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = text, FontSize = 11.5, FontFamily = UiFont }, Padding = new Thickness(8, 1), MinHeight = 0, Focusable = false,
            Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        b.Click += (_, _) => onClick();
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>一覧の見出し (「変更されたファイル」など)。</summary>
    public static Border SectionHeader(TextBlock text) => new()
    {
        Background = Bg2, BorderBrush = BorderBrush, BorderThickness = new Thickness(0, 1, 0, 1), Padding = new Thickness(12, 4),
        Child = text,
    };

    /// <summary>ツールバーのボタン (アイコン + 文言を縦に並べる。Windows 版のツールバーと同じ並び)。icon は Views.Icons の名前 (なければ記号の文字)。</summary>
    public static Button ToolButton(string icon, string text, string? tip = null)
    {
        var b = new Button
        {
            Background = Brushes.Transparent, Padding = new Thickness(10, 4), MinWidth = 54, Margin = new Thickness(1, 0), Classes = { "tool" },
            Content = new StackPanel
            {
                Children =
                {
                    Views.Icons.Has(icon)
                        ? new Border { Height = 21, Child = Views.Icons.Create(icon, 17, Text) }
                        : new TextBlock { Text = icon, FontSize = 17, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center },
                    new TextBlock { Text = text, FontSize = 11.5, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) },
                },
            },
        };
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>ブランチのバッジの背景 (Windows 版の BadgeTemplate と同じ色分け)。</summary>
    public static IBrush BadgeBrush(Git.RefBadge r) => r.IsCurrent ? BadgeCurrent : r.Kind switch
    {
        Git.RefKind.RemoteBranch => BadgeRemote,
        Git.RefKind.Tag => BadgeTag,
        Git.RefKind.Head => BadgeHead,
        Git.RefKind.PullRequest => Accent,
        _ => BadgeLocal,
    };
}
