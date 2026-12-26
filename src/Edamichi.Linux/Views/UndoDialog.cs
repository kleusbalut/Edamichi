using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Git;
using Edamichi.Views;

namespace Edamichi.Linux.Views;

/// <summary>
/// 「このコミットを取り消す」(Windows 版の RepoView.Undo に相当): リバート (打ち消すコミットを追加) とリセット (ブランチを戻す) を並べ、
/// どちらで取り消すと履歴がどうなるかを図で見せる。図とおすすめの判断は Edamichi.Core (UndoData / UndoScenario)。
/// </summary>
public sealed class UndoDialog
{
    private readonly GitRepo _repo;
    private readonly RefsSnapshot _refs;
    private readonly CommitInfo _commit;
    private readonly bool _preferRevert;
    private readonly int _changes;
    private readonly Dialog _d;
    private readonly Border _revertCard, _resetCard, _revertBadge, _resetBadge;
    private readonly StackPanel _keepRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
    private readonly ToggleButton _keepBtn, _dropBtn;
    private readonly PreviewBox _preview = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly TaskCompletionSource _ready = new();
    private UndoData? _data;

    /// <summary>リバートする (false = リセット)。</summary>
    public bool Revert { get; private set; } = true;
    /// <summary>リセットのとき、変更をローカル変更に残す (false = 消す)。</summary>
    public bool KeepChanges { get; private set; } = true;
    public UndoData? Data => _data;
    /// <summary>読み込みと表示が終わったとき (撮影・テスト用)。</summary>
    public Task Ready => _ready.Task;
    public Dialog Window => _d;

    /// <param name="preferRevert">「リバート」から開いた (おすすめにかかわらずリバートを選んでおく)。</param>
    /// <param name="changes">いまのローカル変更の数 (消すときの警告に使う)。</param>
    public UndoDialog(GitRepo repo, RefsSnapshot refs, CommitInfo commit, bool preferRevert, int changes)
    {
        (_repo, _refs, _commit, _preferRevert, _changes) = (repo, refs, commit, preferRevert, changes);
        _d = new Dialog(Terms.T(L("このコミットを取り消す")), L("取り消す"), 780);
        _d.AddText($"{commit.ShortSha}  {commit.Subject}").FontWeight = FontWeight.SemiBold;

        (_revertCard, _revertBadge) = Card(L("リバート — 打ち消すコミットを追加"), L("元のコミットは残し、その変更を逆にした新しいコミットを作ります。プッシュ済みのコミットはこちら"));
        (_resetCard, _resetBadge) = Card(L("リセット — ブランチを前に戻す"), L("コミットを履歴から外します。まだプッシュしていない、手元だけのコミットに"));
        Grid.SetColumn(_resetCard, 2);
        _d.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*"), Margin = new Thickness(0, 0, 0, 10), Children = { _revertCard, _resetCard } });
        _revertCard.PointerPressed += (_, _) => Choose(revert: true);
        _resetCard.PointerPressed += (_, _) => Choose(revert: false);

        _keepBtn = IntegrateDialog.SegButton(Terms.T(L("ローカル変更に残す (mixed)")), null);
        _dropBtn = IntegrateDialog.SegButton(L("消す (hard)"), null);
        _keepBtn.Click += (_, _) => Keep(true);
        _dropBtn.Click += (_, _) => Keep(false);
        _keepRow.Children.Add(new TextBlock { Text = L("変更は"), Foreground = Palette.TextDim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        _keepRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5), BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), Background = Palette.Bg0, Padding = new Thickness(2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _keepBtn, _dropBtn } },
        });
        _d.Add(_keepRow);
        _d.Add(_preview);
        _d.Add(_chips);
        _d.OkButton.IsEnabled = false;   // 読み込むまで
        _d.Opened += async (_, _) => await LoadAsync();
        Render();
    }

    /// <summary>取り消し方を選ぶ。リセットできないコミットでは、リセットは選べない。</summary>
    public void Choose(bool revert)
    {
        if (!revert && _data is not { CanReset: true }) return;
        Revert = revert;
        Render();
    }

    public void Keep(bool keep)
    {
        KeepChanges = keep;
        Render();
    }

    public async Task<bool> ShowAsync(Window owner) => await _d.ShowAsync(owner) && _data != null;

    private async Task LoadAsync()
    {
        try
        {
            _data = await UndoData.LoadAsync(_repo, _refs, _commit);
            if (!_preferRevert) Revert = _data.RecommendRevert;
            Render();
        }
        finally { _ready.TrySetResult(); }
    }

    private void Render()
    {
        IntegrateDialog.SetCard(_revertCard, Revert, true);
        IntegrateDialog.SetCard(_resetCard, !Revert, _data is not { CanReset: false });
        _keepRow.IsVisible = !Revert;
        _keepBtn.IsChecked = KeepChanges;
        _dropBtn.IsChecked = !KeepChanges;
        if (_data == null) return;
        _revertBadge.IsVisible = _data.RecommendRevert;
        _resetBadge.IsVisible = !_data.RecommendRevert;
        var sc = Revert ? UndoScenario.Revert(_data) : UndoScenario.Reset(_data, KeepChanges);
        _preview.Show(sc.Frames);
        _chips.Children.Clear();
        foreach (var (text, kind) in sc.Chips) _chips.Children.Add(IntegrateDialog.Chip(text, kind));
        if (!Revert && !KeepChanges && _changes > 0) _chips.Children.Add(IntegrateDialog.Chip(L($"いまのローカル変更 {_changes} 件も消える"), "bad"));
        _d.OkButton.Content = Terms.T(sc.OkText);
        _d.OkButton.IsEnabled = !sc.Disabled;
    }

    private static (Border Card, Border Badge) Card(string title, string desc)
    {
        var badge = new Border
        {
            Background = Palette.Accent, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(8, 1, 0, 1), IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Child = new TextBlock { Text = L("おすすめ"), FontSize = 10.5, Foreground = Brushes.White },
        };
        var head = new WrapPanel { Children = { new TextBlock { Text = Terms.T(title), FontWeight = FontWeight.SemiBold, FontSize = 12.5, Foreground = Palette.Text }, badge } };
        var card = new Border
        {
            BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 8), Background = Palette.Bg0, BorderBrush = Palette.BorderBrush,
            MinHeight = 62, Cursor = new Cursor(StandardCursorType.Hand),
            Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { head, new TextBlock { Text = Terms.T(desc), FontSize = 11.5, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap } } },
        };
        return (card, badge);
    }
}
