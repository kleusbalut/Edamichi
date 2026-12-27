namespace Edamichi.Git;

/// <summary>git と gh の失敗の説明。</summary>
public static class GitErrors
{
    /// <summary>よくある失敗を日本語で説明する (該当しなければ null = git の 1 行目を表示)。</summary>
    public static string? Explain(string output)
    {
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (TagClobber.IsClobber(output))
            return L($"手元のタグとリモートの同じ名前のタグが、別のコミットを指しています ({string.Join(", ", TagClobber.Parse(output).Select(t => t.Name))})");
        if (LargeFilePush.IsRejected(output))
        {
            var bigNames = string.Join(", ", LargeFilePush.Parse(output).Select(f => System.IO.Path.GetFileName(f.Path)));
            return bigNames.Length > 0
                ? L($"容量の上限を超えるファイルがあるため、プッシュが拒否されました ({bigNames})")
                : L("容量の上限を超えるファイルがあるため、プッシュが拒否されました");
        }
        if (MultipleUpstream.IsMultiple(output))
            return L("このブランチには、プルで取り込むリモートブランチ (上流) が複数設定されています。「取り込み元を 1 つにする」で選んでください");
        if (Has("rejected") && (Has("fetch first") || Has("non-fast-forward") || Has("Updates were rejected")))
            return L("リモートに手元にないコミットがあるため拒否されました。先にプルしてください");
        if (Has("Not possible to fast-forward") || Has("Diverging branches") || Has("divergent branches"))
            return L("ブランチが分岐しているため fast-forward できません。「分岐を解決」で原因と対応を確認できます");
        if (Has("failed to remove") && (Has("Invalid argument") || Has("Permission denied") || Has("Device or resource busy")))
            return L("使用中のファイルを消せませんでした。そのファイルを使っているアプリ (実行中の .exe など) を閉じてからやり直してください");
        if (Has("would be overwritten"))
            return L("コミットしていない変更が上書きされるため中止しました。スタッシュかコミットしてください");
        if (DivergencePlan.IsKeepBlocked(output))
            return L("コミットしていない変更が上書きされるため中止しました。スタッシュかコミットしてください");
        if (Has("cannot pull with rebase") || Has("cannot rebase: You have unstaged changes") || Has("Your index contains uncommitted changes"))
            return L("コミットしていない変更があるため、リベースを始められませんでした。スタッシュかコミットしてください");
        if (Has("could not restore untracked files from stash"))
            return L("同じ名前のファイルがあるため、スタッシュの未追跡のファイルを戻せませんでした。中身はスタッシュに残っています");
        if (Has("has no upstream branch") || Has("no tracking information"))
            return L("上流ブランチが設定されていません");
        if (Has("CONFLICT") || Has("could not apply"))
        {
            int n = System.Text.RegularExpressions.Regex.Matches(output, @"CONFLICT \(").Count;
            return (n > 0 ? L($"{n} 個のファイルで") : "") + L("コンフリクトが発生しました。下のローカル変更で、ファイルごとに使う内容を選んで解決してください");
        }
        if (Has("Authentication failed") || Has("could not read Username"))
            return L("認証に失敗しました。資格情報を確認してください");
        if (Has("Permission denied (publickey)"))
            return L("SSH 鍵での認証に失敗しました");
        // GitHub CLI (gh) のエラー
        if (Has("Name already exists"))
            return L("同じ名前のリポジトリが GitHub にすでにあります。別の名前にするか、「GitHub の既存のリポジトリを使う」を選んでください");
        if (Has("gh auth login") || Has("not logged into"))
            return L("GitHub CLI (gh) にログインしていません。ターミナルで gh auth login を実行してください");
        if (Has("Resource not accessible") || Has("must have admin rights"))
            return L("この所有者 (組織) にリポジトリを作る権限がありません");
        if (Has("Could not resolve host") || Has("unable to access"))
            return L("リモートに接続できません。ネットワークを確認してください");
        return null;
    }
}
