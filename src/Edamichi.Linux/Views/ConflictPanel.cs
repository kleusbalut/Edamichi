using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Git;
using Edamichi.Views;

namespace Edamichi.Linux.Views;

/// <summary>
/// コンフリクトしたファイルの解決 (Windows 版の Views/ConflictView に相当)。ブロックごとに 自分 / 相手 / 両方 を選ぶか、
/// ファイル全体をどちらかにする。変更 / 削除のコンフリクトは「残す / 削除」を選ぶ。行の組み立ては Edamichi.Core の ConflictRow。
/// </summary>
public sealed class ConflictPanel : DockPanel
{
    private readonly TextBlock _title = new() { FontWeight = FontWeight.SemiBold, FontSize = 13.5, Foreground = Palette.Text, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _remain = new() { FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, Margin = new Thickness(12, 0, 0, 0) };
    private readonly TextBlock _explain = new() { TextWrapping = TextWrapping.Wrap, Foreground = Palette.Text, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _ours = new() { FontSize = 11.5, Foreground = Palette.Text }, _theirs = new() { FontSize = 11.5, Foreground = Palette.Text };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Foreground = Palette.TextDim, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _placeholder = new()
    {
        Foreground = Palette.TextDim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460,
    };
    private readonly ListBox _rows = new();
    private readonly WrapPanel _wholeButtons = new(), _deleteButtons = new();
    private readonly Button _allOurs, _allTheirs;
    private List<string>? _shown;
    private int _remaining;

    public event Action<int, ConflictChoice>? BlockResolved;
    /// <summary>ファイル全体を片方の内容にする (true = 自分)。</summary>
    public event Action<bool>? WholeFileRequested;
    public event Action? KeepFileRequested;
    public event Action? DeleteFileRequested;
    /// <summary>解決済みにする (残っているコンフリクトの数)。</summary>
    public event Action<int>? MarkResolvedRequested;
    public event Action? OpenEditorRequested;

    public Button ResolvedButton { get; }

    public ConflictPanel()
    {
        Background = Palette.Bg0;
        IsVisible = false;

        ResolvedButton = new Button { Content = Terms.T(L("解決済みにする (ステージ)")), Classes = { "accent" } };
        ResolvedButton.Click += (_, _) => MarkResolvedRequested?.Invoke(_remaining);
        _allOurs = Palette.SmallButton(L("ファイル全体を自分の内容に"), () => WholeFileRequested?.Invoke(true));
        _allTheirs = Palette.SmallButton(L("ファイル全体を相手の内容に"), () => WholeFileRequested?.Invoke(false));
        _wholeButtons.Children.AddRange(new Control[]
        {
            _allOurs, _allTheirs,
            Palette.SmallButton(L("エディタで開く"), () => OpenEditorRequested?.Invoke(), L("ファイルを既定のアプリで開いて直接編集します。保存すると自動で表示が更新されます")),
        });
        _deleteButtons.Children.AddRange(new Control[]
        {
            Palette.SmallButton(L("ファイルを残す"), () => KeepFileRequested?.Invoke()),
            Palette.SmallButton(L("ファイルを削除"), () => DeleteFileRequested?.Invoke()),
        });

        var titleRow = new DockPanel();
        SetDock(_remain, Dock.Right);
        titleRow.Children.Add(_remain);
        titleRow.Children.Add(_title);
        Border Legend(TextBlock text, IBrush bg) => new() { Background = bg, CornerRadius = new CornerRadius(3), Padding = new Thickness(7, 2), Margin = new Thickness(0, 0, 8, 0), Child = text };
        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        SetDock(ResolvedButton, Dock.Right);
        buttons.Children.Add(ResolvedButton);
        buttons.Children.Add(new Panel { VerticalAlignment = VerticalAlignment.Center, Children = { _wholeButtons, _deleteButtons } });
        var header = new Border
        {
            Background = Palette.BannerWarn, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(14, 10),
            Child = new StackPanel
            {
                Children =
                {
                    titleRow, _explain,
                    new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Children = { Legend(_ours, Palette.ConflictOursHead), Legend(_theirs, Palette.ConflictTheirsHead) } },
                    _note, buttons,
                },
            },
        };
        SetDock(header, Dock.Top);
        Children.Add(header);

        _rows.ItemTemplate = new FuncDataTemplate<ConflictRow>((r, _) => r == null ? new Panel() : Row(r), supportsRecycling: false);
        ScrollViewer.SetHorizontalScrollBarVisibility(_rows, ScrollBarVisibility.Auto);
        Children.Add(new Panel { Children = { _rows, _placeholder } });
    }

    public void Show(FileItem file, ConflictFile? cf, ConflictSides sides)
    {
        _title.Text = Terms.T(L("⚠ コンフリクト: ")) + file.Path;
        _ours.Text = L("自分 = ") + Terms.T(sides.Ours);
        _theirs.Text = L("相手 = ") + Terms.T(sides.Theirs);
        _note.Text = Terms.T(sides.Note ?? "");
        _note.IsVisible = !string.IsNullOrEmpty(sides.Note);
        ToolTip.SetTip(_allOurs, Terms.T(L($"このファイルを {sides.Ours} の内容にして解決します (git checkout --ours)")));
        ToolTip.SetTip(_allTheirs, Terms.T(L($"このファイルを {sides.Theirs} の内容にして解決します (git checkout --theirs)")));

        var deleteText = sides.DeleteConflictText(file, cf);
        _wholeButtons.IsVisible = ResolvedButton.IsVisible = deleteText == null;
        _deleteButtons.IsVisible = deleteText != null;
        if (deleteText != null)
        {
            _remaining = 0;
            _shown = null;
            _remain.Text = "";
            _explain.Text = Terms.T(deleteText);
            _rows.ItemsSource = null;
            _placeholder.Text = Terms.T(L("このコンフリクトは行の内容ではなく、ファイルを残すか消すかの違いです。"));
            _placeholder.IsVisible = true;
            return;
        }

        _remaining = cf?.ConflictCount ?? 0;
        _remain.Text = _remaining > 0 ? L($"残り {_remaining} か所") : L("✓ すべて解決済み");
        _explain.Text = Terms.T(_remaining > 0
            ? L("自分と相手の両方で同じ箇所が変更されています。下のブロックごとに使う内容を選ぶか、エディタで直接編集してから「解決済みにする」を押してください。")
            : L("コンフリクトの印 (<<<<<<< / >>>>>>>) はもう残っていません。内容を確認して「解決済みにする」を押してください。"));
        var rows = cf == null ? new List<ConflictRow>() : ConflictRow.Build(cf, sides);
        _placeholder.IsVisible = rows.Count == 0;
        _placeholder.Text = L("ファイルを読み込めませんでした");
        // 読み直しても同じ内容なら、スクロールの位置を保つ
        var key = rows.Select(r => r.Kind + r.Text).Prepend(file.Path).ToList();
        if (_shown != null && _shown.SequenceEqual(key)) return;
        _shown = key;
        _rows.ItemsSource = rows;
        if (rows.FirstOrDefault(r => r.Kind == "Block") is { } first) _rows.ScrollIntoView(first);
    }

    private Control Row(ConflictRow r)
    {
        if (r.Kind == "Block")
        {
            Button Choose(string text, ConflictChoice choice, string tip) => Palette.SmallButton(text, () => BlockResolved?.Invoke(r.Block, choice), tip);
            return new Border
            {
                Background = Palette.ConflictBlockBg, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(10, 6), Margin = new Thickness(0, 8, 0, 0),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = r.Text, FontWeight = FontWeight.SemiBold, FontSize = 12, Foreground = Palette.StConflict, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) },
                        Choose(L("自分を使う"), ConflictChoice.Ours, r.OursTip),
                        Choose(L("相手を使う"), ConflictChoice.Theirs, r.TheirsTip),
                        Choose(L("両方 (自分 → 相手)"), ConflictChoice.OursThenTheirs, L("自分の内容のあとに相手の内容を続けて、両方を残します")),
                        Choose(L("両方 (相手 → 自分)"), ConflictChoice.TheirsThenOurs, L("相手の内容のあとに自分の内容を続けて、両方を残します")),
                    },
                },
            };
        }
        if (r.Kind is "OursHead" or "TheirsHead" or "BaseHead")
            return new Border
            {
                Background = r.Kind switch { "OursHead" => Palette.ConflictOursHead, "TheirsHead" => Palette.ConflictTheirsHead, _ => Palette.Bg2 }, Padding = new Thickness(10, 3),
                Child = new TextBlock { Text = r.Text, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = Palette.Text },
            };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, MinHeight = 20,
            Background = r.Kind switch { "Ours" => Palette.ConflictOursBg, "Theirs" => Palette.ConflictTheirsBg, "Base" => Palette.Bg1, _ => null },
            Children =
            {
                new TextBlock { Text = r.SideMark, Width = 26, TextAlignment = TextAlignment.Center, FontSize = 11, Foreground = Palette.TextDim, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = r.Text, FontFamily = Palette.MonoFont, FontSize = 12.5, Foreground = Palette.Text, Padding = new Thickness(4, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }
}
