using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// 「このコミットを取り消す」: リバート (打ち消すコミットを追加) とリセット (ブランチを戻す) を並べ、
/// どちらで取り消すと履歴がどうなるかをアニメーションで見せる。プッシュ済みならリバート、まだならリセットをおすすめする。
/// </summary>
public partial class RepoView
{
    /// <summary>このコミットを取り消す (リバート / リセット)。preferRevert: 右クリックの「リバート」から開いたとき。</summary>
    private async Task UndoCommitAsync(CommitInfo c, bool preferRevert)
    {
        var d = new PromptDialog(Owner, L("このコミットを取り消す"), L("取り消す"), width: 780);
        d.AddText($"{c.ShortSha}  {c.Subject}", mono: false).FontWeight = FontWeights.SemiBold;

        // 取り消し方のカード
        var cards = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        var (revertCard, revertBorder, revertBadge) = UndoCard("", L("リバート — 打ち消すコミットを追加"),
            L("元のコミットは残し、その変更を逆にした新しいコミットを作ります。プッシュ済みのコミットはこちら"));
        var (resetCard, resetBorder, resetBadge) = UndoCard("", L("リセット — ブランチを前に戻す"),
            L("コミットを履歴から外します。まだプッシュしていない、手元だけのコミットに"));
        Grid.SetColumn(resetCard, 2);
        cards.Children.Add(revertCard);
        cards.Children.Add(resetCard);
        d.AddElement(cards);

        var keepRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        keepRow.Children.Add(new TextBlock { Text = L("変更は"), Foreground = (Brush)FindResource("TextDim"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        var group = "u" + Guid.NewGuid().ToString("N");
        var keepRb = new RadioButton { Style = (Style)FindResource("SegItem"), GroupName = group, IsChecked = true, Content = new TextBlock { Text = L("ローカル変更に残す (mixed)"), FontSize = 12 } };
        var dropRb = new RadioButton { Style = (Style)FindResource("SegItem"), GroupName = group, Content = new TextBlock { Text = L("消す (hard)"), FontSize = 12 } };
        keepRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5), BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(1),
            Background = (Brush)FindResource("Bg0"), Padding = new Thickness(2),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { keepRb, dropRb } },
        });
        d.AddElement(keepRow);

        var preview = new IntegratePreview { Margin = new Thickness(0, 0, 0, 8) };
        d.AddElement(preview);
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        d.AddElement(chips);

        UndoData? data = null;
        bool revert = true;

        void Chip(string text, string kind)
        {
            Brush bg = kind switch { "ok" => (Brush)FindResource("Diff.AddBg"), "warn" => (Brush)FindResource("Banner.Warn"), "bad" => (Brush)FindResource("Diff.DelBg"), _ => (Brush)FindResource("Bg3") };
            Brush fg = kind switch { "ok" => (Brush)FindResource("Diff.AddFg"), "warn" => (Brush)FindResource("St.Modified"), "bad" => (Brush)FindResource("Diff.DelFg"), _ => (Brush)FindResource("Text") };
            chips.Children.Add(new Border
            {
                Background = bg, CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(0, 0, 6, 4),
                Child = new TextBlock { Text = Terms.T(text), FontSize = 11.5, Foreground = fg },
            });
        }

        void SetCard(Border b, bool on, bool enabled)
        {
            b.BorderBrush = (Brush)FindResource(on ? "Accent" : "BorderBrush");
            b.Background = (Brush)FindResource(on ? "Select" : "Bg0");
            b.Opacity = enabled ? 1 : 0.45;
        }

        void Render()
        {
            bool resetOk = data == null || data.CanReset;
            SetCard(revertBorder, revert, true);
            SetCard(resetBorder, !revert, resetOk);
            keepRow.Visibility = revert ? Visibility.Collapsed : Visibility.Visible;
            if (data == null) return;
            // おすすめ: プッシュ済みならリバート、手元だけならリセット
            bool recommendRevert = data.RecommendRevert;
            revertBadge.Visibility = recommendRevert ? Visibility.Visible : Visibility.Collapsed;
            resetBadge.Visibility = !recommendRevert ? Visibility.Visible : Visibility.Collapsed;
            var sc = revert ? UndoScenario.Revert(data) : UndoScenario.Reset(data, keepRb.IsChecked == true);
            preview.Play(sc.Frames);
            chips.Children.Clear();
            foreach (var (text, kind) in sc.Chips) Chip(text, kind);
            if (!revert && dropRb.IsChecked == true && ChangeCount > 0) Chip(L($"いまのローカル変更 {ChangeCount} 件も消える"), "bad");
            d.OkButton.Content = Terms.T(sc.OkText);
            d.OkButton.IsEnabled = !sc.Disabled;
        }

        revertCard.Click += (_, _) => { revert = true; Render(); };
        resetCard.Click += (_, _) => { if (data is { CanReset: false }) return; revert = false; Render(); };
        keepRb.Checked += (_, _) => Render();
        dropRb.Checked += (_, _) => Render();
        d.Closed += (_, _) => preview.Stop();
        async Task LoadAsync()
        {
            data = await UndoData.LoadAsync(Repo, _refs, c);
            // 右クリックの「リバート」から来たのでなければ、おすすめの方を選んでおく
            if (!preferRevert) revert = data.RecommendRevert;
            Render();
        }
        Render();
        if (!await ShowDialogAsync(d, () => _ = LoadAsync())) return;
        if (data == null) return;

        if (revert)
        {
            await RunOp(L("リバート"), () => Repo.RevertAsync(c.Sha, c.IsMerge));
            return;
        }
        var mode = keepRb.IsChecked == true ? "mixed" : "hard";
        if (mode == "hard" && ChangeCount > 0 &&
            !PromptDialog.Confirm(Owner, L("リセット (hard)"), L("コミットされていない変更もすべて失われます。続行しますか？"), L("破棄してリセット"), danger: true))
            return;
        await RunOp(L("リセット"), () => Repo.ResetAsync(data.Parent!.Value.Sha, mode));
    }

    /// <summary>取り消し方のカード (アイコン・見出し・説明・「おすすめ」)。</summary>
    private (Button Card, Border Frame, Border Recommend) UndoCard(string glyph, string title, string desc)
    {
        var icon = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = (Brush)FindResource("Bg3"), Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Text") },
        };
        var recommend = new Border
        {
            Background = (Brush)FindResource("Accent"), CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(8, 1, 0, 1),
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
            Child = new TextBlock { Text = L("おすすめ"), FontSize = 10.5, Foreground = Brushes.White },
        };
        var head = new WrapPanel { Children = { new TextBlock { Text = Terms.T(title), FontWeight = FontWeights.SemiBold, FontSize = 12.5 }, recommend } };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { head, new TextBlock { Text = Terms.T(desc), FontSize = 11.5, Foreground = (Brush)FindResource("TextDim"), TextWrapping = TextWrapping.Wrap } } };
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(texts);
        var frame = new Border
        {
            BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 8, 12, 8),
            Background = (Brush)FindResource("Bg0"), BorderBrush = (Brush)FindResource("BorderBrush"), Child = row, MinHeight = 62,
        };
        var card = new Button
        {
            Content = frame, Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) },
        };
        return (card, frame, recommend);
    }

    // ---- テスト用
    public Task OpenUndoForTestAsync(int index, bool preferRevert) =>
        index < _commits.Count ? UndoCommitAsync(_commits[index], preferRevert) : Task.CompletedTask;
}
