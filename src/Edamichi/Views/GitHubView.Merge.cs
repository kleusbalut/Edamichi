using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>
/// プルリクエストのマージ (Q10)。GitHub のページの「Merge pull request」と同じく、
/// マージコミット / スカッシュ / リベースを選び、マージ後に head ブランチを削除できる。
/// マージできるか (コンフリクト・保護ルール・CI・承認) を先に表示する。
/// </summary>
public partial class GitHubView
{
    private GhCheckSummary? _checkSummary;

    private static readonly (string Key, string Label, string Desc, string Gh)[] MergeMethods =
    {
        ("merge", L("マージコミットを作成"), L("コミットをすべてそのまま残し、マージコミットを 1 つ作ります (Create a merge commit)"), "--merge"),
        ("squash", L("スカッシュしてマージ"), L("すべてのコミットを 1 つにまとめて取り込みます。履歴が 1 行になります (Squash and merge)"), "--squash"),
        ("rebase", L("リベースしてマージ"), L("コミットを 1 つずつ取り込み先の先頭に付け直します。マージコミットは作りません (Rebase and merge)"), "--rebase"),
    };

    /// <summary>マージできるかの説明 (GitHub の mergeable_state)。Block = マージできない。</summary>
    private static (string Text, string Kind, bool Block) MergeStatus(GhItem pr) => (pr.Draft, pr.Mergeable, pr.MergeableState) switch
    {
        (true, _, _) or (_, _, "draft") => (L("下書き (Draft) のため、マージできません。GitHub のページで「Ready for review」にしてください"), "fail", true),
        (_, false, _) or (_, _, "dirty") => (L("✗ コンフリクトがあります。手元で取り込み先を取り込んで解決し、プッシュしてからマージしてください"), "fail", true),
        (_, _, "blocked") => (L("⚠ ブランチの保護ルールを満たしていません (必要な承認や CI のチェックが足りない可能性があります)。管理者の権限があればマージできることがあります"), "warn", false),
        (_, _, "behind") => (L("⚠ 取り込み先より古くなっています。保護ルールで最新化が必要な場合はマージできません"), "warn", false),
        (_, _, "unstable") => (L("⚠ 失敗した、または実行中の CI のチェックがあります。マージはできます"), "warn", false),
        (_, true, _) => (L("✓ コンフリクトはなく、マージできます"), "ok", false),
        _ => (L("マージできるかは GitHub がまだ確認中です。このままマージを試すこともできます"), "warn", false),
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
        MergeButton.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (item.IsMerged)
        {
            MergeBoxIcon.Background = (Brush)FindResource("Gh.Merged");
            MergeBoxGlyph.Data = (Geometry)FindResource("Icon.Merge");
            MergeBoxTitle.Text = L("マージ済み");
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

        var d = new PromptDialog(Owner, L($"プルリクエスト {pr.NumberText} をマージ"), L("マージ"), width: 680);
        d.FitToScreen();   // 結果の図が入るので、低い画面ではスクロールできるように
        d.OkButton.Style = (Style)FindResource("GhPrimaryButton");   // GitHub と同じ緑のマージのボタン
        d.AddElement(Plain($"{pr.Title}\n{head}  →  {@base}" +
                           (pr.Commits is { } c ? L($"   ({c} コミット, +{pr.Additions} −{pr.Deletions}, {pr.ChangedFiles} ファイル)") : ""), mono: false));

        // マージできるか・CI・レビュー
        var stText = d.AddText(status.Text);
        stText.Foreground = (Brush)FindResource(status.Kind switch { "ok" => "St.Added", "fail" => "St.Deleted", _ => "St.Modified" });
        stText.FontWeight = FontWeights.SemiBold;
        if (_checkSummary is { Checks.Count: > 0 } cs) d.AddText(L("チェック: ") + cs.Title + L(" ・ ") + cs.Progress + L(" (") + cs.Breakdown + L(")"), dim: true).Margin = new Thickness(0, -6, 0, 4);
        var reviewText = ReviewSummaryText();
        if (reviewText != null) d.AddText(reviewText, dim: true).Margin = new Thickness(0, 0, 0, 10);

        d.AddText(L("マージの方法")).FontWeight = FontWeights.SemiBold;
        TextBox? title = null, message = null;
        TextBlock? cmd = null;
        CheckBox? delete = null;
        CheckBox? checkoutBase = null;
        // 結果のプレビュー (追従・リベースのダイアログと同じ図)。手元のコミットから作るので、ダイアログを開いてから読み込む
        var preview = new IntegratePreview { Margin = new Thickness(0, 4, 0, 6) };
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var previewNote = new TextBlock { FontSize = 11.5, Foreground = (Brush)FindResource("TextDim"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
                                          Text = L("結果のプレビューを準備しています…") };
        IntegrateData? previewData = null;
        void RenderPreview(int m)
        {
            if (previewData == null) return;
            var sc = IntegrateScenario.PullRequestMerge(previewData, MergeMethods[m].Key, pr.NumberText,
                MergeMethods[m].Key == "squash" ? title?.Text.Trim() : null,
                delete is { IsChecked: true }, checkoutBase?.IsChecked == true);
            preview.Play(sc.Frames);
            chips.Children.Clear();
            foreach (var (text, kind) in sc.Chips) chips.Children.Add(PreviewChip(text, kind));
        }
        bool titleEdited = false, settingTitle = false;
        void Update(int m)
        {
            if (title == null || message == null || cmd == null) return;
            bool rebase = MergeMethods[m].Key == "rebase";
            title.IsEnabled = message.IsEnabled = !rebase;
            if (!titleEdited)
            {
                settingTitle = true;
                title.Text = rebase ? "" : MergeMethods[m].Key == "squash" ? $"{pr.Title} ({pr.NumberText})" : $"Merge pull request {pr.NumberText} from {pr.Head?.Repo?.FullName?.Split('/')[0] ?? _svc.Repo.Owner}/{head}";
                message.Text = MergeMethods[m].Key == "merge" ? pr.Title : "";
                settingTitle = false;
            }
            d.OkButton.Content = Terms.T(MergeMethods[m].Label);
            cmd.Text = $"$ gh pr merge {pr.Number} {MergeMethods[m].Gh}" + (delete?.IsChecked == true && delete.IsEnabled ? " --delete-branch" : "") +
                       L("   (同じ操作を GitHub CLI で行う場合)");
            RenderPreview(m);
        }
        var method = d.AddRadios(MergeMethods.Select((m, i) => (m.Label, allowed[i] ? m.Desc : L("このリポジトリの設定で許可されていません"))).ToList(), initial, Update);
        d.AddElement(preview);
        d.AddElement(chips);
        d.AddElement(previewNote);
        for (int i = 0; i < MergeMethods.Length; i++)
            if (!allowed[i])
            {
                d.LastRadios[i].IsEnabled = false;
                d.LastRadios[i].ToolTip = L("このリポジトリの設定で許可されていません");
            }
        title = d.AddTextBox(L("コミットのタイトル"), "", L("空欄なら GitHub の既定"));
        title.TextChanged += (_, _) => { if (!settingTitle) titleEdited = true; };
        message = d.AddTextBox(L("コミットの説明"), "", L("空欄なら GitHub の既定"), multiline: true);
        message.TextChanged += (_, _) => { if (!settingTitle) titleEdited = true; };

        if (sameRepo && head.Length > 0)
        {
            bool auto = repo.DeleteBranchOnMerge == true;
            delete = d.AddCheckBox(auto ? L($"マージ後にリモートのブランチ {head} を削除する (リポジトリの設定で自動的に削除されます)")
                                        : L($"マージ後にリモートのブランチ {head} を削除する (GitHub のページからあとで復元できます)"),
                                   auto || settings.GitHubDeleteBranchAfterMerge);
            delete.IsEnabled = !auto;
            delete.Checked += (_, _) => Update(method());
            delete.Unchecked += (_, _) => Update(method());
        }
        else if (head.Length > 0) d.AddText(L($"フォークからのプルリクエストのため、ブランチ {head} は削除しません。"), dim: true);
        // マージ後に取り込み先をチェックアウトして最新にする (次の作業を取り込み先から始められる)
        if (@base.Length > 0)
        {
            checkoutBase = d.AddCheckBox(L($"マージ後に {@base} をチェックアウトして最新にする"), settings.GitHubCheckoutBaseAfterMerge,
                L("マージしたあと、手元を取り込み先のブランチに切り替えてプル (fast-forward) します。コミットしていない変更があるときは、切り替える前に確認します。"));
            checkoutBase.Checked += (_, _) => RenderPreview(method());
            checkoutBase.Unchecked += (_, _) => RenderPreview(method());
        }

        cmd = d.AddText("", dim: true, mono: true);
        cmd.Margin = new Thickness(0, 4, 0, 0);
        Update(method());
        title.LostFocus += (_, _) => RenderPreview(method());   // スカッシュのコミットの名前を図にも出す
        d.AddValidator(() => status.Block ? status.Text.TrimStart('✗', ' ') : !allowed[method()] ? L("このマージの方法はリポジトリで許可されていません。") : null);
        async Task LoadPreviewAsync()
        {
            previewData = await LoadMergePreviewAsync(pr);
            if (previewData == null)
            {
                preview.Visibility = Visibility.Collapsed;
                previewNote.Text = L("このプルリクエストのコミットが手元にないため、結果の図は出せません (フェッチすると表示できます)");
                return;
            }
            previewNote.Visibility = Visibility.Collapsed;
            RenderPreview(method());
        }
        if (!await ShowDialogAsync(d, () => _ = LoadPreviewAsync())) return;

        var m = MergeMethods[method()];
        bool deleteBranch = delete is { IsEnabled: true, IsChecked: true };
        settings.GitHubMergeMethod = m.Key;
        if (delete is { IsEnabled: true }) settings.GitHubDeleteBranchAfterMerge = delete.IsChecked == true;
        bool checkout = checkoutBase?.IsChecked == true;
        if (checkoutBase != null) settings.GitHubCheckoutBaseAfterMerge = checkout;
        settings.Save();
        try
        {
            // 表示したときの head と違えば GitHub が拒否する (409) ので、確認していないコミットまでマージしてしまうことはない
            await client.MergePullAsync(pr.Number, m.Key, pr.Head?.Sha, title.Text.Trim(), message.Text.Trim());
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
        else if (delete is { IsEnabled: false, IsChecked: true }) deleteNote = L($"リモートの {head} は GitHub が自動で削除します");
        await LoadListAsync(pr.Number);
        await LoadDetailAsync(pr.Number, true);
        await _host.AfterPullRequestMergedAsync(pr, m.Label, deleteNote, checkout);
    }

    /// <summary>
    /// マージのプレビューに使う、手元のコミット。プルリクエストのコミット (refs/pull/番号/head) がなければ取ってくる。
    /// それでもなければリモートのブランチ (origin/head) を使う。取り込み先 (origin/base) がなければ null。
    /// </summary>
    private async Task<IntegrateData?> LoadMergePreviewAsync(GhItem pr)
    {
        if (_host == null || pr.Head == null || pr.Base == null) return null;
        var repo = _host.Repo;
        var remote = _host.GitHubRemoteName;
        try
        {
            string? headRev = null;
            if (pr.Head.Sha is { Length: > 0 } sha)
            {
                if (!await repo.HasCommitAsync(sha)) await repo.FetchPullHeadQuietAsync(remote, pr.Number);
                if (await repo.HasCommitAsync(sha)) headRev = sha;
            }
            if (headRev == null && await repo.HasCommitAsync($"{remote}/{pr.Head.Ref}")) headRev = $"{remote}/{pr.Head.Ref}";
            var baseRev = $"{remote}/{pr.Base.Ref}";
            if (headRev == null || !await repo.HasCommitAsync(baseRev)) return null;
            var mine = repo.ListCommitsAsync(3, $"{baseRev}..{headRev}");
            var mineCount = repo.CountCommitsAsync($"{baseRev}..{headRev}");
            var inc = repo.ListCommitsAsync(3, $"{headRev}..{baseRev}");
            var incCount = repo.CountCommitsAsync($"{headRev}..{baseRev}");
            var mergeBase = repo.MergeBaseAsync(headRev, baseRev);
            await Task.WhenAll(mine, mineCount, inc, incCount, mergeBase);
            return new IntegrateData
            {
                Cur = pr.Head.Ref,
                Other = pr.Base.Ref,
                OtherRemote = true,
                Mine = mine.Result,
                MineCount = mineCount.Result,
                Incoming = inc.Result,
                IncomingCount = incCount.Result,
                Base = mergeBase.Result,
            };
        }
        catch { return null; }
    }

    /// <summary>プレビューの要点 (追従・リベースのダイアログと同じ見た目のチップ)。</summary>
    private Border PreviewChip(string text, string kind)
    {
        Brush B(string key) => (Brush)FindResource(key);
        var fg = kind switch { "ok" => B("Diff.AddFg"), "warn" => B("St.Modified"), "bad" => B("Diff.DelFg"), "lock" => B("TextDim"), _ => B("Text") };
        var bg = kind switch { "ok" => B("Diff.AddBg"), "warn" => B("Banner.Warn"), "bad" => B("Diff.DelBg"), _ => B("Bg3") };
        return new Border
        {
            Background = bg, CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(0, 0, 6, 4),
            Child = new TextBlock { Text = Terms.T(text), FontSize = 11.5, Foreground = fg },
        };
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
}
