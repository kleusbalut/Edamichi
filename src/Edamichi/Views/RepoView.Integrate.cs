using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// ブランチの取り込み (マージ / リベース) のダイアログ。
/// 最初に目的 (相手の最新を取り込む = 追従 / いまのブランチを相手に入れる) を選び、やり方 (マージ / リベース) を選ぶと、
/// 実際のコミットを使ったアニメーションで「押すとこうなる」を再生する。動くのはいまのブランチだけで、動かない側には「変わりません」。
/// </summary>
public partial class RepoView
{
    public Task MergeWithDialogAsync() => IntegrateAsync(null, rebase: false);
    private Task MergeAsync(string rev) => IntegrateAsync(rev, rebase: false);
    private Task RebaseAsync(string onto) => IntegrateAsync(onto, rebase: true);

    /// <summary>テスト用: deliver = 「いまのブランチを相手に入れる」で開く。</summary>
    public Task OpenMergeDialogForTestAsync(string target, bool rebase, bool deliver = false) => IntegrateAsync(target, rebase, deliver);

    /// <summary>追従の相手の候補を選ぶときの優先順 (よく追従するブランチ)。</summary>
    private static readonly string[] MainlineNames = { "main", "master", "develop", "trunk" };

    private string DefaultIntegrateTarget(List<string> candidates)
    {
        foreach (var n in MainlineNames)
        {
            var remote = _refs.RemoteNames.Select(r => $"{r}/{n}").FirstOrDefault(candidates.Contains);
            if (remote != null) return remote;
            if (candidates.Contains(n)) return n;
        }
        return candidates[0];
    }

    /// <summary>
    /// 「入れる」で切り替える先のローカルブランチ。相手がリモートブランチなら、それを追跡しているローカルブランチ。
    /// 使えなければ null と理由。
    /// </summary>
    private (string? Local, string? Reason) DeliverTarget(string other, BranchInfo cur)
    {
        var local = _refs.Locals.FirstOrDefault(b => b.Name == other)
                    ?? _refs.Locals.FirstOrDefault(b => b.Upstream == other)
                    ?? _refs.Locals.FirstOrDefault(b => other.EndsWith("/" + b.Name) && _refs.Remotes.Any(r => r.Name == other));
        if (local == null) return (null, L($"{other} のローカルブランチがないため、切り替えて取り込めません"));
        if (local.Name == cur.Name) return (null, L("相手がいまのブランチと同じです"));
        if (WorktreeOf(local.Name) is { } wt) return (null, L($"{local.Name} はワークツリー {wt.Name} でチェックアウト中です (そちらで取り込んでください)"));
        return (local.Name, null);
    }

    private async Task<IntegrateData> LoadIntegrateDataAsync(BranchInfo cur, string other)
    {
        var mineTask = Repo.ListCommitsAsync(3, $"{other}..HEAD");
        var mineCountTask = Repo.CountCommitsAsync($"{other}..HEAD");
        var incTask = Repo.ListCommitsAsync(3, $"HEAD..{other}");
        var incCountTask = Repo.CountCommitsAsync($"HEAD..{other}");
        var baseTask = Repo.MergeBaseAsync("HEAD", other);
        await Task.WhenAll(mineTask, mineCountTask, incTask, incCountTask, baseTask);
        int published = 0;
        if (cur.Upstream != null && mineCountTask.Result > 0 && cur.Upstream != other)
        {
            var unpublished = await Repo.CountCommitsAsync("HEAD", "^" + other, "^" + cur.Upstream);
            published = Math.Max(0, mineCountTask.Result - unpublished);
        }
        return new IntegrateData
        {
            Cur = cur.Name,
            Other = other,
            OtherRemote = _refs.Remotes.Any(r => r.Name == other),
            Mine = mineTask.Result,
            MineCount = mineCountTask.Result,
            Incoming = incTask.Result,
            IncomingCount = incCountTask.Result,
            Base = baseTask.Result,
            CurUpstream = cur.Upstream,
            CurUpstreamSha = cur.Upstream != null ? _refs.Remotes.FirstOrDefault(r => r.Name == cur.Upstream)?.Sha : null,
            Published = published,
        };
    }

