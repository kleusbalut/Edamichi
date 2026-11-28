using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>「このコミットを取り消す」のプレビューに使う情報。</summary>
public sealed class UndoData
{
    public required string Branch { get; init; }
    public required (string Sha, string Subject) Target { get; init; }
    /// <summary>取り消すコミットの変更の量 (+追加 / −削除)。</summary>
    public int Added { get; init; }
    public int Deleted { get; init; }
    public (string Sha, string Subject)? Parent { get; init; }
    /// <summary>取り消すコミットより新しいコミット (新しい順、先頭の数件) と総数。</summary>
    public List<(string Sha, string Subject)> Above { get; init; } = new();
    public int AboveCount { get; init; }
    /// <summary>取り消すコミットがいまのブランチの履歴にあるか (リセットはそのときだけ)。</summary>
    public bool OnBranch { get; init; }
    /// <summary>プッシュ済み (リモートのブランチに含まれる) か。</summary>
    public bool TargetPushed { get; init; }
    public bool HeadPushed { get; init; }
    public string? Upstream { get; init; }
    public bool IsMerge { get; init; }
}

/// <summary>取り消し方 (リバート / リセット) ごとのアニメーションと要点。</summary>
public static class UndoScenario
{
    private static string Short(string sha) => sha.Length > 8 ? sha[..8] : sha;
    private const int Max = 3;

    private static PFrame Start(UndoData d)
    {
        var f = new PFrame();
        int r = 0;
        var ids = new List<string>();
        foreach (var (sha, subj) in d.Above.Take(Max))
        {
            var id = "a" + ids.Count;
            f.Nodes.Add(new PNode { Id = id, R = r++, L = 0, Subject = subj, Sha = Short(sha) });
            ids.Add(id);
        }
        if (d.AboveCount > Math.Min(Max, d.Above.Count))
        {
            f.Nodes.Add(new PNode { Id = "aMore", R = r++, L = 0, More = true, Subject = L($"… ほか {d.AboveCount - Math.Min(Max, d.Above.Count)} 件") });
            ids.Add("aMore");
        }
        var stat = d.Added + d.Deleted > 0 ? $"   +{d.Added} −{d.Deleted}" : "";
        f.Nodes.Add(new PNode { Id = "T", R = r++, L = 0, Subject = d.Target.Subject + stat, Sha = Short(d.Target.Sha), Bold = true });
        ids.Add("T");
        if (d.Parent is { } p)
        {
            f.Nodes.Add(new PNode { Id = "P", R = r, L = 0, Subject = p.Subject, Sha = Short(p.Sha) });
            ids.Add("P");
        }
        for (int i = 0; i + 1 < ids.Count; i++) f.Edges.Add((ids[i], ids[i + 1], 1));
        var top = f.Nodes[0];
        if (d.OnBranch) top.Badges.Add(new PBadge { Text = d.Branch, Current = true });
        if (d.Upstream != null && d.HeadPushed && d.OnBranch) top.Badges.Add(new PBadge { Text = d.Upstream, Remote = true });
        f.Head = top.Id;
        return f;
    }

    public static IntegrateScenario Revert(UndoData d)
    {
        var s = new IntegrateScenario { OkText = L("リバート") };
        var f0 = Start(d);
        f0.N("T").Glow = 1;
        f0.Caption = L($"取り消したいのは **{d.Target.Subject}**") + (d.Added + d.Deleted > 0 ? $" (+{d.Added} −{d.Deleted})" : "");
        f0.Dur = 600;
        s.Frames.Add(f0);

        var f1 = f0.Clone();
        var oldTop = f1.Nodes[0].Id;
        foreach (var n in f1.Nodes) n.R += 1;
        f1.N("T").Glow = 0.5;
        var inverse = d.Added + d.Deleted > 0 ? $"   −{d.Added} +{d.Deleted}" : "";
        var x = new PNode
        {
            Id = "X", R = 0, L = 0, Color = 2, Bold = true, Sha = L("(新規)"), ShaHi = true,
            Subject = $"↩ Revert \"{d.Target.Subject}\"{inverse}",
        };
        foreach (var b in f1.Nodes[0].Badges.Where(b => b.Current).ToList()) { f1.Nodes[0].Badges.Remove(b); x.Badges.Add(b.Clone()); }
        f1.Nodes.Insert(0, x);
        f1.Edges.Add(("X", oldTop, 1));
        f1.Head = "X";
        f1.Caption = L("変更を **打ち消すコミット** を一番上に追加します (追加した行は削除、削除した行は元に戻る)");
        f1.Dur = 1000;
        s.Frames.Add(f1);

        var f2 = f1.Clone();
        f2.Caption = L($"完了: **{d.Target.Subject}** の変更は消え、元のコミットも履歴に残ります。そのままプッシュできます");
        f2.Dur = 300;
        f2.Hold = 1200;
        s.Frames.Add(f2);

        s.Chips.Add((L("元のコミットは履歴に残る"), "ok"));
        s.Chips.Add((L("コミット +1 (打ち消し)"), "ok"));
        s.Chips.Add((d.TargetPushed ? L("プッシュ済みでも安全 (強制プッシュ不要)") : L("強制プッシュ不要"), "ok"));
        if (d.IsMerge) s.Chips.Add((L("マージの取り消し: 取り込んだ側の変更を外す (第 1 親に戻す)"), "warn"));
        return s;
    }

