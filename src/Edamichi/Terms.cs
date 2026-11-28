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

    private sealed record Entry(string Ja, string En, string Desc);

    // 説明文 (日本語で書き、表示時に T() を通す)。並び順 = 1 つの文言に複数あるときの優先順
    private static readonly Entry[] Glossary =
    {
        new("ステージを解除", "Unstage", "ステージした変更を、次のコミットの対象から外します。ファイルの内容は変わりません。"),
        new("ステージ解除", "Unstage", "ステージした変更を、次のコミットの対象から外します。ファイルの内容は変わりません。"),
        new("チェリーピック", "Cherry-pick", "他のブランチの特定のコミットだけを、現在のブランチにコピーします。"),
        new("チェックアウト", "Checkout", "ブランチやコミットを切り替えて、作業ツリーをその状態にします。"),
        new("fast-forward", "Fast-forward", "マージコミットを作らず、ブランチの位置を前に進めるだけで取り込む方法です。"),
        new("コンフリクト", "Conflict", "同じ箇所が両方で変更され、自動で統合できない状態です。手で解決してステージします。"),
        new("ワークツリー", "Worktree", "同じリポジトリの別のブランチを、別のフォルダに同時にチェックアウトしたものです (git worktree)。切り替えずに並行して作業できます。"),
        new("作業ツリー", "Working Tree", "実際に編集しているファイルの状態です。"),
        new("スタッシュ", "Stash", "まだコミットしていない変更を一時的に退避します。あとで取り出せます。"),
        new("フェッチ", "Fetch", "リモートの最新情報を取得するだけの操作です。作業中のファイルや自分のブランチは変わりません。"),
        new("プルリクエスト", "Pull Request", "ブランチの変更を取り込んでもらうための依頼です。GitHub 上でレビューやコメントをしてからマージします。"),
        new("Issue", "Issue", "不具合・要望・作業などを記録して管理するチケットです (GitHub)。"),
        new("プル", "Pull", "フェッチしたうえで、取得した変更を現在のブランチに取り込みます (マージまたはリベース)。"),
        new("プッシュ", "Push", "自分のコミットをリモートに送って共有します。"),
        new("リベース", "Rebase", "自分のコミットを別のコミットの先頭に付け替えて、履歴を一直線にします。コミットは作り直されます。"),
        new("リバート", "Revert", "指定したコミットの変更を打ち消す新しいコミットを作ります。履歴は消えません。"),
        new("リセット", "Reset", "ブランチの位置を指定したコミットに戻します。soft / mixed / hard で変更の残し方が変わります。"),
        new("アメンド", "Amend", "直前のコミットを修正 (メッセージや内容を差し替え) します。プッシュ済みなら強制プッシュが必要です。"),
        new("ハンク", "Hunk", "差分の中のひとかたまりの変更箇所です。ハンク単位でステージできます。"),
        new("クローン", "Clone", "リモートのリポジトリを丸ごと手元にコピーします。"),
        new("マージ", "Merge", "別のブランチの変更を現在のブランチに統合します。必要に応じてマージコミットを作ります。"),
        new("上流", "Upstream", "ローカルブランチが追跡するリモートのブランチ (例: origin/main) です。プル・プッシュの既定の相手になります。"),
        new("ステージ", "Stage", "次のコミットに含める変更を選んでおくことです (インデックスに追加)。"),
        new("コミット", "Commit", "変更の記録 (スナップショット) です。メッセージ付きで履歴に保存されます。"),
        new("ブランチ", "Branch", "履歴を分けて作業を進めるための枝です。実体は特定のコミットを指す名前です。"),
        new("リモート", "Remote", "サーバーなど別の場所にある共有用のリポジトリ (例: origin) です。"),
        new("タグ", "Tag", "特定のコミットに付ける名前 (例: v1.0) です。リリースの目印に使います。"),
        new("HEAD", "HEAD", "いまチェックアウトしている位置 (コミット) を指す目印です。"),
    };

    /// <summary>文言中の Git 用語を現在の表示言語に置き換える。</summary>
    public static string T(string? ja)
    {
        if (string.IsNullOrEmpty(ja)) return ja ?? "";
        if (!English) return ja;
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
                if (!ja.Contains(e.Ja) || !seen.Add(e.En)) continue;
                // 「ステージ解除」を説明したら「ステージ」は重ねない
                if (e.En == "Stage" && seen.Contains("Unstage")) continue;
                var head = English ? $"{e.En}（{e.Ja}）" : $"{e.Ja} ({e.En})";
                lines.Add(head + ": " + T(e.Desc));
                if (lines.Count >= 2) break;
            }
        }
        if (!string.IsNullOrEmpty(extra)) lines.Add(T(extra));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }
}

/// <summary>XAML 用: Text="{l:T コミット}" → 表示言語に合わせた文言。</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string text) { Text = text; }
    public string Text { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => Terms.T(Text);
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
