using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Edamichi.Dialogs;
using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>
/// プルリクエストのマージ (Q10)。GitHub のページの「Merge pull request」と同じく、
/// マージコミット / スカッシュ / リベースを図のカードで選び、マージ後に head ブランチを削除できる。
/// マージできるか (コンフリクト・保護ルール・CI・承認) は小さなチップで先に表示する。
/// </summary>
public partial class GitHubView
{
    private GhCheckSummary? _checkSummary;

    private static readonly (string Key, string Label, string Card, string Desc, string Gh)[] MergeMethods =
    {
        ("merge", L("マージコミットを作成"), L("マージコミット"), L("コミットをそのまま残す"), "--merge"),
        ("squash", L("スカッシュしてマージ"), L("スカッシュ"), L("1 つのコミットにまとめる"), "--squash"),
        ("rebase", L("リベースしてマージ"), L("リベース"), L("1 つずつ付け直す"), "--rebase"),
    };

    /// <summary>選んだ方法で何が起きるか (カードの下の 1 行)。</summary>
    private static string MergeHint(string key, string head, string @base) => key switch
    {
        "merge" => L($"{head} のコミットはそのまま残り、{@base} にマージコミットが 1 つ増えます。"),
        "squash" => L($"{@base} にコミットが 1 つ増えます。{head} の個々のコミットは {@base} の履歴に残りません。"),
        _ => L($"{head} のコミットを 1 つずつ {@base} の先頭に付け直します。マージコミットは作りません。"),
    };

    /// <summary>マージできるかの説明 (GitHub の mergeable_state)。Short = ダイアログのチップ用の短い文。Block = マージできない。</summary>
    private static (string Text, string Short, string Kind, bool Block) MergeStatus(GhItem pr) => (pr.Draft, pr.Mergeable, pr.MergeableState) switch
    {
        (true, _, _) or (_, _, "draft") => (L("下書き (Draft) のため、マージできません。GitHub のページで「Ready for review」にしてください"), L("下書き (Draft) のためマージできません"), "fail", true),
        (_, false, _) or (_, _, "dirty") => (L("✗ コンフリクトがあります。「コンフリクトを解決」から、手元で取り込み先を取り込んで解決できます"), L("コンフリクトがあります"), "fail", true),
        (_, _, "blocked") => (L("⚠ ブランチの保護ルールを満たしていません (必要な承認や CI のチェックが足りない可能性があります)。管理者の権限があればマージできることがあります"), L("保護ルール: 管理者としてマージ"), "warn", false),
        (_, _, "behind") => (L("⚠ 取り込み先より古くなっています。保護ルールで最新化が必要な場合はマージできません"), L("取り込み先より古くなっています"), "warn", false),
        (_, _, "unstable") => (L("⚠ 失敗した、または実行中の CI のチェックがあります。マージはできます"), L("失敗・実行中のチェックがあります"), "warn", false),
        (_, true, _) => (L("✓ コンフリクトはなく、マージできます"), L("コンフリクトなし"), "ok", false),
        _ => (L("マージできるかは GitHub がまだ確認中です。このままマージを試すこともできます"), L("GitHub が確認中"), "warn", false),
    };

