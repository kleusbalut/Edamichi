using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// プル: 上流 (origin/main など) の最新をいまのブランチに取り込む。
/// マージ / リベースと同じく、実際のコミットで「押すとどうなるか」をアニメーションで見せる (最後のフェッチ時点の状態)。
/// </summary>
public partial class RepoView
{
    private static readonly (PullFastForward Ff, string Label, string Tip)[] PullFfOptions =
    {
        (PullFastForward.Allow, L("fast-forward を許可 (既定)"), L("自分のコミットがなければ、マージコミットを作らずに位置を進めるだけ。あればマージコミットを作ります")),
        (PullFastForward.Never, L("常にマージコミットを作る (--no-ff)"), L("fast-forward できるときもマージコミットを作ります")),
        (PullFastForward.Only, L("fast-forward だけ (--ff-only)"), L("自分のコミットがあって fast-forward できないときは、プルを中止します")),
    };

    public async Task PullAsync()
    {
        var cur = _refs.Current;
        if (cur == null) { MessageDialog.Show(Owner, L("プル"), L("ブランチがチェックアウトされていません (HEAD が切り離されています)。")); return; }
        if (cur.Upstream == null)
        {
            MessageDialog.Show(Owner, L("プル"), L($"'{cur.Name}' には追跡するリモートブランチ (上流) が設定されていません。\n先にプッシュして上流を設定してください。"));
            return;
        }
        var d = CreatePullDialog(cur, out var load, out var result);
        if (!await ShowDialogAsync(d, () => _ = load())) return;
        var (rebase, ff) = result();
        AppSettings.PullRebase = rebase;
        AppSettings.PullFastForward = ff;
        AppSettings.Save();
        await RunOp(L("プル"), () => Repo.PullAsync(rebase, ff));
    }