    private async Task IntegrateAsync(string? target, bool rebase, bool deliver = false)
    {
        var cur = _refs.Current;
        if (cur == null) { MessageDialog.Show(Owner, L("マージ"), L("ブランチがチェックアウトされていません (HEAD が切り離されています)。")); return; }
        var candidates = _refs.Locals.Where(b => !b.IsCurrent).Select(b => b.Name).Concat(_refs.Remotes.Select(b => b.Name)).ToList();
        if (target == null && candidates.Count == 0) { MessageDialog.Show(Owner, L("マージ"), L("取り込めるブランチがありません。")); return; }

        var d = new PromptDialog(Owner, L("ブランチを取り込む"), L("実行"), width: 780);
        ComboBox? combo = null;
        if (target == null)
        {
            combo = d.AddCombo(L("相手のブランチ"), candidates, DefaultIntegrateTarget(candidates));
            combo.IsEditable = true;
        }
        string Other() => (combo?.Text ?? target ?? "").Trim();

        var goal = deliver ? IntegrateGoal.Deliver : IntegrateGoal.Follow;
        bool isRebase = rebase;

        // ---- やりたいこと (目的)
        var goals = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        goals.ColumnDefinitions.Add(new ColumnDefinition());
        goals.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        goals.ColumnDefinitions.Add(new ColumnDefinition());
        var (followCard, followTitle, followDesc, followBorder) = GoalCard(follow: true);
        var (deliverCard, deliverTitle, deliverDesc, deliverBorder) = GoalCard(follow: false);
        Grid.SetColumn(deliverCard, 2);
        goals.Children.Add(followCard);
        goals.Children.Add(deliverCard);
        d.AddElement(goals);

        // ---- やり方 (マージ / リベース) と、マージの方法
        var methodRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var replay = new Button { Content = L("↻ もう一度"), Style = (Style)FindResource("LinkButton"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, ToolTip = L("プレビューを最初から再生します") };
        DockPanel.SetDock(replay, Dock.Right);
        methodRow.Children.Add(replay);
        var methodLabel = new TextBlock { Text = L("やり方"), Foreground = (Brush)FindResource("TextDim"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        methodRow.Children.Add(methodLabel);
        var segBorder = new Border { CornerRadius = new CornerRadius(5), BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(1), Background = (Brush)FindResource("Bg0"), Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
        var seg = new StackPanel { Orientation = Orientation.Horizontal };
        var group = "m" + Guid.NewGuid().ToString("N");
        var mergeRb = new RadioButton { Style = (Style)FindResource("SegItem"), GroupName = group, IsChecked = !rebase, Content = new TextBlock { Text = Terms.T(L("マージ")), FontSize = 12 }, ToolTip = Terms.Tip(L("マージ")) };
        var rebaseRb = new RadioButton { Style = (Style)FindResource("SegItem"), GroupName = group, IsChecked = rebase, Content = new TextBlock { Text = Terms.T(L("リベース")), FontSize = 12 }, ToolTip = Terms.Tip(L("リベース")) };
        seg.Children.Add(mergeRb);
        seg.Children.Add(rebaseRb);
        segBorder.Child = seg;
        methodRow.Children.Add(segBorder);
        var modeBox = new ComboBox { Width = 270, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = Terms.T(L("マージの方法")) };
        modeBox.Items.Add(Terms.T(L("標準 (できれば fast-forward)")));
        modeBox.Items.Add(Terms.T(L("常にマージコミットを作る (--no-ff)")));
        modeBox.Items.Add(Terms.T(L("スカッシュ (1 つにまとめてステージ)")));
        modeBox.SelectedIndex = 0;
        methodRow.Children.Add(new Border { Child = modeBox, HorizontalAlignment = HorizontalAlignment.Left });
        d.AddElement(methodRow);

        // ---- プレビュー・結果の要点・詳細
        var preview = new IntegratePreview { Margin = new Thickness(0, 0, 0, 8) };
        d.AddElement(preview);
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        d.AddElement(chips);
        var info = d.AddText(L("確認しています…"), dim: true);
        info.FontSize = 11.5;

        IntegrateData? data = null;
        string? deliverLocal = null, deliverReason = null;
        List<string> conflicts = new();
        bool conflictSupported = true;
        int changedFiles = 0;
        int analyzeReq = 0;
        MergeMode Mode() => (MergeMode)Math.Max(0, modeBox.SelectedIndex);

        void SetCard(Border b, bool on, bool enabled)
        {
            b.BorderBrush = (Brush)FindResource(on ? "Accent" : "BorderBrush");
            b.Background = (Brush)FindResource(on ? "Select" : "Bg0");
            b.Opacity = enabled ? 1 : 0.45;
        }

        void UpdateCards()
        {
            var other = Other();
            var otherShort = other.Length == 0 ? L("相手") : other;
            followTitle.Text = Terms.T(L($"{otherShort} の最新を取り込む"));
            followDesc.Text = Terms.T(L($"{cur.Name} を {otherShort} に追従させます。{otherShort} は変わりません"));
            deliverTitle.Text = Terms.T(L($"{cur.Name} を {deliverLocal ?? otherShort} に入れる"));
            deliverDesc.Text = deliverReason != null ? Terms.T(deliverReason)
                : Terms.T(L($"作業が終わったとき。{deliverLocal} に切り替えてから取り込みます。{cur.Name} は変わりません"));
            deliverCard.IsEnabled = deliverReason == null;
            SetCard(followBorder, goal == IntegrateGoal.Follow, true);
            SetCard(deliverBorder, goal == IntegrateGoal.Deliver, deliverReason == null);
            modeBox.Visibility = isRebase ? Visibility.Collapsed : Visibility.Visible;
        }

        Brush ChipBrush(string kind, bool fg) => kind switch
        {
            "ok" => fg ? (Brush)FindResource("Diff.AddFg") : (Brush)FindResource("Diff.AddBg"),
            "warn" => fg ? (Brush)FindResource("St.Modified") : (Brush)FindResource("Banner.Warn"),
            "bad" => fg ? (Brush)FindResource("Diff.DelFg") : (Brush)FindResource("Diff.DelBg"),
            _ => fg ? (Brush)FindResource(kind == "lock" ? "TextDim" : "Text") : (Brush)FindResource("Bg3"),
        };

        void AddChip(string text, string kind)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (kind == "lock")
                sp.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10, Foreground = ChipBrush(kind, true), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            sp.Children.Add(new TextBlock { Text = Terms.T(text), FontSize = 11.5, Foreground = ChipBrush(kind, true) });
            chips.Children.Add(new Border { Background = ChipBrush(kind, false), CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(0, 0, 6, 4), Child = sp });
        }

        // データはそのまま、表示 (目的・やり方の組み合わせ) だけを作り直す
        void Render()
        {
            UpdateCards();
            if (data == null) return;
            var sc = IntegrateScenario.Build(data, goal, isRebase, Mode());
            preview.Play(sc.Frames);
            chips.Children.Clear();
            foreach (var (text, kind) in sc.Chips) AddChip(text, kind);
            if (goal == IntegrateGoal.Deliver && deliverLocal != null && _refs.Locals.FirstOrDefault(b => b.Name == deliverLocal) is { Behind: > 0 } lb)
                AddChip(L($"{lb.Name} はリモートより {lb.Behind} 件古い (先にプルがおすすめ)"), "warn");
            if (conflictSupported && conflicts.Count > 0) AddChip(L($"コンフリクト {conflicts.Count} ファイル (予測)"), "bad");
            else if (conflictSupported && !sc.Disabled) AddChip(L("コンフリクトなし (予測)"), "ok");
            d.OkButton.Content = Terms.T(sc.OkText);
            d.OkButton.IsEnabled = !sc.Disabled;

            var conflictText = !conflictSupported ? L("コンフリクトの予測: この git では使えません (git 2.38 以降で対応)")
                : conflicts.Count == 0 ? "" : L($"コンフリクトしそうなファイル: {string.Join(", ", conflicts.Take(5))}{(conflicts.Count > 5 ? " …" : "")}");
            info.Text = Terms.T(L($"{data.Other} だけのコミット {data.IncomingCount} 件 ・ {data.Cur} だけのコミット {data.MineCount} 件 ・ 変更ファイル {changedFiles} 件")
                + (conflictText.Length > 0 ? "\n" + conflictText : ""));
            info.Foreground = (Brush)FindResource(conflicts.Count > 0 ? "St.Modified" : "TextDim");
        }

        // 相手や目的が変わったとき: コミットを読み直す
        async Task AnalyzeAsync()
        {
            var req = ++analyzeReq;
            var other = Other();
            if (other.Length == 0) return;
            (deliverLocal, deliverReason) = DeliverTarget(other, cur);
            if (goal == IntegrateGoal.Deliver && deliverLocal == null) goal = IntegrateGoal.Follow;
            UpdateCards();
            info.Text = L("確認しています…");
            var effective = goal == IntegrateGoal.Deliver ? deliverLocal! : other;
            var loaded = await LoadIntegrateDataAsync(cur, effective);
            var (supported, files) = await Repo.PredictConflictsAsync("HEAD", effective);
            var changed = await Repo.CountChangedFilesAsync("HEAD", effective);
            if (req != analyzeReq) return;
            data = loaded;
            conflictSupported = supported;
            conflicts = files;
            changedFiles = changed;
            Render();
        }

        followCard.Click += (_, _) => { if (goal == IntegrateGoal.Follow) return; goal = IntegrateGoal.Follow; _ = AnalyzeAsync(); };
        deliverCard.Click += (_, _) => { if (goal == IntegrateGoal.Deliver || deliverReason != null) return; goal = IntegrateGoal.Deliver; _ = AnalyzeAsync(); };
        mergeRb.Checked += (_, _) => { isRebase = false; Render(); };
        rebaseRb.Checked += (_, _) => { isRebase = true; Render(); };
        modeBox.SelectionChanged += (_, _) => Render();
        replay.Click += (_, _) => Render();
        if (combo != null)
        {
            combo.SelectionChanged += (_, _) => d.Dispatcher.BeginInvoke(() => _ = AnalyzeAsync());
            combo.LostFocus += (_, _) => { if (data == null || data.Other != Other() && goal == IntegrateGoal.Follow) _ = AnalyzeAsync(); };
        }
        d.Closed += (_, _) => preview.Stop();
        UpdateCards();
        d.Loaded += (_, _) => _ = AnalyzeAsync();
        if (!await ShowDialogAsync(d, () => _ = AnalyzeAsync())) return;

        var tgt = Other();
        if (tgt.Length == 0) return;
        var mm = Mode();
        if (goal == IntegrateGoal.Deliver)
        {
            if (deliverLocal == null || isRebase) return;
            var local = deliverLocal;
            if (!await CheckoutWithConfirmAsync(local, local)) return;
            if (_refs.CurrentBranch != local) return;
            await MergeAndFinishAsync(cur.Name, mm);
            return;
        }
        if (isRebase)
        {
            await RunOp(L("リベース"), () => Repo.RebaseAsync(tgt));
            return;
        }
        await MergeAndFinishAsync(tgt, mm);
    }

    /// <summary>マージを実行する。スカッシュは変更がステージされるだけなので、メッセージを用意してローカル変更を開く。</summary>
    private async Task MergeAndFinishAsync(string rev, MergeMode mm)
    {
        if (await RunOp(L("マージ"), () => Repo.MergeAsync(rev, mm)) && mm == MergeMode.Squash)
        {
            ShowChanges();
            var squashMsg = System.IO.Path.Combine(Repo.GitDir, "SQUASH_MSG");
            FillMessage($"Merge {Short(rev)} (squash)");
            if (File.Exists(squashMsg)) CommitDescription.Text = "";
            SetStatus(L($"{Short(rev)} の変更を 1 つにまとめてステージしました。メッセージを確認してコミットしてください"), busy: false);
        }
    }

    /// <summary>目的のカード (小さな図・見出し・説明)。</summary>
    private (Button Card, TextBlock Title, TextBlock Desc, Border Frame) GoalCard(bool follow)
    {
        var icon = new Canvas { Width = 52, Height = 34, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        Brush blue = Graph.GraphCell.BrushFor(0), green = Graph.GraphCell.BrushFor(2), arrow = (Brush)FindResource("Text");
        icon.Children.Add(new Path { Data = Geometry.Parse("M6,26 H44"), Stroke = blue, StrokeThickness = 2 });
        icon.Children.Add(new Path { Data = Geometry.Parse("M6,26 C18,26 18,10 30,10 H44"), Stroke = green, StrokeThickness = 2 });
        icon.Children.Add(new Path { Data = Geometry.Parse("M44,26 m-3.2,0 a3.2,3.2 0 1,0 6.4,0 a3.2,3.2 0 1,0 -6.4,0"), Fill = blue });
        icon.Children.Add(new Path { Data = Geometry.Parse("M44,10 m-3.2,0 a3.2,3.2 0 1,0 6.4,0 a3.2,3.2 0 1,0 -6.4,0"), Fill = green });
        // 追従: 青 (相手) → 緑 (自分) へ上向きの矢印 / 入れる: 緑 → 青へ下向き
        icon.Children.Add(new Path
        {
            Data = Geometry.Parse(follow ? "M36,23 L36,14 M33,17 L36,14 L39,17" : "M36,13 L36,22 M33,19 L36,22 L39,19"),
            Stroke = arrow, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });
        var title = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = (Brush)FindResource("Text") };
        var desc = new TextBlock { FontSize = 11.5, Foreground = (Brush)FindResource("TextDim"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None };
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, desc } };
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(texts);
        var frame = new Border
        {
            BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 8, 12, 8),
            Background = (Brush)FindResource("Bg0"), BorderBrush = (Brush)FindResource("BorderBrush"), Child = row, MinHeight = 58,
        };
        var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        var card = new Button
        {
            Content = frame, Template = template, Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = follow ? L("いまのブランチに相手の変更を取り込みます (master / main への追従)") : L("相手のブランチに切り替えて、いまのブランチの変更を取り込みます"),
        };
        return (card, title, desc, frame);
    }
}