    /// <summary>
    /// 会話の最後のマージの欄 (GitHub と同じ): オープンならマージできるか・チェック・レビューと「プルリクエストをマージ」、
    /// マージ済み / クローズならその状態。Issue では出さない。
    /// </summary>
    private void UpdateMergeBox(GhItem item)
    {
        if (!item.IsPull) { MergeBox.Visibility = Visibility.Collapsed; return; }
        MergeBox.Visibility = Visibility.Visible;
        bool open = item.State == "open";
        ResolveConflictButton.Visibility = open && !item.IsMerged && HasConflict(item) ? Visibility.Visible : Visibility.Collapsed;
        MergeButton.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (item.IsMerged)
        {
            MergeBoxIcon.Background = (Brush)FindResource("Gh.Merged");
            MergeBoxGlyph.Data = (Geometry)FindResource("Icon.Merge");
            MergeBoxTitle.Text = Terms.State("merged");
            MergeBoxDetail.Text = Terms.T(L($"{item.Head?.Ref} を {item.Base?.Ref} にマージしました ({item.MergedAt!.Value.LocalDateTime:yyyy/MM/dd HH:mm})"));
            return;
        }
        if (!open)
        {
            MergeBoxIcon.Background = (Brush)FindResource("Gh.Closed");
            MergeBoxGlyph.Data = (Geometry)FindResource("Icon.PrClosed");
            MergeBoxTitle.Text = L("マージせずにクローズしました");
            MergeBoxDetail.Text = item.ClosedAt is { } c ? L($"{c.LocalDateTime:yyyy/MM/dd HH:mm} にクローズ。「再オープン」でまたマージできるようになります") : "";
            return;
        }
        var st = MergeStatus(item);
        MergeBoxIcon.Background = (Brush)FindResource(st.Kind switch { "ok" => "Gh.Open", "fail" => "Gh.Closed", _ => "Badge.Tag" });
        MergeBoxGlyph.Data = (Geometry)FindResource("Icon.Merge");
        MergeBoxTitle.Text = st.Text.TrimStart('✓', '⚠', '✗', ' ');
        var details = new List<string>();
        if (_checkSummary is { Checks.Count: > 0 } cs) details.Add(L("チェック: ") + cs.Title + L(" ・ ") + cs.Progress);
        if (ReviewSummaryText() is { } review) details.Add(review);
        MergeBoxDetail.Text = string.Join("\n", details);
        MergeBoxDetail.Visibility = details.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        MergeButton.ToolTip = L("プルリクエストを取り込み先にマージします (マージコミット / スカッシュ / リベース)。押すとダイアログで結果を確かめられます\n") + st.Text;
        MergeButton.Opacity = st.Block ? 0.6 : 1;
    }

    /// <summary>GitHub がコンフリクトありと判定しているか (下書きでも、コンフリクトの解決はできる)。</summary>
    public static bool HasConflict(GhItem pr) => pr.Mergeable == false || pr.MergeableState == "dirty";

    private async void OnResolveConflict(object sender, RoutedEventArgs e)
    {
        if (_current is { IsPull: true } pr && _host != null) await _host.ResolvePullConflictsAsync(pr);
    }

