namespace Edamichi.GitHub;

/// <summary>プルリクエストのマージの方法・できるかどうか・レビューとチェックの要約 (画面に依存しない部分)。</summary>
public static class PullMerge
{
    public static (string Key, string Label, string Card, string Desc, string Gh)[] Methods => new[]
    {
        ("merge", L("マージコミットを作成"), L("マージコミット"), L("コミットをそのまま残す"), "--merge"),
        ("squash", L("スカッシュしてマージ"), L("スカッシュ"), L("1 つのコミットにまとめる"), "--squash"),
        ("rebase", L("リベースしてマージ"), L("リベース"), L("1 つずつ付け直す"), "--rebase"),
    };

    /// <summary>選んだ方法で何が起きるか (カードの下の 1 行)。</summary>
    public static string Hint(string key, string head, string @base) => key switch
    {
        "merge" => L($"{head} のコミットはそのまま残り、{@base} にマージコミットが 1 つ増えます。"),
        "squash" => L($"{@base} にコミットが 1 つ増えます。{head} の個々のコミットは {@base} の履歴に残りません。"),
        _ => L($"{head} のコミットを 1 つずつ {@base} の先頭に付け直します。マージコミットは作りません。"),
    };

    /// <summary>GitHub の既定と同じ、コミットのタイトルと説明 (リベースではコミットを作らないので空)。</summary>
    public static (string Title, string Message) DefaultMessage(string key, GhItem pr, string repoOwner) => key switch
    {
        "rebase" => ("", ""),
        "squash" => ($"{pr.Title} ({pr.NumberText})", ""),
        _ => ($"Merge pull request {pr.NumberText} from {pr.Head?.Repo?.FullName?.Split('/')[0] ?? repoOwner}/{pr.Head?.Ref}", pr.Title),
    };

    /// <summary>マージできるかの説明 (GitHub の mergeable_state)。Short = ダイアログのチップ用の短い文。Block = マージできない。</summary>
    public static (string Text, string Short, string Kind, bool Block) Status(GhItem pr) => (pr.Draft, pr.Mergeable, pr.MergeableState) switch
    {
        (true, _, _) or (_, _, "draft") => (L("下書き (Draft) のため、マージできません。GitHub のページで「Ready for review」にしてください"), L("下書き (Draft) のためマージできません"), "fail", true),
        (_, false, _) or (_, _, "dirty") => (L("✗ コンフリクトがあります。「コンフリクトを解決」から、手元で取り込み先を取り込んで解決できます"), L("コンフリクトがあります"), "fail", true),
        (_, _, "blocked") => (L("⚠ ブランチの保護ルールを満たしていません (必要な承認や CI のチェックが足りない可能性があります)。管理者の権限があればマージできることがあります"), L("保護ルール: 管理者としてマージ"), "warn", false),
        (_, _, "behind") => (L("⚠ 取り込み先より古くなっています。保護ルールで最新化が必要な場合はマージできません"), L("取り込み先より古くなっています"), "warn", false),
        (_, _, "unstable") => (L("⚠ 失敗した、または実行中の CI のチェックがあります。マージはできます"), L("失敗・実行中のチェックがあります"), "warn", false),
        (_, true, _) => (L("✓ コンフリクトはなく、マージできます"), L("コンフリクトなし"), "ok", false),
        _ => (L("マージできるかは GitHub がまだ確認中です。このままマージを試すこともできます"), L("GitHub が確認中"), "warn", false),
    };

    /// <summary>GitHub がコンフリクトありと判定しているか (下書きでも、コンフリクトの解決はできる)。</summary>
    public static bool HasConflict(GhItem pr) => pr.Mergeable == false || pr.MergeableState == "dirty";

    /// <summary>人ごとの、最新の承認 / 変更の要求。</summary>
    private static List<GhReview> Latest(IEnumerable<GhReview> reviews) => reviews.Where(r => r.State is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED")
        .GroupBy(r => r.User?.Login ?? "").Select(g => g.OrderBy(r => r.SubmittedAt).Last()).ToList();

    /// <summary>レビューのチップの色: 変更の要求があれば fail、承認があれば ok、どちらもなければ plain。</summary>
    public static string ReviewKind(IEnumerable<GhReview> reviews)
    {
        var latest = Latest(reviews);
        return latest.Any(r => r.State == "CHANGES_REQUESTED") ? "fail" : latest.Any(r => r.State == "APPROVED") ? "ok" : "plain";
    }

    /// <summary>レビューの状況 (人ごとの最新の承認 / 変更の要求)。</summary>
    public static string? ReviewSummary(IEnumerable<GhReview> reviews, GhItem? pr)
    {
        var latest = Latest(reviews);
        var ok = latest.Where(r => r.State == "APPROVED").Select(r => r.User?.Login).ToList();
        var ng = latest.Where(r => r.State == "CHANGES_REQUESTED").Select(r => r.User?.Login).ToList();
        if (ok.Count == 0 && ng.Count == 0) return pr?.RequestedReviewers.Count > 0 ? L("レビュー: まだ承認されていません") : null;
        return L("レビュー: ") + string.Join(L(" ・ "), new[]
        {
            ok.Count > 0 ? L($"承認 {ok.Count} 人 ({string.Join(", ", ok)})") : null,
            ng.Count > 0 ? L($"変更を要求 {ng.Count} 人 ({string.Join(", ", ng)})") : null,
        }.Where(s => s != null));
    }

    /// <summary>見出しのチェックのチップ: 「チェック完了・9/9」のように短く (詳しくはマウスを合わせると出る)。</summary>
    public static string ChecksLabel(string key, int done, int total) =>
        (key switch { "fail" => L("チェック失敗"), "running" => L("チェック実行中"), _ => L("チェック完了") }) + (Loc.English ? " · " : "・") + $"{done}/{total}";
}
