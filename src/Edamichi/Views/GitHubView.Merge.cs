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

    private void UpdateMergeButton(GhItem item)
    {
        bool open = item.IsPull && item.State == "open";
        MergeButton.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (!open) return;
        var st = MergeStatus(item);
        MergeButton.ToolTip = L("プルリクエストを取り込み先にマージします (マージコミット / スカッシュ / リベース)\n") + st.Text;
        MergeButton.Opacity = st.Block ? 0.6 : 1;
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

        var d = new PromptDialog(Owner, L($"プルリクエスト {pr.NumberText} をマージ"), L("マージ"), width: 640);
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
        }
        var method = d.AddRadios(MergeMethods.Select((m, i) => (m.Label, allowed[i] ? m.Desc : L("このリポジトリの設定で許可されていません"))).ToList(), initial, Update);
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
        CheckBox? checkoutBase = null;
        if (@base.Length > 0)
            checkoutBase = d.AddCheckBox(L($"マージ後に {@base} をチェックアウトして最新にする"), settings.GitHubCheckoutBaseAfterMerge,
                L("マージしたあと、手元を取り込み先のブランチに切り替えてプル (fast-forward) します。コミットしていない変更があるときは、切り替える前に確認します。"));

        cmd = d.AddText("", dim: true, mono: true);
        cmd.Margin = new Thickness(0, 4, 0, 0);
        Update(method());
        d.AddValidator(() => status.Block ? status.Text.TrimStart('✗', ' ') : !allowed[method()] ? L("このマージの方法はリポジトリで許可されていません。") : null);
        if (!await ShowDialogAsync(d)) return;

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
