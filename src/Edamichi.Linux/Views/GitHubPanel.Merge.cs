using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.GitHub;

namespace Edamichi.Linux.Views;

/// <summary>
/// プルリクエストのマージ: 会話の下の欄 (マージできるか・チェック・レビュー) と、方法 (マージコミット / スカッシュ / リベース) を図で選ぶダイアログ。
/// 判定と文言は Edamichi.Core の PullMerge。
/// </summary>
public sealed partial class GitHubPanel
{
    private readonly Border _mergeBox = new() { IsVisible = false, Background = Palette.Bg1, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 10) };
    private readonly Border _mergeIcon = new() { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _mergeTitle = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Text };
    private readonly TextBlock _mergeDetail = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Foreground = Palette.TextDim, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Button _resolve = new() { Content = Terms.T(L("コンフリクトを解決…")), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _merge = new() { Content = Terms.T(L("プルリクエストをマージ…")), Background = Palette.GhOpen, Foreground = Brushes.White };

    private void BuildMergeBox()
    {
        ToolTip.SetTip(_resolve, Terms.T(L("手元でこのプルリクエストのブランチに取り込み先を取り込み、コンフリクトを解決してプッシュします。手順を案内します")));
        _resolve.Click += async (_, _) => { if (_current is { IsPull: true } pr) await _view.ResolvePullConflictsAsync(pr); };
        _merge.Click += async (_, _) => await MergeAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Children = { _resolve, _merge } };
        DockPanel.SetDock(_mergeIcon, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        _mergeBox.Child = new DockPanel { Children = { _mergeIcon, buttons, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _mergeTitle, _mergeDetail } } } };
        // 狭いときは、ボタンを文の下に回す (文が 1 語ずつ折り返さないように)
        _mergeBox.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 560;
            DockPanel.SetDock(buttons, narrow ? Dock.Bottom : Dock.Right);
            buttons.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);
            buttons.HorizontalAlignment = narrow ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        };
    }

    private static string Plain(string status) => status.TrimStart('✓', '⚠', '✗', ' ');

    /// <summary>オープンならマージできるか・チェック・レビューとボタン、マージ済み / クローズならその状態。Issue では出さない。</summary>
    private void UpdateMergeBox(GhItem item)
    {
        _mergeBox.IsVisible = item.IsPull;
        if (!item.IsPull) return;
        bool open = item.State == "open";
        _resolve.IsVisible = open && PullMerge.HasConflict(item);
        _merge.IsVisible = open;
        void Set(IBrush color, string icon, string title, string detail)
        {
            _mergeIcon.Background = color;
            _mergeIcon.Child = Icons.Create(icon, 15, Brushes.White, 1.5);
            _mergeTitle.Text = Terms.T(title);
            _mergeDetail.Text = Terms.T(detail);
            _mergeDetail.IsVisible = detail.Length > 0;
        }
        if (item.IsMerged)
        {
            Set(Palette.GhMerged, "merge", Terms.State("merged"), L($"{item.Head?.Ref} を {item.Base?.Ref} にマージしました ({item.MergedAt!.Value.LocalDateTime:yyyy/MM/dd HH:mm})"));
            return;
        }
        if (!open)
        {
            Set(Palette.GhClosed, "pr-closed", L("マージせずにクローズしました"), item.ClosedAt is { } c ? L($"{c.LocalDateTime:yyyy/MM/dd HH:mm} にクローズ。「再オープン」でまたマージできるようになります") : "");
            return;
        }
        var st = PullMerge.Status(item);
        var details = new List<string>();
        if (_checks is { Checks.Count: > 0 } cs) details.Add(L("チェック: ") + cs.Title + L(" ・ ") + cs.Progress);
        if (PullMerge.ReviewSummary(_reviews, item) is { } review) details.Add(review);
        Set(st.Kind switch { "ok" => Palette.GhOpen, "fail" => Palette.GhClosed, _ => Palette.BadgeTag }, "merge", Plain(st.Text), string.Join("\n", details));
        ToolTip.SetTip(_merge, Terms.T(L("プルリクエストを取り込み先にマージします (マージコミット / スカッシュ / リベース)。押すとダイアログで結果を確かめられます\n") + st.Text));
        _merge.Opacity = st.Block ? 0.6 : 1;
    }

    private async Task MergeAsync()
    {
        if (_current is not { IsPull: true } shown || _svc is not { } svc) return;
        GitHubClient client;
        GhItem pr;
        GhRepo repo;
        try
        {
            client = await svc.GetClientAsync();
            // マージできるか (mergeable) は GitHub が裏で計算する。未計算 (null) なら少し待って取り直す
            var repoTask = client.GetRepoAsync();
            pr = await client.GetPullAsync(shown.Number);
            for (int i = 0; i < 4 && pr.Mergeable == null && pr.State == "open" && !AppEnv.TestMode; i++)
            {
                await Task.Delay(800);
                pr = await client.GetPullAsync(shown.Number);
            }
            repo = await repoTask;
        }
        catch (GitHubException ex) { _view.ReportGitHubError(L("マージの確認"), ex); return; }
        if (pr.State != "open")
        {
            await Dialog.ShowMessageAsync(Window, Terms.T(L("マージ")), Terms.T(pr.IsMerged ? L($"{pr.NumberText} はすでにマージされています。") : L($"{pr.NumberText} はクローズされています。")));
            await ReloadAsync();
            return;
        }

        var methods = PullMerge.Methods;
        var status = PullMerge.Status(pr);
        bool sameRepo = _view.IsSameRepo(pr);
        var (head, @base) = (pr.Head?.Ref ?? "", pr.Base?.Ref ?? "");
        bool[] allowed = { repo.AllowMergeCommit != false, repo.AllowSquashMerge != false, repo.AllowRebaseMerge != false };
        var settings = Program.AppSettings;
        int selected = Array.FindIndex(methods, m => m.Key == settings.GitHubMergeMethod);
        if (selected < 0 || !allowed[selected]) selected = Math.Max(0, Array.FindIndex(allowed, a => a));

        var d = new Dialog(Terms.T(L($"プルリクエスト {pr.NumberText} をマージ")), Terms.T(L("マージ")), 620);
        d.ColorOk(Palette.GhOpen);   // GitHub と同じ緑のマージのボタン
        var heading = d.AddText(pr.Title);
        (heading.FontSize, heading.FontWeight, heading.Margin) = (14.5, FontWeight.SemiBold, new Thickness(0, 0, 0, 2));
        d.AddText($"{head}  →  {@base}" + (pr.Commits is { } c ? Terms.T(L($" ・ {c} コミット ・ {pr.ChangedFiles} ファイル (+{pr.Additions} −{pr.Deletions})")) : ""), dim: true);

        // マージできるか・CI・レビュー (小さなチップ。詳しい説明はマウスを合わせると出る)
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        // 「失敗・実行中のチェックがあります」はチェックのチップと同じことなので、チェックがあれば出さない
        if (!(pr.MergeableState == "unstable" && _checks is { Checks.Count: > 0 })) chips.Children.Add(StatusChip(status.Short, status.Kind, Plain(status.Text)));
        if (_checks is { Checks.Count: > 0 } cs)
        {
            var (text, kind) = cs.Fail > 0 ? (L($"チェック: 失敗 {cs.Fail} 件"), "fail")
                : cs.Running > 0 ? (L($"チェック: 実行中 ({cs.Done}/{cs.Checks.Count})"), "warn") : (L($"チェック {cs.Done}/{cs.Checks.Count} 成功"), "ok");
            chips.Children.Add(StatusChip(text, kind, cs.Title + L(" ・ ") + cs.Progress + L(" (") + cs.Breakdown + L(")")));
        }
        if (PullMerge.ReviewSummary(_reviews, pr) is { } review) chips.Children.Add(StatusChip(review, PullMerge.ReviewKind(_reviews), review));
        d.Add(chips);

        // マージの方法: 図のカード (許可されていない方法は薄くして選べない)
        d.AddLabel(L("マージの方法"));
        var cards = d.Add(new UniformGrid { Rows = 1, Columns = methods.Length });
        var hint = d.AddText("", dim: true);
        (hint.FontSize, hint.Margin) = (11.5, new Thickness(0, 6, 0, 14));
        var title = d.AddTextBox(L("コミットのタイトル"), "", L("空欄なら GitHub の既定"));
        Action openMessage = () => { };
        var addMessage = d.AddLink(L("＋ 説明を追加"), () => openMessage());
        TextBox message = null!;
        var messageGroup = d.AddGroup(() => message = d.AddTextBox(L("コミットの説明"), "", L("空欄なら GitHub の既定"), multiline: true));

        // マージのあと
        d.Add(new Border { Height = 1, Background = Palette.BorderBrush, Margin = new Thickness(0, 2, 0, 10) });
        var local = sameRepo && head.Length > 0 ? _view.LocalBranchState(head) : default;
        bool autoDelete = sameRepo && head.Length > 0 && repo.DeleteBranchOnMerge == true;
        CheckBox? delete = null, deleteLocal = null, checkoutBase = null;
        if (sameRepo && head.Length > 0 && !autoDelete)
            delete = d.AddCheckBox(L($"マージ後にリモートのブランチ {head} を削除する (GitHub のページからあとで復元できます)"), settings.GitHubDeleteBranchAfterMerge);
        if (local.Exists)
        {
            // スカッシュ / リベースでは手元のブランチが「マージ済み」と見なされず残り続けるので、ここで一緒に片付ける
            // ほかのワークツリーでチェックアウト中のブランチは消せないので、そのワークツリーも一緒に削除する
            bool withWorktree = local.Worktree != null && !local.WorktreeIsMain;
            deleteLocal = d.AddCheckBox(withWorktree ? L($"マージ後に手元のブランチ {head} とワークツリー {local.Worktree} も削除する") : L($"マージ後に手元のブランチ {head} も削除する"), settings.GitHubDeleteLocalBranchAfterMerge,
                L("手元にだけあるコミット (プルリクエストに含まれていないもの) があるときは、失わないように削除せずに残します。")
                + (local.IsCurrent ? L($"今いるブランチなので、{@base} に切り替えてから削除します。") : "")
                + (withWorktree ? L($"このブランチはワークツリー {local.Worktree} でチェックアウト中なので、ワークツリーのフォルダも削除します (タブで開いていれば閉じます)。ワークツリーにコミットしていない変更や未追跡のファイルがあるときは、ワークツリーもブランチも残します。") : "")
                + (local.Worktree != null && local.WorktreeIsMain ? L("このブランチはメインのワークツリーでチェックアウト中のため、削除できずに残ります。") : ""));
        }
        if (@base.Length > 0)
        {
            checkoutBase = d.AddCheckBox(L($"マージ後に手元を {@base} に切り替えて最新にする"), settings.GitHubCheckoutBaseAfterMerge,
                L("マージしたあと、手元を取り込み先のブランチに切り替えてプル (fast-forward) します。コミットしていない変更があるときは、切り替える前に確認します。"));
            if (deleteLocal != null && local.IsCurrent)
            {
                // 今いるブランチは消せないので、手元を削除するなら取り込み先への切り替えは必須
                bool before = checkoutBase.IsChecked == true;
                void Sync()
                {
                    bool forced = deleteLocal.IsChecked == true;
                    if (forced && checkoutBase.IsEnabled) before = checkoutBase.IsChecked == true;
                    checkoutBase.IsChecked = forced || before;
                    checkoutBase.IsEnabled = !forced;
                }
                deleteLocal.IsCheckedChanged += (_, _) => Sync();
                Sync();
            }
        }
        if (autoDelete) d.AddText(Terms.T(L($"リモートのブランチ {head} は自動で削除されます (リポジトリの設定)")), dim: true);
        else if (!sameRepo && head.Length > 0) d.AddText(Terms.T(L($"フォークからのプルリクエストのため、ブランチ {head} は削除しません。")), dim: true);

        // 同じ操作の gh コマンド (押すとコピー)
        string GhCommand() => $"gh pr merge {pr.Number} {methods[selected].Gh}" + (delete?.IsChecked == true || deleteLocal?.IsChecked == true ? " --delete-branch" : "");
        Button gh = null!;
        gh = d.AddLink(L("gh コマンド"), async () =>
        {
            if (d.Clipboard is not { } cb) return;
            await cb.SetTextAsync(GhCommand());
            ((TextBlock)gh.Content!).Text = L("gh コマンドをコピーしました");
        });
        gh.Margin = new Thickness(-4, 6, 0, 4);
        gh.PointerEntered += (_, _) => ToolTip.SetTip(gh, "$ " + GhCommand() + "\n" + L("(同じ操作を GitHub CLI で行う場合。クリックでコピー)"));

        var frames = new List<Border>();
        (string Title, string Message) filled = ("", "");
        bool messageOpen = false;
        void Update()
        {
            for (int i = 0; i < frames.Count; i++)
            {
                bool on = i == selected;
                (frames[i].BorderBrush, frames[i].Background) = (on ? Palette.Accent : Palette.BorderBrush, on ? Palette.Bg2 : Palette.Bg0);
                (frames[i].BorderThickness, frames[i].Padding) = on ? (new Thickness(2), new Thickness(8, 9)) : (new Thickness(1), new Thickness(9, 10));
            }
            var key = methods[selected].Key;
            hint.Text = Terms.T(PullMerge.Hint(key, head, @base));
            d.OkButton.Content = Terms.T(methods[selected].Label);
            title.IsEnabled = message.IsEnabled = key != "rebase";
            // 自分で書き換えていなければ、その方法の既定に入れ替える
            if (((title.Text ?? ""), (message.Text ?? "")) == filled) (title.Text, message.Text) = filled = PullMerge.DefaultMessage(key, pr, svc.Repo.Owner);
            // 説明は空なら「＋ 説明を追加」のリンクだけ (マージコミットは既定で説明が入るので開いておく)
            messageGroup.IsVisible = messageOpen || !string.IsNullOrEmpty(message.Text);
            addMessage.IsVisible = !messageGroup.IsVisible && key != "rebase";
        }
        openMessage = () => { messageOpen = true; Update(); message.Focus(); };
        for (int i = 0; i < methods.Length; i++)
        {
            int index = i;
            var frame = new Border { CornerRadius = new CornerRadius(8), Child = MergeCard(methods[i].Key, methods[i].Card, allowed[i] ? methods[i].Desc : null) };
            var card = new Button
            {
                Content = frame, Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = Brushes.Transparent, CornerRadius = new CornerRadius(8),
                Margin = new Thickness(0, 0, i == methods.Length - 1 ? 0 : 8, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsEnabled = allowed[i], Opacity = allowed[i] ? 1 : 0.45, Cursor = new Cursor(StandardCursorType.Hand),
            };
            ToolTip.SetTip(card, Terms.T(allowed[i] ? methods[i].Label + " — " + PullMerge.Hint(methods[i].Key, head, @base) : L("このリポジトリの設定で許可されていません")));
            ToolTip.SetShowOnDisabled(card, true);
            Avalonia.Automation.AutomationProperties.SetName(card, Terms.T(methods[i].Label));
            card.Click += (_, _) => { selected = index; Update(); };
            frames.Add(frame);
            cards.Children.Add(card);
        }
        Update();
        d.AddValidator(() => status.Block ? Terms.T(Plain(status.Text)) : !allowed[selected] ? L("このマージの方法はリポジトリで許可されていません。") : null);
        if (!await d.ShowAsync(Window)) return;

        var m = methods[selected];
        bool deleteBranch = delete?.IsChecked == true, removeLocal = deleteLocal?.IsChecked == true, checkout = checkoutBase?.IsChecked == true;
        settings.GitHubMergeMethod = m.Key;
        if (delete != null) settings.GitHubDeleteBranchAfterMerge = deleteBranch;
        if (deleteLocal != null) settings.GitHubDeleteLocalBranchAfterMerge = removeLocal;
        if (checkoutBase is { IsEnabled: true }) settings.GitHubCheckoutBaseAfterMerge = checkout;
        settings.Save();
        try
        {
            // 表示したときの head と違えば GitHub が拒否する (409) ので、確認していないコミットまでマージしてしまうことはない
            await client.MergePullAsync(pr.Number, m.Key, pr.Head?.Sha, title.Text?.Trim(), message.Text?.Trim());
        }
        catch (GitHubException ex)
        {
            _view.ReportGitHubError(L("マージ"), ex);
            if (ex.Status == System.Net.HttpStatusCode.Conflict) await ReloadAsync();
            return;
        }
        string? note = null;
        if (deleteBranch)
        {
            try { await client.DeleteBranchAsync(head); note = L($"リモートの {head} を削除しました"); }
            catch (GitHubException ex) { note = L($"リモートの {head} は削除できませんでした ({ex.Message})"); }
        }
        else if (autoDelete) note = L($"リモートの {head} は GitHub が自動で削除します");
        await LoadListAsync(pr.Number);
        await _view.AfterPullRequestMergedAsync(pr, m.Label, note, checkout, removeLocal);
    }

    /// <summary>状態のチップ (ok = 緑・warn = 黄・fail = 赤・plain = 灰)。tip はマウスを合わせたときの説明。</summary>
    private static Border StatusChip(string text, string kind, string tip)
    {
        var (fg, bg, glyph) = kind switch
        {
            "ok" => (Palette.DiffAddFg, Palette.DiffAddBg, "✓ "), "warn" => (Palette.StModified, Palette.BannerWarn, "⚠ "),
            "fail" => (Palette.DiffDelFg, Palette.DiffDelBg, "✗ "), _ => (Palette.TextDim, Palette.Bg3, ""),
        };
        var chip = new Border
        {
            Background = bg, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 3), Margin = new Thickness(0, 0, 6, 4),
            Child = new TextBlock { Text = glyph + Terms.T(text), FontSize = 11.5, Foreground = fg },
        };
        ToolTip.SetTip(chip, Terms.T(tip));
        return chip;
    }

    /// <summary>マージの方法のカードの中身: 図 (取り込み先の線と、プルリクエストのコミット)・名前・短い説明 (null = 許可されていない)。</summary>
    private static StackPanel MergeCard(string key, string name, string? desc)
    {
        var (baseBrush, prBrush) = (Palette.Accent, Palette.GhOpen);
        var cv = new Canvas { Width = 64, Height = 40, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6), IsHitTestVisible = false };
        void Line(string data, IBrush brush, bool dashed = false) => cv.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data), Stroke = brush, StrokeThickness = dashed ? 2 : 2.5, StrokeDashArray = dashed ? new() { 1.5, 1 } : null,
        });
        void Dot(double x, double y, IBrush brush, double r = 3.5, bool ring = false)
        {
            var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = ring ? Palette.Bg0 : brush, Stroke = brush, StrokeThickness = ring ? 2.5 : 0 };
            Canvas.SetLeft(e, x - r);
            Canvas.SetTop(e, y - r);
            cv.Children.Add(e);
        }
        Line("M6,30 H58", baseBrush);
        switch (key)
        {
            case "merge":   // 2 本の線が合流する
                Line("M14,30 C22,30 22,10 30,10 H38 C46,10 46,30 52,30", prBrush);
                Dot(30, 10, prBrush); Dot(40, 10, prBrush); Dot(14, 30, baseBrush); Dot(52, 30, baseBrush, 5, ring: true);
                break;
            case "squash":  // 3 つのコミットが 1 つにまとまる
                Dot(12, 10, prBrush, 3); Dot(22, 10, prBrush, 3); Dot(32, 10, prBrush, 3);
                Line("M36,12 L46,24", prBrush, dashed: true);
                Dot(14, 30, baseBrush); Dot(50, 30, prBrush, 5.5);
                break;
            default:        // コミットを取り込み先の先頭に付け直す
                Dot(12, 30, baseBrush); Dot(24, 30, baseBrush); Dot(40, 30, prBrush); Dot(52, 30, prBrush);
                Line("M18,10 C30,10 34,14 38,22", prBrush, dashed: true);
                Line("M34,20 L38,23 L39,18", prBrush);
                break;
        }
        return new StackPanel
        {
            Children =
            {
                cv,
                new TextBlock { Text = Terms.T(name), FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = desc != null ? Terms.T(desc) : L("設定で無効"), FontSize = 11, Foreground = Palette.TextDim, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) },
            },
        };
    }
}