    /// <summary>マージの欄が狭いとき (狭いウィンドウ) は、ボタンを文の下に回して、文が 1 語ずつ折り返さないようにする。</summary>
    private void OnMergeBoxSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 560;
        var dock = narrow ? Dock.Bottom : Dock.Right;
        if (DockPanel.GetDock(MergeBoxButtons) == dock) return;
        DockPanel.SetDock(MergeBoxButtons, dock);
        MergeBoxButtons.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(12, 0, 0, 0);
        MergeBoxButtons.HorizontalAlignment = narrow ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
    }

    private async void OnMerge(object sender, RoutedEventArgs e) => await MergeAsync();

    private async Task MergeAsync()
    {
        if (_current is not { IsPull: true } shown || _svc == null || _host == null) return;
        var client = await _svc.GetClientAsync();
        GhItem pr;
        GhRepo repo;
        try
        {
            // マージできるか (mergeable) は GitHub が裏で計算する。未計算 (null) なら少し待って取り直す
            var repoTask = client.GetRepoAsync();
            pr = await client.GetPullAsync(shown.Number);
            for (int i = 0; i < 4 && pr.Mergeable == null && pr.State == "open" && !App.TestMode; i++)
            {
                await Task.Delay(800);
                pr = await client.GetPullAsync(shown.Number);
            }
            repo = await repoTask;
        }
        catch (GitHubException ex) { _host.ReportGitHubError(L("マージの確認"), ex); return; }
        if (pr.State != "open")
        {
            MessageDialog.Show(Owner, L("マージ"), pr.IsMerged ? L($"{pr.NumberText} はすでにマージされています。") : L($"{pr.NumberText} はクローズされています。"));
            await ReloadKeepingTabAsync();
            return;
        }

        var status = MergeStatus(pr);
        bool sameRepo = string.Equals(pr.Head?.Repo?.FullName, _svc.Repo.FullName, StringComparison.OrdinalIgnoreCase);
        var head = pr.Head?.Ref ?? "";
        var @base = pr.Base?.Ref ?? "";
        bool[] allowed = { repo.AllowMergeCommit != false, repo.AllowSquashMerge != false, repo.AllowRebaseMerge != false };
        var settings = _host.AppSettings;
        int initial = Array.FindIndex(MergeMethods, m => m.Key == settings.GitHubMergeMethod);
        if (initial < 0 || !allowed[initial]) initial = Array.FindIndex(allowed, a => a);
        if (initial < 0) initial = 0;

        var d = new PromptDialog(Owner, L($"プルリクエスト {pr.NumberText} をマージ"), L("マージ"), width: 600);
        d.FitToScreen();   // 低い画面ではスクロールできるように
        d.OkButton.Style = (Style)FindResource("GhPrimaryButton");   // GitHub と同じ緑のマージのボタン

        // 見出し: タイトルと、ブランチ・件数
        var titleText = d.AddText(pr.Title);
        titleText.FontSize = 14.5;
        titleText.FontWeight = FontWeights.SemiBold;
        titleText.Margin = new Thickness(0, 0, 0, 2);
        var stats = pr.Commits is { } c ? L($" ・ {c} コミット ・ {pr.ChangedFiles} ファイル (+{pr.Additions} −{pr.Deletions})") : "";
        d.AddText($"{head}  →  {@base}" + stats, dim: true).Margin = new Thickness(0, 0, 0, 8);

        // マージできるか・CI・レビュー (小さなチップ。詳しい説明はマウスを合わせると出る)
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
        // 「失敗・実行中のチェックがあります」はチェックのチップと同じことなので、チェックがあれば出さない
        if (!(pr.MergeableState == "unstable" && _checkSummary is { Checks.Count: > 0 }))
            chips.Children.Add(StatusChip(status.Short, status.Kind, status.Text.TrimStart('✓', '⚠', '✗', ' ')));
        if (_checkSummary is { Checks.Count: > 0 } cs)
        {
            var (ct, ck) = cs.Fail > 0 ? (L($"チェック: 失敗 {cs.Fail} 件"), "fail")
                         : cs.Running > 0 ? (L($"チェック: 実行中 ({cs.Done}/{cs.Checks.Count})"), "warn")
                         : (L($"チェック {cs.Done}/{cs.Checks.Count} 成功"), "ok");
            chips.Children.Add(StatusChip(ct, ck, cs.Title + L(" ・ ") + cs.Progress + L(" (") + cs.Breakdown + L(")")));
        }
        if (ReviewSummaryText() is { } reviewText)
            chips.Children.Add(StatusChip(reviewText, ReviewKind(), reviewText));
        d.AddElement(chips);

        // マージの方法: 図のカード (許可されていない方法は薄くして選べない)
        var methodLabel = d.AddText(L("マージの方法"), dim: true);
        methodLabel.FontSize = 11.5;
        methodLabel.Margin = new Thickness(0, 0, 0, 6);
        TextBox? title = null, message = null;
        UIElement[] messageGroup = Array.Empty<UIElement>();
        TextBlock? addMessage = null;
        CheckBox? delete = null, deleteLocal = null;
        CheckBox? checkoutBase = null;
        var local = sameRepo && head.Length > 0 ? _host.LocalBranchState(head) : (Exists: false, IsCurrent: false, Worktree: null, WorktreeIsMain: false);
        bool autoDelete = sameRepo && head.Length > 0 && repo.DeleteBranchOnMerge == true;
        int selected = initial;
        var hint = new TextBlock { FontSize = 11.5, Foreground = (Brush)FindResource("TextDim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14) };
        var cardGrid = new UniformGrid { Rows = 1, Columns = MergeMethods.Length };
        var frames = new List<Border>();
        string GhCommand() => $"gh pr merge {pr.Number} {MergeMethods[selected].Gh}" + (delete is { IsChecked: true } || deleteLocal is { IsChecked: true } ? " --delete-branch" : "");
        bool titleEdited = false, settingTitle = false, messageOpen = false;
        void Update()
        {
            for (int i = 0; i < frames.Count; i++)
            {
                bool on = i == selected;
                frames[i].BorderBrush = (Brush)FindResource(on ? "Accent" : "BorderBrush");
                frames[i].Background = (Brush)FindResource(on ? "Bg2" : "Bg0");
                frames[i].BorderThickness = new Thickness(on ? 2 : 1);
                frames[i].Padding = on ? new Thickness(8, 9, 8, 9) : new Thickness(9, 10, 9, 10);
            }
            var key = MergeMethods[selected].Key;
            hint.Text = Terms.T(MergeHint(key, head, @base));
            d.OkButton.Content = Terms.T(MergeMethods[selected].Label);
            if (title == null || message == null) return;
            bool rebase = key == "rebase";
            title.IsEnabled = message.IsEnabled = !rebase;
            if (!titleEdited)
            {
                settingTitle = true;
                title.Text = rebase ? "" : key == "squash" ? $"{pr.Title} ({pr.NumberText})" : $"Merge pull request {pr.NumberText} from {pr.Head?.Repo?.FullName?.Split('/')[0] ?? _svc.Repo.Owner}/{head}";
                message.Text = key == "merge" ? pr.Title : "";
                settingTitle = false;
            }
            // 説明は空なら「＋ 説明を追加」のリンクだけ (マージコミットは既定で説明が入るので開いておく)
            bool showMessage = messageOpen || message.Text.Length > 0;
            PromptDialog.ShowGroup(messageGroup, showMessage);
            if (addMessage != null) addMessage.Visibility = showMessage || rebase ? Visibility.Collapsed : Visibility.Visible;
        }
        for (int i = 0; i < MergeMethods.Length; i++)
        {
            int index = i;
            var frame = new Border { CornerRadius = new CornerRadius(8), Child = MergeCard(MergeMethods[i].Key, MergeMethods[i].Card, allowed[i] ? MergeMethods[i].Desc : null) };
            var card = new Button
            {
                Content = frame,
                Cursor = allowed[i] ? Cursors.Hand : Cursors.Arrow,
                Margin = new Thickness(0, 0, i == MergeMethods.Length - 1 ? 0 : 8, 0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) },
                ToolTip = Terms.T(allowed[i] ? MergeMethods[i].Label + " — " + MergeHint(MergeMethods[i].Key, head, @base) : L("このリポジトリの設定で許可されていません")),
                IsEnabled = allowed[i],
                Opacity = allowed[i] ? 1 : 0.45,
            };
            ToolTipService.SetShowOnDisabled(card, true);
            System.Windows.Automation.AutomationProperties.SetName(card, Terms.T(MergeMethods[i].Label));
            card.Click += (_, _) => { selected = index; Update(); };
            frames.Add(frame);
            cardGrid.Children.Add(card);
        }
        d.AddElement(cardGrid);
        d.AddElement(hint);

        title = d.AddTextBox(L("コミットのタイトル"), "", L("空欄なら GitHub の既定"));
        title.TextChanged += (_, _) => { if (!settingTitle) titleEdited = true; };
        title.Margin = new Thickness(0, 0, 0, 6);
        addMessage = new TextBlock
        {
            Text = L("＋ 説明を追加"), Foreground = (Brush)FindResource("Accent"), Cursor = Cursors.Hand,
            Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Left,
        };
        d.AddElement(addMessage);
        messageGroup = d.AddGroup(() => message = d.AddTextBox(L("コミットの説明"), "", L("空欄なら GitHub の既定"), multiline: true)).ToArray();
        message!.TextChanged += (_, _) => { if (!settingTitle) titleEdited = true; };
        addMessage.MouseLeftButtonUp += (_, _) =>
        {
            messageOpen = true;
            PromptDialog.ShowGroup(messageGroup, true);
            addMessage.Visibility = Visibility.Collapsed;
            message.Focus();
        };

        // マージのあと
        d.AddElement(new Border { Height = 1, Background = (Brush)FindResource("BorderBrush"), Margin = new Thickness(0, 2, 0, 10) });
        if (sameRepo && head.Length > 0 && !autoDelete)
        {
            delete = d.AddCheckBox(L($"マージ後にリモートのブランチ {head} を削除する (GitHub のページからあとで復元できます)"), settings.GitHubDeleteBranchAfterMerge);
            delete.Margin = new Thickness(0, 2, 0, 4);   // マージのあとの 3 つのチェックは同じ間隔で
        }
        if (local.Exists)
        {
            // スカッシュ / リベースでは手元のブランチが「マージ済み」と見なされず残り続けるので、ここで一緒に片付ける
            // ほかのワークツリーでチェックアウト中のブランチは消せないので、そのワークツリーも一緒に削除する
            bool withWorktree = local.Worktree != null && !local.WorktreeIsMain;
            deleteLocal = d.AddCheckBox(withWorktree
                    ? L($"マージ後に手元のブランチ {head} とワークツリー {local.Worktree} も削除する")
                    : L($"マージ後に手元のブランチ {head} も削除する"),
                settings.GitHubDeleteLocalBranchAfterMerge,
                L("手元にだけあるコミット (プルリクエストに含まれていないもの) があるときは、失わないように削除せずに残します。") +
                (local.IsCurrent ? L($"今いるブランチなので、{@base} に切り替えてから削除します。") : "") +
                (withWorktree ? L($"このブランチはワークツリー {local.Worktree} でチェックアウト中なので、ワークツリーのフォルダも削除します (タブで開いていれば閉じます)。ワークツリーにコミットしていない変更や未追跡のファイルがあるときは、ワークツリーもブランチも残します。") : "") +
                (local.Worktree != null && local.WorktreeIsMain ? L("このブランチはメインのワークツリーでチェックアウト中のため、削除できずに残ります。") : ""));
            deleteLocal.Margin = new Thickness(0, 2, 0, 4);
        }
        if (@base.Length > 0)
        {
            checkoutBase = d.AddCheckBox(L($"マージ後に手元を {@base} に切り替えて最新にする"), settings.GitHubCheckoutBaseAfterMerge,
                L("マージしたあと、手元を取り込み先のブランチに切り替えてプル (fast-forward) します。コミットしていない変更があるときは、切り替える前に確認します。"));
            checkoutBase.Margin = new Thickness(0, 2, 0, 4);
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
                deleteLocal.Checked += (_, _) => Sync();
                deleteLocal.Unchecked += (_, _) => Sync();
                Sync();
            }
        }
        if (autoDelete) d.AddText(L($"リモートのブランチ {head} は自動で削除されます (リポジトリの設定)"), dim: true).FontSize = 11.5;
        else if (!sameRepo && head.Length > 0) d.AddText(L($"フォークからのプルリクエストのため、ブランチ {head} は削除しません。"), dim: true).FontSize = 11.5;

        // 同じ操作の gh コマンド (左下の控えめなリンク。クリックでコピー)
        var ghLink = new TextBlock
        {
            Text = L("gh コマンド"), FontSize = 11.5, Foreground = (Brush)FindResource("TextDim"), Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
        };
        ghLink.ToolTipOpening += (_, _) => ghLink.ToolTip = "$ " + GhCommand() + "\n" + L("(同じ操作を GitHub CLI で行う場合。クリックでコピー)");
        ghLink.ToolTip = "$ gh pr merge";
        ghLink.MouseLeftButtonUp += (_, _) =>
        {
            try { Clipboard.SetText(GhCommand()); ghLink.Text = L("gh コマンドをコピーしました"); } catch { }
        };
        d.SetFooterLeft(ghLink);

        Update();
        d.AddValidator(() => status.Block ? status.Text.TrimStart('✗', ' ') : !allowed[selected] ? L("このマージの方法はリポジトリで許可されていません。") : null);
        if (!await ShowDialogAsync(d)) return;
        Func<int> method = () => selected;

        var m = MergeMethods[method()];
        bool deleteBranch = delete is { IsChecked: true };
        settings.GitHubMergeMethod = m.Key;
        if (delete != null) settings.GitHubDeleteBranchAfterMerge = delete.IsChecked == true;
        bool removeLocal = deleteLocal?.IsChecked == true;
        if (deleteLocal != null) settings.GitHubDeleteLocalBranchAfterMerge = removeLocal;
        bool checkout = checkoutBase?.IsChecked == true;
        if (checkoutBase is { IsEnabled: true }) settings.GitHubCheckoutBaseAfterMerge = checkout;
        settings.Save();
        try
        {
            // 表示したときの head と違えば GitHub が拒否する (409) ので、確認していないコミットまでマージしてしまうことはない
            await client.MergePullAsync(pr.Number, m.Key, pr.Head?.Sha, title.Text.Trim(), message!.Text.Trim());
        }
        catch (GitHubException ex)
        {
            _host.ReportGitHubError(L("マージ"), ex);
            if (ex.Status == System.Net.HttpStatusCode.Conflict) await ReloadKeepingTabAsync();
            return;
        }
        string? deleteNote = null;
        if (deleteBranch)
        {
            try { await client.DeleteBranchAsync(head); deleteNote = L($"リモートの {head} を削除しました"); }
            catch (GitHubException ex) { deleteNote = L($"リモートの {head} は削除できませんでした ({ex.Message})"); }
        }
        else if (autoDelete) deleteNote = L($"リモートの {head} は GitHub が自動で削除します");
        await LoadListAsync(pr.Number);
        await LoadDetailAsync(pr.Number, true);
        await _host.AfterPullRequestMergedAsync(pr, m.Label, deleteNote, checkout, removeLocal);
    }

    /// <summary>状態のチップ (ok = 緑・warn = 黄・fail = 赤・plain = 灰)。tip はマウスを合わせたときの説明。</summary>
    private Border StatusChip(string text, string kind, string tip)
    {
        Brush B(string key) => (Brush)FindResource(key);
        var fg = kind switch { "ok" => B("Diff.AddFg"), "warn" => B("St.Modified"), "fail" => B("Diff.DelFg"), _ => B("TextDim") };
        var bg = kind switch { "ok" => B("Diff.AddBg"), "warn" => B("Banner.Warn"), "fail" => B("Diff.DelBg"), _ => B("Bg3") };
        var glyph = kind switch { "ok" => "✓ ", "fail" => "✗ ", "warn" => "⚠ ", _ => "" };
        return new Border
        {
            Background = bg, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 3), Margin = new Thickness(0, 0, 6, 4),
            Child = new TextBlock { Text = glyph + Terms.T(text), FontSize = 11.5, Foreground = fg },
            ToolTip = Terms.Tip(tip) ?? Terms.T(tip),
        };
    }

    /// <summary>マージの方法のカードの中身: 図 (取り込み先の線と、プルリクエストのコミット)・名前・短い説明 (null = 許可されていない)。</summary>
    private FrameworkElement MergeCard(string key, string name, string? desc)
    {
        var baseBrush = (Brush)FindResource("Accent");
        var prBrush = (Brush)FindResource("Gh.Open");
        var bg = (Brush)FindResource("Bg0");
        var cv = new Canvas { Width = 64, Height = 40, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6), IsHitTestVisible = false };
        void Line(string data, Brush brush, bool dashed = false)
        {
            var p = new System.Windows.Shapes.Path { Data = Geometry.Parse(data), Stroke = brush, StrokeThickness = dashed ? 2 : 2.5 };
            if (dashed) p.StrokeDashArray = new DoubleCollection { 1.5, 1 };
            cv.Children.Add(p);
        }
        void Dot(double x, double y, Brush brush, double r = 3.5, bool ring = false)
        {
            var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = ring ? bg : brush, Stroke = brush, StrokeThickness = ring ? 2.5 : 0 };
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
        var panel = new StackPanel { Children = { cv } };
        panel.Children.Add(new TextBlock { Text = Terms.T(name), FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Text"), HorizontalAlignment = HorizontalAlignment.Center });
        var sub = new TextBlock
        {
            FontSize = 11, Foreground = (Brush)FindResource("TextDim"), HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
        };
        if (desc != null) sub.Text = Terms.T(desc);
        else
        {
            // 鍵のアイコン (アイコンのフォント) + 「設定で無効」
            sub.Inlines.Add(new System.Windows.Documents.Run(char.ConvertFromUtf32(0xE72E)) { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10 });
            sub.Inlines.Add(new System.Windows.Documents.Run(" " + L("設定で無効")));
        }
        panel.Children.Add(sub);
        return panel;
    }

    /// <summary>レビューのチップの色: 変更の要求があれば fail、承認があれば ok、どちらもなければ plain。</summary>
    private string ReviewKind()
    {
        var latest = _reviews.Where(r => r.State is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED")
            .GroupBy(r => r.User?.Login ?? "").Select(g => g.OrderBy(r => r.SubmittedAt).Last().State).ToList();
        return latest.Contains("CHANGES_REQUESTED") ? "fail" : latest.Contains("APPROVED") ? "ok" : "plain";
    }

    /// <summary>レビューの状況 (人ごとの最新の承認 / 変更の要求)。</summary>
    private string? ReviewSummaryText()
    {
        var latest = _reviews.Where(r => r.State is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED")
            .GroupBy(r => r.User?.Login ?? "")
            .Select(g => g.OrderBy(r => r.SubmittedAt).Last())
            .ToList();
        var ok = latest.Where(r => r.State == "APPROVED").Select(r => r.User?.Login).ToList();
        var ng = latest.Where(r => r.State == "CHANGES_REQUESTED").Select(r => r.User?.Login).ToList();
        if (ok.Count == 0 && ng.Count == 0) return _current?.RequestedReviewers.Count > 0 ? L("レビュー: まだ承認されていません") : null;
        return L("レビュー: ") + string.Join(L(" ・ "), new[]
        {
            ok.Count > 0 ? L($"承認 {ok.Count} 人 ({string.Join(", ", ok)})") : null,
            ng.Count > 0 ? L($"変更を要求 {ng.Count} 人 ({string.Join(", ", ng)})") : null,
        }.Where(s => s != null));
    }

    // ---- テスト用
    public Task MergeForTestAsync() => MergeAsync();

    /// <summary>テスト用: 表示中のプルリクエストの「コンフリクトを解決」の案内を開く。</summary>
    public Task ResolveConflictForTestAsync() => _current is { IsPull: true } pr && _host != null ? _host.ResolvePullConflictsAsync(pr) : Task.CompletedTask;
}
