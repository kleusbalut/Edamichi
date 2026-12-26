using Edamichi.Views;

namespace Edamichi.Linux;

/// <summary>クイック起動に出す、このリポジトリの項目 (ブランチ・操作・コミットなど)。</summary>
public sealed partial class RepoView
{
    public IEnumerable<QuickItem> QuickItems()
    {
        static Func<Task> Do(Action a) => () => { a(); return Task.CompletedTask; };
        QuickItem Tool(RepoCommand c, string title, string words, string icon, string key = "") => MainWindow.Command(title, words, icon, () => RunCommandAsync(c), key);
        yield return Tool(RepoCommand.Fetch, L("フェッチ"), "fetch", "fetch", "Ctrl+Shift+F");
        yield return Tool(RepoCommand.Pull, L("プル…"), "pull", "pull", "Ctrl+Shift+L");
        yield return Tool(RepoCommand.Push, L("プッシュ…"), "push", "push", "Ctrl+Shift+P");
        yield return MainWindow.Command(L("コミット (メッセージを入力)"), "commit", "changes", Do(() => { ShowView(NavKind.Changes); _summary.Focus(); }));
        yield return Tool(RepoCommand.Stash, L("スタッシュ…"), "stash save", "stash", "Ctrl+Shift+S");
        yield return Tool(RepoCommand.Pop, L("最新のスタッシュを適用…"), "stash pop apply", "pop");
        yield return Tool(RepoCommand.Branch, L("ブランチを作成…"), "branch create new", "branch", "Ctrl+Shift+B");
        yield return Tool(RepoCommand.Merge, L("マージ…"), "merge", "merge");
        yield return MainWindow.Command(L("ローカル変更を表示"), "changes local status", "changes", Do(() => ShowView(NavKind.Changes)), "Ctrl+1");
        yield return MainWindow.Command(L("すべてのコミットを表示"), "history log commits", "history", Do(() => ShowView(NavKind.History)), "Ctrl+2");
        yield return MainWindow.Command(L("ファイルを表示"), "files browse tree", "open", Do(() => ShowView(NavKind.Files)), "Ctrl+5");
        if (_github != null)
        {
            yield return MainWindow.Command(L("プルリクエスト一覧"), "pull requests list pr github", "pr", () => ShowGitHubAsync(pulls: true), "Ctrl+3");
            yield return MainWindow.Command(L("Issue 一覧"), "issues list github", "issue", () => ShowGitHubAsync(pulls: false), "Ctrl+4");
            yield return MainWindow.Command(L("プルリクエストを作成…"), "create pull request pr new github", "pr", () => CreatePullRequestAsync(null));
            yield return MainWindow.Command(L("Issue を作成…"), "create issue new github", "issue", CreateIssueAsync);
            if (IsGitHubFork) yield return MainWindow.Command(L("フォーク元と同期…"), "sync fork upstream github", "fork", () => SyncForkAsync(null));
            foreach (var pr in _prByBranch.Values)
                yield return new QuickItem { Group = L("プルリクエスト"), Title = $"{pr.NumberText} {pr.Title}", Glyph = "pr", Desc = pr.Head!.Ref, Keywords = "pr pull request", Run = () => OpenGitHubItemAsync(pr.Number, pull: true) };
        }
        yield return MainWindow.Command(L("リポジトリのページをブラウザで開く"), "browser web github open remote", "web", OpenRemoteWebAsync);
        yield return MainWindow.Command(L("コミットを検索"), "search find log", "history", Do(FocusSearch), "Ctrl+F");
        yield return MainWindow.Command(L("分岐を解決…"), "diverge divergence", "merge", ResolveDivergenceAsync);
        yield return MainWindow.Command(L("ワークツリーを追加…"), "worktree add", "groups", () => AddWorktreeAsync(null, null));
        yield return MainWindow.Command(L("リモートを追加・設定…"), "remote add github url", "remote", () => SetupRemoteAsync());
        yield return MainWindow.Command(L("リモートの管理…"), "remote manage edit remove", "remote", ManageRemotesAsync);
        yield return MainWindow.Command(L(".gitignore を編集…"), "ignore gitignore", "changes", () => OpenGitIgnoreEditorAsync(null));
        yield return Tool(RepoCommand.Refresh, L("更新"), "refresh reload", "refresh", MacIntegration.IsMac ? "Ctrl+R" : "F5");
        yield return MainWindow.Command(Views.RepoFoldersPanel.FileManager, "explorer finder folder files", "open", () => _window.RevealAsync(_repo.Root));
        foreach (var b in _refs.Locals)
            yield return new QuickItem
            {
                Group = L("ブランチ"), Title = b.Name, BranchIcon = true, Desc = Terms.T(b.IsCurrent ? L("現在のブランチ") : L("チェックアウト")),
                Run = b.IsCurrent ? Do(() => JumpTo(b.Sha)) : () => CheckoutWithConfirmAsync(b.Name, b.Name),
            };
        foreach (var b in _refs.Remotes)
        {
            var local = _refs.Locals.FirstOrDefault(l => l.Upstream == b.Name);
            yield return new QuickItem
            {
                Group = L("リモートブランチ"), Title = b.Name, Glyph = "remote",
                Desc = Terms.T(local != null ? L($"'{local.Name}' をチェックアウト") : L("追跡ブランチを作ってチェックアウト")), Run = () => CheckoutRemoteAsync(b),
            };
        }
        if (_refs.CurrentBranch is { } cur)
            foreach (var name in _refs.Locals.Where(b => !b.IsCurrent).Select(b => b.Name).Concat(_refs.Remotes.Select(b => b.Name)))
            {
                yield return new QuickItem { Group = L("操作"), Title = Terms.T(L($"{name} を {cur} にマージ…")), Glyph = "merge", Run = () => IntegrateAsync(name, rebase: false) };
                yield return new QuickItem { Group = L("操作"), Title = Terms.T(L($"{cur} を {name} にリベース…")), Glyph = "merge", Run = () => IntegrateAsync(name, rebase: true) };
            }
        foreach (var s in _refs.Stashes.Where(s => !s.IsBackup))
            yield return new QuickItem { Group = L("操作"), Title = Terms.T(L($"スタッシュを適用: {s.Message}")), Glyph = "stash", Keywords = "stash", Run = () => ApplyStashAsync(s, pop: false) };
        foreach (var t in _refs.Tags)
            yield return new QuickItem { Group = L("タグ"), Title = t.Name, Glyph = "tag", Desc = Terms.T(L("このタグのコミットへ移動")), Run = Do(() => JumpTo(t.Sha)) };
        foreach (var w in _refs.Worktrees.Where(w => !w.IsCurrent && !w.IsPrunable))
            yield return new QuickItem { Group = L("ワークツリー"), Title = w.Name, Glyph = "groups", Desc = w.Path, Keywords = "worktree " + w.Branch, Run = () => OpenWorktreeAsync(w) };
        foreach (var m in _subs.All.Where(m => m.HasRepo))
            yield return new QuickItem { Group = Terms.T(L("サブモジュール")), Title = m.Path, Glyph = "open", Desc = L("タブで開く"), Keywords = "submodule", Run = () => OpenSubmoduleAsync(m.Path) };
        foreach (var c in _commits)
            yield return new QuickItem { Group = L("コミット"), Title = c.Subject, Glyph = "history", Desc = L($"{c.ShortSha} ・ {c.Author}"), Keywords = c.Sha, Run = Do(() => JumpTo(c.Sha)) };
    }
}