    public static IntegrateScenario Reset(UndoData d, bool keepChanges)
    {
        var s = new IntegrateScenario { OkText = keepChanges ? L("リセット (変更は残す)") : L("リセット (変更も消す)") };
        var f0 = Start(d);
        if (!d.OnBranch || d.Parent == null)
        {
            f0.Caption = !d.OnBranch
                ? L($"このコミットは **{d.Branch}** の履歴にないので、リセットでは取り消せません。リバートを使ってください")
                : L("最初のコミットはリセットで取り消せません。リバートを使ってください");
            f0.Danger = 1;
            s.Frames.Add(f0);
            s.Chips.Add((L("リセットは使えません"), "bad"));
            s.Disabled = true;
            return s;
        }
        f0.N("T").Glow = 1;
        f0.Caption = L($"取り消したいのは **{d.Target.Subject}**") + (d.AboveCount > 0 ? L($" (その上に {d.AboveCount} 件)") : "");
        f0.Dur = 600;
        s.Frames.Add(f0);

        // ブランチの位置を、取り消すコミットの 1 つ前へ。上のコミットは履歴から外れる (点線)
        var f1 = f0.Clone();
        foreach (var n in f1.Nodes.Where(n => n.Id != "P"))
        {
            n.Ghost = true;
            n.O = 0.5;
            n.Glow = 0;
            n.Lift = 0.6;
        }
        var top = f1.Nodes[0];
        var cur = top.Badges.FirstOrDefault(b => b.Current);
        if (cur != null) { top.Badges.Remove(cur); f1.N("P").Badges.Insert(0, cur.Clone()); }
        var remote = top.Badges.FirstOrDefault(b => b.Remote);
        if (remote != null) remote.Warn = true;
        f1.Head = "P";
        var removed = d.AboveCount + 1;
        f1.Caption = L($"**{d.Branch}** を 1 つ前のコミットまで戻します。{removed} 件のコミットが履歴から外れます");
        f1.Dur = 1100;
        s.Frames.Add(f1);

        var f2 = f1.Clone();
        foreach (var n in f2.Nodes.Where(n => n.Ghost)) { n.O = 0.3; n.Lift = 0; }
        f2.Caption = keepChanges
            ? L("完了: コミットは消えますが、**変更はローカル変更に残ります** (直してコミットし直せます)")
            : L("完了: コミットも **変更も消えます**");
        f2.Dur = 500;
        f2.Hold = 1200;
        s.Frames.Add(f2);

        s.Chips.Add((L($"コミット {removed} 件が履歴から外れる"), "warn"));
        s.Chips.Add(keepChanges ? (L("変更はローカル変更に残る"), "ok") : (L("変更も消える (元に戻せない)"), "bad"));
        if (d.HeadPushed) s.Chips.Add((L("プッシュ済み → 強制プッシュが必要 (共有ブランチでは避ける)"), "bad"));
        else s.Chips.Add((L("まだプッシュしていないので安全"), "ok"));
        return s;
    }
}

/// <summary>
/// 「このコミットを取り消す」: リバート (打ち消すコミットを追加) とリセット (ブランチを戻す) を並べ、
/// どちらで取り消すと履歴がどうなるかをアニメーションで見せる。プッシュ済みならリバート、まだならリセットをおすすめする。
/// </summary>
public partial class RepoView
{
    private async Task<UndoData> LoadUndoDataAsync(CommitInfo c)
    {
        var parentSha = c.Parents.FirstOrDefault();
        var onBranch = await Repo.IsAncestorAsync(c.Sha, "HEAD");
        var aboveTask = onBranch ? Repo.ListCommitsAsync(3, $"{c.Sha}..HEAD") : Task.FromResult(new List<(string, string)>());
        var aboveCountTask = onBranch ? Repo.CountCommitsAsync($"{c.Sha}..HEAD") : Task.FromResult(0);
        var parentTask = parentSha != null ? Repo.ListCommitsAsync(1, parentSha) : Task.FromResult(new List<(string, string)>());
        var statTask = Repo.ShortStatAsync(c.Sha);
        var pushedTask = Repo.IsOnRemoteAsync(c.Sha);
        var headPushedTask = _refs.HeadSha != null ? Repo.IsOnRemoteAsync(_refs.HeadSha) : Task.FromResult(false);
        await Task.WhenAll(aboveTask, aboveCountTask, parentTask, statTask, pushedTask, headPushedTask);
        return new UndoData
        {
            Branch = _refs.CurrentBranch ?? "HEAD",
            Target = (c.Sha, c.Subject),
            Added = statTask.Result.Added,
            Deleted = statTask.Result.Deleted,
            Parent = parentTask.Result.Count > 0 ? parentTask.Result[0] : null,
            Above = aboveTask.Result,
            AboveCount = aboveCountTask.Result,
            OnBranch = onBranch,
            TargetPushed = pushedTask.Result,
            HeadPushed = onBranch && headPushedTask.Result,
            Upstream = _refs.Current?.Upstream,
            IsMerge = c.IsMerge,
        };
    }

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
            bool resetOk = data == null || (data.OnBranch && data.Parent != null);
            SetCard(revertBorder, revert, true);
            SetCard(resetBorder, !revert, resetOk);
            keepRow.Visibility = revert ? Visibility.Collapsed : Visibility.Visible;
            if (data == null) return;
            // おすすめ: プッシュ済みならリバート、手元だけならリセット
            bool recommendRevert = data.HeadPushed || data.TargetPushed || !resetOk;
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
        resetCard.Click += (_, _) => { if (data != null && !(data.OnBranch && data.Parent != null)) return; revert = false; Render(); };
        keepRb.Checked += (_, _) => Render();
        dropRb.Checked += (_, _) => Render();
        d.Closed += (_, _) => preview.Stop();
        async Task LoadAsync()
        {
            data = await LoadUndoDataAsync(c);
            // 右クリックの「リバート」から来たのでなければ、おすすめの方を選んでおく
            if (!preferRevert) revert = data.HeadPushed || data.TargetPushed || !(data.OnBranch && data.Parent != null);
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
