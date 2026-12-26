using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Edamichi.Linux;

/// <summary>
/// 配色と字体。Windows 版のテーマ (src/Edamichi/Themes/Colors.Dark.xaml と Colors.Light.xaml) と同じ色にする。
/// </summary>
public static class Palette
{
    // macOS の字体は、どの Mac にも標準で入っているもの
    private static readonly bool Mac = OperatingSystem.IsMacOS();
    public static readonly string UiFontName = Mac ? "Hiragino Sans" : "Noto Sans CJK JP";
    public static readonly string[] FallbackFontNames = Mac ? new[] { "Hiragino Sans", "Helvetica Neue" } : new[] { "Noto Sans CJK JP", "DejaVu Sans" };
    public static readonly FontFamily UiFont = new(Mac ? "Hiragino Sans, Helvetica Neue" : "Noto Sans CJK JP, Noto Sans, DejaVu Sans, sans-serif");
    public static readonly FontFamily MonoFont = new(Mac ? "Menlo, Hiragino Sans" : "Noto Sans Mono CJK JP, DejaVu Sans Mono, Liberation Mono, monospace");

    /// <summary>ライトテーマか。変えたら LinuxApp.ApplyTheme を呼び、画面を作り直す (部品は作ったときの色を持つ)。</summary>
    public static bool Light { get; set; }

    public static Color CBg0 => ((ISolidColorBrush)Bg0).Color;
    public static Color CAccent => ((ISolidColorBrush)Accent).Color;

    public static IBrush Bg0 => Brush("#1E1F22", "#FFFFFF");
    public static IBrush Bg1 => Brush("#26282C", "#F4F5F7");
    public static IBrush Bg2 => Brush("#2E3035", "#ECEEF1");
    public static IBrush Bg3 => Brush("#383B41", "#E1E4E8");
    public static IBrush BorderBrush => Brush("#3A3D43", "#D3D7DD");
    public static IBrush Text => Brush("#DCDDDE", "#1F2328");
    public static IBrush TextDim => Brush("#8E9297", "#5F6670");
    public static IBrush Accent => Brush("#3D7EEB", "#2F6FD8");
    public static IBrush Select => Brush("#2D4B7A", "#CFE1FB");
    public static IBrush Hover => Brush("#30333A", "#EBEEF2");

    public static IBrush DiffAddBg => Brush("#1F3A2A", "#E3F5E7");
    public static IBrush DiffDelBg => Brush("#45262B", "#FCE7E9");
    public static IBrush DiffAddNo => Brush("#18301F", "#D3EDDA");
    public static IBrush DiffDelNo => Brush("#3A1F23", "#F7D6DA");
    public static IBrush DiffHunkBg => Brush("#24324A", "#E8EFFA");
    public static IBrush DiffHunkFg => Brush("#8DB4EC", "#3A5C90");
    public static IBrush DiffAddFg => Brush("#7BD69A", "#1C7A38");
    public static IBrush DiffDelFg => Brush("#F08A90", "#B32630");

    public static IBrush StAdded => Brush("#4FC97B", "#2F9A4C");
    public static IBrush StModified => Brush("#E3B341", "#C08A16");
    public static IBrush StDeleted => Brush("#F0636B", "#D6434B");
    public static IBrush StRenamed => Brush("#4EA1F7", "#2A86C8");
    public static IBrush StConflict => Brush("#F07052", "#D2552E");

    public static IBrush BadgeLocal => Brush("#2F5E9E", "#3B73C4");
    public static IBrush BadgeCurrent => Brush("#2E7D4F", "#2E8B57");
    public static IBrush BadgeRemote => Brush("#55437E", "#7A5FB0");
    public static IBrush BadgeTag => Brush("#7A5A1E", "#A8781E");
    public static IBrush BadgeHead => Brush("#8A3B3B", "#B04A4A");

    public static IBrush ConflictOursBg => Brush("#1D2E45", "#E6EFFC");
    public static IBrush ConflictOursHead => Brush("#284470", "#CADDF8");
    public static IBrush ConflictTheirsBg => Brush("#3B2B14", "#FCF1DE");
    public static IBrush ConflictTheirsHead => Brush("#5E431A", "#F2DCB2");
    public static IBrush ConflictBlockBg => Brush("#2A2D33", "#EEF0F3");
    public static IBrush Danger => Brush("#B3383F", "#C93C44");
    /// <summary>差分の行の選択 (追加・削除の色が見えるように重ねる)。</summary>
    public static IBrush LineSelect => Brush("#553D7EEB", "#552F6FD8");

    public static IBrush BannerWarn => Brush("#4A3A16", "#FFF1CC");
    public static IBrush BannerError => Brush("#4A1F22", "#FDE6E8");
    // GitHub と同じ状態の色 (Gh…Fg は文字に使う明るめの色)
    public static IBrush GhOpen => Brush("#238636", "#1F883D");
    public static IBrush GhMerged => Brush("#8957E5", "#8250DF");
    public static IBrush GhClosed => Brush("#DA3633", "#CF222E");
    public static IBrush GhDraft => Brush("#656C76", "#59636E");
    public static IBrush GhOpenFg => Brush("#3FB950", "#1A7F37");
    public static IBrush GhDoneFg => Brush("#AB7DF8", "#8250DF");

    /// <summary>プルリクエスト / Issue の状態の色。</summary>
    public static IBrush GhState(GitHub.GhItem item) => item.ChipKey switch { "merged" or "done" => GhMerged, "closed" => GhClosed, "draft" => GhDraft, _ => GhOpen };

    public static IBrush StatusBadgeFg => Brush("#1E1F22", "#FFFFFF");

    private static readonly Dictionary<string, IBrush> Cache = new();

    private static IBrush Brush(string dark, string light) => Of(Light ? light : dark);

    /// <summary>#RRGGBB のブラシ (同じ色は使い回す)。</summary>
    public static IBrush Of(string hex)
    {
        lock (Cache) return Cache.TryGetValue(hex, out var b) ? b : Cache[hex] = new ImmutableSolidColorBrush(Color.Parse(hex));
    }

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

    /// <summary>枠のない、リンク風のボタン。</summary>
    public static Button LinkButton(string text, Action onClick, string? tip = null)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = text, Foreground = Accent, FontSize = 11.5, FontFamily = UiFont },
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2), MinHeight = 0, VerticalAlignment = VerticalAlignment.Center,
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
