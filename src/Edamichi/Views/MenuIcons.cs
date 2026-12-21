using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Edamichi.Views;

/// <summary>
/// メニューの項目のアイコン。項目の文言 (日本語・英語の Git 用語のどちらでも) から決めて、メニューを開いたときに付ける。
/// アプリのすべてのコンテキストメニューに効く (App の起動時に <see cref="Register"/>)。アイコンを持たない項目は空けて並びをそろえる。
/// </summary>
public static class MenuIcons
{
    /// <summary>文字のアイコン (Segoe Fluent Icons) または図形 ("path:Icon.Branch")。</summary>
    private sealed record Rule(string Icon, params string[] Words);

    // 上から順に調べて最初に一致したもの。長い語・意味の強い語を先に
    private static readonly Rule[] Rules =
    {
        new("", "ピン留めを外す", "ピン留めから外す", "Unpin"),
        new("", "ピン留め", "Pin"),
        new("", "削除", "Delete"),
        new("", "コピー", "Copy"),
        new("", "名前を変更", "名前の変更", "Rename"),
        new("\uE895", "フォーク元", "Sync with upstream"),
        new("path:Icon.Merge", "プルリクエスト", "Pull Request"),
        new("", "ブラウザ", "GitHub で開く", "GitHub で見る", "browser", "on GitHub"),
        new("", "エクスプローラー", "フォルダを開く", "ワークツリー", "Worktree", "Explorer", "Open folder"),
        new("", "ターミナル", "Terminal"),
        new("path:Icon.Branch", "新しいブランチ", "新しい Branch", "分岐を解決", "New branch", "Resolve divergence"),
        new("", "リベース", "Rebase"),
        new("path:Icon.Merge", "マージ", "Merge"),
        new("", "リバート", "Revert", "リセット", "Reset", "取り消", "戻す", "破棄", "Undo", "Discard", "Restore"),
        new("", "チェリーピック", "Cherry-pick"),
        new("", "プッシュ", "Push"),
        new("", "プル", "Pull"),
        new("", "フェッチ", "Fetch", "最新の状態に", "Refresh"),
        new("", "チェックアウト", "Checkout", "切り替え", "Switch"),
        new("", "スタッシュ", "Stash", "適用", "退避", "Apply", "Back up"),
        new("", "ステージ解除", "ステージを解除", "ステージから外", "Unstage"),
        new("", "ステージ", "Stage"),
        new("", "タグ", "Tag"),
        new("", "編集", "変更…", "コメント", "Edit", "Change…", "Comment"),
        new("", "追加", "作成", "新しい", "Add", "Create", "New "),
        new("", "管理", "設定", "Manage", "Settings", "Set "),
        new("", "開く", "表示", "Open", "Show", "View"),
    };

    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is ItemsControl menu) Apply(menu);
        }));
        // サブメニュー
        EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is MenuItem mi) Apply(mi);
        }));
    }

    /// <summary>メニューの項目にアイコンを付ける (すでにあるもの・文字以外の見出しはそのまま)。</summary>
    public static void Apply(ItemsControl menu)
    {
        foreach (var item in menu.Items)
        {
            if (item is not MenuItem mi || mi.Icon != null || mi.Header is not string header) continue;
            if (IconFor(header) is { } icon) mi.Icon = Create(icon, mi);
        }
    }

    /// <summary>文言に合うアイコン (なければ null)。見出し (押せない項目) には付けない。</summary>
    public static string? IconFor(string header)
    {
        foreach (var r in Rules)
            if (r.Words.Any(w => header.Contains(w, StringComparison.OrdinalIgnoreCase)))
                return r.Icon;
        return null;
    }

    /// <summary>アイコンの要素 (色は項目の文字色に合わせる: 選択中は白)。</summary>
    public static FrameworkElement Create(string icon, MenuItem owner)
    {
        var fg = new Binding(nameof(Control.Foreground)) { Source = owner };
        if (icon.StartsWith("path:", StringComparison.Ordinal))
        {
            var p = new System.Windows.Shapes.Path
            {
                Data = (Geometry)Application.Current.FindResource(icon[5..]),
                StrokeThickness = 1.3, Width = 13, Height = 13, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            };
            p.SetBinding(Shape.StrokeProperty, fg);
            return p;
        }
        var t = new TextBlock
        {
            Text = icon, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
        };
        t.SetBinding(TextBlock.ForegroundProperty, fg);
        return t;
    }
}
