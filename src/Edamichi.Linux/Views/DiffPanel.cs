using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Git;

namespace Edamichi.Linux.Views;

/// <summary>
/// 差分の表示 (統合表示・読み取り専用)。見出しにファイル名・フォルダ・増減の行数、本文は行番号 (旧 / 新) と +/- の行。
/// 解析は Edamichi.Core の DiffParser。ハンク・行単位のステージは Windows 版だけ。
/// </summary>
public sealed class DiffPanel : DockPanel
{
    private readonly TextBlock _fileName = Palette.Label("", 13, Palette.Text, FontWeight.SemiBold);
    private readonly TextBlock _dir = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBlock _stats = Palette.Label("", 11.5, Palette.TextDim);
    private readonly TextBlock _placeholder = new()
    {
        Foreground = Palette.TextDim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly ListBox _lines = new() { SelectionMode = SelectionMode.Single };

    public DiffPanel()
    {
        Background = Palette.Bg0;
        _dir.Margin = new Thickness(8, 1, 0, 0);
        _stats.FontFamily = Palette.MonoFont;
        var header = new DockPanel { Height = 36 };
        DockPanel.SetDock(_stats, Dock.Right);
        header.Children.Add(_stats);
        header.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _fileName, _dir } });
        var headerBorder = new Border
        {
            Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 0), Child = header,
        };
        DockPanel.SetDock(headerBorder, Dock.Top);
        Children.Add(headerBorder);

        _lines.ItemTemplate = new FuncDataTemplate<DiffLine>((l, _) => l == null ? new Panel() : Row(l), supportsRecycling: false);
        ScrollViewer.SetHorizontalScrollBarVisibility(_lines, ScrollBarVisibility.Auto);
        var body = new Grid();
        body.Children.Add(_lines);
        body.Children.Add(_placeholder);
        Children.Add(body);
        Clear();
    }

    /// <summary>何も選んでいないとき。</summary>
    public void Clear(string? message = null)
    {
        _lines.ItemsSource = null;
        _fileName.Text = "";
        _dir.Text = "";
        _stats.Text = "";
        _placeholder.Text = message ?? L("ファイルを選択すると差分が表示されます");
        _placeholder.IsVisible = true;
    }

    public void Show(FileItem file, byte[] diffBytes)
    {
        var diff = DiffParser.Parse(diffBytes).FirstOrDefault();
        _fileName.Text = file.FileName;
        _dir.Text = file.OrigPath != null ? $"{file.OrigPath} → {file.Path}" : file.Directory;
        if (diff == null || diff.Lines.Count == 0)
        {
            _lines.ItemsSource = null;
            _stats.Text = diff?.IsBinary == true ? L("バイナリ") : "";
            _placeholder.Text = diff?.IsBinary == true ? L("バイナリ") : diffBytes.Length == 0 ? L("差分はありません") : L("差分を解析できませんでした");
            _placeholder.IsVisible = true;
            return;
        }
        int add = diff.Lines.Count(l => l.Kind == DiffLineKind.Add), del = diff.Lines.Count(l => l.Kind == DiffLineKind.Delete);
        _stats.Text = diff.IsBinary ? L("バイナリ") : $"+{add}  −{del}";
        _placeholder.IsVisible = false;
        _lines.ItemsSource = diff.Lines;
    }

    /// <summary>1 行: 旧の行番号・新の行番号・+/-・本文。ハンクの見出しは青い帯。</summary>
    private static Control Row(DiffLine l)
    {
        if (l.Kind is DiffLineKind.Hunk or DiffLineKind.Info)
            return new Border
            {
                Background = Palette.DiffHunkBg, Padding = new Thickness(10, 3), Margin = new Thickness(0, l.Kind == DiffLineKind.Hunk ? 4 : 0, 0, 0),
                Child = new TextBlock { Text = l.Text, FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = l.Kind == DiffLineKind.Hunk ? Palette.DiffHunkFg : Palette.TextDim },
            };
        IBrush? bg = l.Kind switch { DiffLineKind.Add => Palette.DiffAddBg, DiffLineKind.Delete => Palette.DiffDelBg, _ => null };
        IBrush? noBg = l.Kind switch { DiffLineKind.Add => Palette.DiffAddNo, DiffLineKind.Delete => Palette.DiffDelNo, _ => null };
        IBrush prefixFg = l.Kind switch { DiffLineKind.Add => Palette.DiffAddFg, DiffLineKind.Delete => Palette.DiffDelFg, _ => Palette.TextDim };
        TextBlock No(string s) => new()
        {
            Text = s, FontFamily = Palette.MonoFont, FontSize = 12, Foreground = Palette.TextDim, Width = 44, Padding = new Thickness(0, 0, 8, 0),
            TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Background = bg, MinHeight = 21 };
        row.Children.Add(new Border { Background = noBg, Child = No(l.OldNoText) });
        row.Children.Add(new Border { Background = noBg, Child = No(l.NewNoText) });
        row.Children.Add(new TextBlock { Text = l.Prefix, FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = prefixFg, Width = 18, Padding = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = l.Text.Replace("\t", "    "), FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = Palette.Text, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0, 0, 16, 0) });
        return row;
    }
}
