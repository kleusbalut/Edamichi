namespace Edamichi.GitHub;

/// <summary>
/// プルリクエスト / Issue の出来事 (Timeline API: GET /repos/{owner}/{repo}/issues/{n}/timeline)。
/// ラベル・担当・レビューの依頼・クローズ・マージ・タイトルの変更・参照・コミットなど (コメントとレビューは別に取得する)。
/// </summary>
public sealed class GhTimelineEvent
{
    public string Event { get; set; } = "";
    public GhUser? Actor { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public GhLabel? Label { get; set; }
    public GhUser? Assignee { get; set; }
    public GhUser? RequestedReviewer { get; set; }
    public GhTeam? RequestedTeam { get; set; }
    public GhRename? Rename { get; set; }
    public GhMilestone? Milestone { get; set; }
    /// <summary>closed / referenced / merged: そのコミット。</summary>
    public string? CommitId { get; set; }
    /// <summary>closed (Issue): completed / not_planned / reopened。</summary>
    public string? StateReason { get; set; }
    /// <summary>committed: コミットの SHA・メッセージ・作成者 (actor ではなく author)。</summary>
    public string? Sha { get; set; }
    public string? Message { get; set; }
    public GhGitActor? Author { get; set; }
    /// <summary>cross-referenced: 参照した側 (別の Issue / プルリクエスト)。</summary>
    public GhTimelineSource? Source { get; set; }

    /// <summary>出来事の日時 (committed は作成者の日時)。</summary>
    public DateTimeOffset? At => CreatedAt ?? Author?.Date;
}

public sealed class GhTeam
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
}

public sealed class GhRename
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

public sealed class GhMilestone
{
    public string Title { get; set; } = "";
}

public sealed class GhGitActor
{
    public string Name { get; set; } = "";
    public DateTimeOffset? Date { get; set; }
}

public sealed class GhTimelineSource
{
    public string Type { get; set; } = "";
    public GhTimelineSourceIssue? Issue { get; set; }
}

public sealed class GhTimelineSourceIssue
{
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string HtmlUrl { get; set; } = "";
    public string State { get; set; } = "";
    public object? PullRequest { get; set; }
    public GhRepo? Repository { get; set; }
}