    private PromptDialog CreatePullDialog(BranchInfo cur, out Func<Task> load, out Func<(bool Rebase, PullFastForward Ff)> result)
    {
        var upstream = cur.Upstream!;
        var d = new PromptDialog(Owner, L("プル"), L("プル"), width: 780);
        d.AddText(L($"{upstream} の最新を {cur.Name} に取り込みます。先にフェッチしてから取り込むので、下の図 (最後のフェッチ時点) より新しいコミットが入ることもあります。"), dim: true);

        // やり方 (マージ / リベース) と fast-forward の扱い
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var replay = new Button { Content = L("↻ もう一度"), Style = (Style)FindResource("LinkButton"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, ToolTip = L("プレビューを最初から再生します") };
        DockPanel.SetDock(replay, Dock.Right);
        row.Children.Add(replay);
        row.Children.Add(new TextBlock { Text = L("やり方"), Foreground = (Brush)FindResource("TextDim"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        var group = "p" + Guid.NewGuid().ToString("N");
        var mergeRb = new RadioButton { Style = (Style)FindResource("SegItem"), GroupName = group, IsChecked = !AppSettings.PullRebase, Content = new TextBlock { Text = Terms.T(L("マージ")), FontSize = 12 }, ToolTip = Terms.Tip(L("マージ"), "git pull --no-rebase") };
        var rebaseRb = new RadioButton { Style = (Style)FindResource("SegItem"), GroupName = group, IsChecked = AppSettings.PullRebase, Content = new TextBlock { Text = Terms.T(L("リベース")), FontSize = 12 }, ToolTip = Terms.Tip(L("リベース"), "git pull --rebase") };
        row.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5), BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(1),
            Background = (Brush)FindResource("Bg0"), Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { mergeRb, rebaseRb } },
        });
        var ffBox = new ComboBox { Width = 270, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var o in PullFfOptions) ffBox.Items.Add(new ComboBoxItem { Content = Terms.T(o.Label), ToolTip = Terms.T(o.Tip) });
        ffBox.SelectedIndex = Math.Max(0, Array.FindIndex(PullFfOptions, o => o.Ff == AppSettings.PullFastForward));
        ffBox.ToolTip = Terms.Tip("fast-forward");
        row.Children.Add(new Border { Child = ffBox, HorizontalAlignment = HorizontalAlignment.Left });
        d.AddElement(row);

        var preview = new IntegratePreview { Margin = new Thickness(0, 0, 0, 8) };
        d.AddElement(preview);
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        d.AddElement(chips);
        if (cur.Ahead > 0 && cur.Behind > 0)
        {
            var link = new Button
            {
                Content = Terms.T(L("迷ったら: 分岐を解決… (原因と対応を確認する)")),
                Style = (Style)FindResource("LinkButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-4, 0, 0, 6),
                ToolTip = Terms.T(L("手元とリモートのコミットを並べて、歴史の書き換えかどうかと、おすすめの対応を表示します")),
            };
            link.Click += (_, _) =>
            {
                d.DialogResult = false;
                Dispatcher.BeginInvoke(async () => await ResolveDivergenceAsync());
            };
            d.AddElement(link);
        }

        IntegrateData? data = null;
        bool Rebase() => rebaseRb.IsChecked == true;
        PullFastForward Ff() => PullFfOptions[Math.Max(0, ffBox.SelectedIndex)].Ff;

        void Chip(string text, string kind)
        {
            Brush bg = kind switch { "ok" => (Brush)FindResource("Diff.AddBg"), "warn" => (Brush)FindResource("Banner.Warn"), "bad" => (Brush)FindResource("Diff.DelBg"), _ => (Brush)FindResource("Bg3") };
            Brush fg = kind switch { "ok" => (Brush)FindResource("Diff.AddFg"), "warn" => (Brush)FindResource("St.Modified"), "bad" => (Brush)FindResource("Diff.DelFg"), "lock" => (Brush)FindResource("TextDim"), _ => (Brush)FindResource("Text") };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (kind == "lock") sp.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            sp.Children.Add(new TextBlock { Text = Terms.T(text), FontSize = 11.5, Foreground = fg });
            chips.Children.Add(new Border { Background = bg, CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(0, 0, 6, 4), Child = sp });
        }

        void Render()
        {
            ffBox.IsEnabled = !Rebase();
            if (data == null) return;
            var ff = Ff();
            var mode = ff == PullFastForward.Never ? MergeMode.NoFf : MergeMode.Default;
            var sc = IntegrateScenario.Build(data, IntegrateGoal.Follow, Rebase(), mode);
            chips.Children.Clear();
            bool blocked = !Rebase() && ff == PullFastForward.Only && data.MineCount > 0 && data.IncomingCount > 0;
            if (blocked)
            {
                // --ff-only で分岐しているとき: 取り込まずに止まる
                var f = sc.Frames[0].Clone();
                f.Caption = L($"**{cur.Name}** に自分のコミットが {data.MineCount} 件あるため fast-forward できず、**プルは中止** されます");
                f.Danger = 1;
                preview.Play(new List<PFrame> { sc.Frames[0], f });
                Chip(L("fast-forward できないので中止される"), "bad");
                Chip(L("マージかリベースを選ぶと取り込めます"), "");
            }
            else
            {
                preview.Play(sc.Frames);
                foreach (var (text, kind) in sc.Chips) Chip(text, kind);
                if (data.IncomingCount == 0) Chip(L("フェッチすると新しいコミットが見つかるかもしれません"), "");
            }
            d.OkButton.Content = Terms.T(Rebase() ? L("プル (リベース)") : L("プル (マージ)"));
        }

        load = async () =>
        {
            data = await LoadIntegrateDataAsync(cur, upstream);
            Render();
        };
        mergeRb.Checked += (_, _) => Render();
        rebaseRb.Checked += (_, _) => Render();
        ffBox.SelectionChanged += (_, _) => Render();
        replay.Click += (_, _) => Render();
        d.Closed += (_, _) => preview.Stop();
        Render();

        result = () => (Rebase(), Ff());
        return d;
    }
}
