using System.Text;
using System.Windows.Markup;

namespace Edamichi;

/// <summary>
/// Git 用語の表示 (英語 / 日本語) と、マウスオーバー用の簡単な説明。
/// UI の文言は日本語 (カタカナ) で書き、表示時に T() で用語だけを置き換える。
/// </summary>
public static class Terms
{
    /// <summary>true: Git 用語を英語 (Commit, Push …) で表示 / false: カタカナ (コミット, プッシュ …)。</summary>
    public static bool English { get; set; } = true;

    // 置き換え表。長い語・複合語を先に並べる (先に置き換わったものは後の語に再マッチしない)
    private static readonly (string Ja, string En)[] Words =
    {
        ("プルリクエスト", "Pull Request"),
        ("未ステージ", "Unstaged"),
        ("ステージ済み", "Staged"),
        ("ステージを解除", "Unstage"),
        ("ステージ解除", "Unstage"),
        ("チェリーピック", "Cherry-pick"),
        ("チェックアウト", "Checkout"),
        ("コンフリクト", "Conflict"),
        ("ワークツリー", "Worktree"),
        ("リポジトリ", "Repository"),
        ("作業ツリー", "Working Tree"),
        ("スタッシュ", "Stash"),
        ("フェッチ", "Fetch"),
        ("プッシュ", "Push"),
        ("リベース", "Rebase"),
        ("リバート", "Revert"),
        ("リセット", "Reset"),
        ("アメンド", "Amend"),
        ("クローン", "Clone"),
        ("コミット", "Commit"),
        ("ブランチ", "Branch"),
        ("リモート", "Remote"),
        ("ステージ", "Stage"),
        ("マージ", "Merge"),
        ("ハンク", "Hunk"),
        ("タグ", "Tag"),
        ("上流", "Upstream"),
        ("プル", "Pull"),
    };

    private sealed record Entry(string Ja, string En, string Desc, string EnDesc);

    // 説明文 (日本語で書き、表示時に T() を通す)。並び順 = 1 つの文言に複数あるときの優先順
    private static readonly Entry[] Glossary =
    {
        new("ステージを解除", "Unstage", "ステージした変更を、次のコミットの対象から外します。ファイルの内容は変わりません。", "Removes staged changes from the next commit. The files themselves do not change."),
        new("ステージ解除", "Unstage", "ステージした変更を、次のコミットの対象から外します。ファイルの内容は変わりません。", "Removes staged changes from the next commit. The files themselves do not change."),
        new("チェリーピック", "Cherry-pick", "他のブランチの特定のコミットだけを、現在のブランチにコピーします。", "Copies a specific commit from another branch onto the current branch."),
        new("チェックアウト", "Checkout", "ブランチやコミットを切り替えて、作業ツリーをその状態にします。", "Switches to a branch or commit and updates the working tree to match it."),
        new("fast-forward", "Fast-forward", "マージコミットを作らず、ブランチの位置を前に進めるだけで取り込む方法です。", "Brings in changes by just moving the branch forward, without creating a merge commit."),
        new("コンフリクト", "Conflict", "同じ箇所が両方で変更され、自動で統合できない状態です。手で解決してステージします。", "The same lines were changed on both sides and cannot be combined automatically. Resolve them by hand, then stage the result."),
        new("ワークツリー", "Worktree", "同じリポジトリの別のブランチを、別のフォルダに同時にチェックアウトしたものです (git worktree)。切り替えずに並行して作業できます。", "Another branch of the same repository checked out in a separate folder at the same time (git worktree). Lets you work in parallel without switching."),
        new("作業ツリー", "Working Tree", "実際に編集しているファイルの状態です。", "The files as you are editing them right now."),
        new("スタッシュ", "Stash", "まだコミットしていない変更を一時的に退避します。あとで取り出せます。", "Temporarily sets aside changes you have not committed yet. You can bring them back later."),
        new("フェッチ", "Fetch", "リモートの最新情報を取得するだけの操作です。作業中のファイルや自分のブランチは変わりません。", "Only downloads the latest information from the remote. Your files and your own branches do not change."),
        new("プルリクエスト", "Pull Request", "ブランチの変更を取り込んでもらうための依頼です。GitHub 上でレビューやコメントをしてからマージします。", "A request to have your branch's changes merged. It is reviewed and discussed on GitHub before merging."),
        new("Issue", "Issue", "不具合・要望・作業などを記録して管理するチケットです (GitHub)。", "A ticket for tracking bugs, requests and tasks (GitHub)."),
        new("プル", "Pull", "フェッチしたうえで、取得した変更を現在のブランチに取り込みます (マージまたはリベース)。", "Fetches, then brings the downloaded changes into the current branch (by merge or rebase)."),
        new("プッシュ", "Push", "自分のコミットをリモートに送って共有します。", "Sends your commits to the remote to share them."),
        new("リベース", "Rebase", "自分のコミットを別のコミットの先頭に付け替えて、履歴を一直線にします。コミットは作り直されます。", "Moves your commits on top of another commit to keep history in a straight line. The commits are recreated."),
        new("リバート", "Revert", "指定したコミットの変更を打ち消す新しいコミットを作ります。履歴は消えません。", "Creates a new commit that undoes the changes of the chosen commit. History is kept."),
        new("リセット", "Reset", "ブランチの位置を指定したコミットに戻します。soft / mixed / hard で変更の残し方が変わります。", "Moves the branch back to the chosen commit. soft / mixed / hard decide what happens to your changes."),
        new("アメンド", "Amend", "直前のコミットを修正 (メッセージや内容を差し替え) します。プッシュ済みなら強制プッシュが必要です。", "Rewrites the last commit (replaces its message or contents). Needs a force push if it was already pushed."),
        new("ハンク", "Hunk", "差分の中のひとかたまりの変更箇所です。ハンク単位でステージできます。", "One block of changes within a diff. You can stage changes hunk by hunk."),
        new("クローン", "Clone", "リモートのリポジトリを丸ごと手元にコピーします。", "Copies a whole remote repository to your computer."),
        new("マージ", "Merge", "別のブランチの変更を現在のブランチに統合します。必要に応じてマージコミットを作ります。", "Combines the changes of another branch into the current branch, creating a merge commit when needed."),
        new("上流", "Upstream", "ローカルブランチが追跡するリモートのブランチ (例: origin/main) です。プル・プッシュの既定の相手になります。", "The remote branch a local branch tracks (e.g. origin/main). It is the default target for pull and push."),
        new("ステージ", "Stage", "次のコミットに含める変更を選んでおくことです (インデックスに追加)。", "Choosing the changes to include in the next commit (adding them to the index)."),
        new("コミット", "Commit", "変更の記録 (スナップショット) です。メッセージ付きで履歴に保存されます。", "A recorded snapshot of changes, saved in history with a message."),
        new("ブランチ", "Branch", "履歴を分けて作業を進めるための枝です。実体は特定のコミットを指す名前です。", "A line of work that splits off from history. It is just a name that points at a commit."),
        new("リモート", "Remote", "サーバーなど別の場所にある共有用のリポジトリ (例: origin) です。", "A shared repository somewhere else, such as a server (e.g. origin)."),
        new("タグ", "Tag", "特定のコミットに付ける名前 (例: v1.0) です。リリースの目印に使います。", "A name given to a specific commit (e.g. v1.0), often used to mark releases."),
        new("HEAD", "HEAD", "いまチェックアウトしている位置 (コミット) を指す目印です。", "Marks the position (commit) you currently have checked out."),
    };

    /// <summary>文言中の Git 用語を現在の表示言語に置き換える。</summary>
    public static string T(string? ja)
    {
        if (string.IsNullOrEmpty(ja)) return ja ?? "";
        // 画面が英語のときは、文言全体の訳を優先する (なければ用語だけ英語に)
        if (Loc.English && Loc.Find(ja) is { } whole) return whole;
        if (!English && !Loc.English) return ja;
        var s = ja;
        foreach (var (j, e) in Words)
            if (s.Contains(j)) s = s.Replace(j, "\u0001" + e + "\u0002");
        if (s.IndexOf('\u0001') < 0) return s;

        // 英単語同士は空白で区切り、英単語と日本語の文字の間にも空白を入れる
        var sb = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\u0001')
            {
                if (sb.Length > 0 && (IsCjkLetter(sb[^1]) || sb[^1] == '\u0002')) sb.Append(' ');
                continue;
            }
            if (c == '\u0002')
            {
                if (i + 1 < s.Length && (IsCjkLetter(s[i + 1]) || s[i + 1] == '\u0001')) sb.Append(' ');
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString().Replace("\u0002", "");
    }

    private static bool IsCjkLetter(char c) =>
        (c >= 'ぁ' && c <= 'ゖ') || (c >= 'ァ' && c <= 'ヺ') || (c >= '一' && c <= '鿿');

    /// <summary>文言に含まれる Git 用語の説明 (最大 2 語) を返す。extra は末尾に付け足す補足 (ショートカットなど)。</summary>
    public static string? Tip(string? ja, string? extra = null)
    {
        var lines = new List<string>();
        if (!string.IsNullOrEmpty(ja))
        {
            var seen = new HashSet<string>();
            foreach (var e in Glossary)
            {
                // 英語の画面では、訳した文言 (英単語) でも見つける
                bool hit = ja.Contains(e.Ja) || Loc.English && ContainsWord(ja, e.En);
                if (!hit || !seen.Add(e.En)) continue;
                // 「ステージ解除」を説明したら「ステージ」は重ねない
                if (e.En == "Stage" && seen.Contains("Unstage")) continue;
                if (Loc.English)
                {
                    lines.Add(e.En + ": " + e.EnDesc);
                    if (lines.Count >= 2) break;
                    continue;
                }
                var head = English ? $"{e.En}（{e.Ja}）" : $"{e.Ja} ({e.En})";
                lines.Add(head + ": " + T(e.Desc));
                if (lines.Count >= 2) break;
            }
        }
        if (!string.IsNullOrEmpty(extra)) lines.Add(T(extra));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>英単語として含むか (大文字小文字を区別しない。"Stage" は "Unstage" の中では数えない)。</summary>
    private static bool ContainsWord(string text, string word)
    {
        int i = 0;
        while ((i = text.IndexOf(word, i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            int end = i + word.Length;
            bool startOk = i == 0 || !char.IsLetter(text[i - 1]);
            bool endOk = end >= text.Length || !char.IsLetter(text[end]) || text[end] is 's' or 'd' or 'r';
            if (startOk && endOk) return true;
            i = end;
        }
        return false;
    }
}

/// <summary>XAML 用: Text="{l:T コミット}" → 表示言語に合わせた文言。</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) { Text = text; }
    public string Text { get; set; } = "";
    /// <summary>英語の画面ではこれを使う (同じ日本語でも場所によって訳を変えたいとき。例: 見出しは複数形)。</summary>
    public string? En { get; set; }
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.English && En != null ? En : Terms.T(Text);
}

/// <summary>XAML 用: ToolTip="{l:Tip プル, Extra='Ctrl+Shift+L'}" → 用語の説明 + 補足。</summary>
public sealed class TipExtension : MarkupExtension
{
    public TipExtension() { }
    public TipExtension(string text) { Text = text; }
    public string Text { get; set; } = "";
    public string? Extra { get; set; }
    public override object? ProvideValue(IServiceProvider serviceProvider) => Terms.Tip(Text, Extra);
}
