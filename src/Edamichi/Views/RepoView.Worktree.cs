using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// ワークツリー (git worktree): 1 つのリポジトリで複数のブランチを別々のフォルダに同時にチェックアウトする。
/// サイドバーに一覧 (ダブルクリックでタブで開く)、追加 / 削除 / 記録の整理、
/// ほかのワークツリーでチェックアウト中のブランチは、切り替えずにそのワークツリーを開く。
/// </summary>
public partial class RepoView
{
    /// <summary>ワークツリーを Edamichi のタブで開いてほしい (開くのは MainWindow)。</summary>
    public event Action<string>? OpenRepoRequested;
    /// <summary>ワークツリーを削除した (そのタブが開いていれば MainWindow が閉じる)。</summary>
    public event Action<string>? WorktreeRemoved;

    /// <summary>このブランチをチェックアウトしている、ほかのワークツリー (なければ null)。</summary>
    private WorktreeInfo? WorktreeOf(string branch) =>
        _refs.Worktrees.FirstOrDefault(w => !w.IsCurrent && w.Branch == branch);

    private void OpenWorktree(WorktreeInfo w)
    {
        if (w.IsPrunable || !Directory.Exists(w.Path))
        {
            MessageDialog.Show(Owner, L("ワークツリーを開く"), L($"フォルダが見つかりません:\n{w.Path}\n\nサイドバーの「ワークツリー」を右クリック →「記録を整理」で、なくなったワークツリーの記録を消せます。"));
            return;
        }
        OpenRepoRequested?.Invoke(w.Path);
    }

    /// <summary>ほかのワークツリーでチェックアウト中のブランチに切り替えようとしたとき: そのワークツリーを開くか確認する。</summary>
    private bool OfferOpenWorktree(string branch, WorktreeInfo w)
    {
        var msg = L($"ブランチ '{branch}' はワークツリー {w.Name} でチェックアウト中のため、ここでは切り替えられません (同じブランチは 1 か所でしかチェックアウトできません)。\n\n{w.Path}\n\nそのワークツリーをタブで開きますか？");
        if (!PromptDialog.Confirm(Owner, L("チェックアウト"), msg, L("ワークツリーを開く"))) return false;
        OpenWorktree(w);
        return true;
    }

    /// <summary>
    /// サイドバーの「ワークツリー」。ほかのワークツリーがない (メインだけの) ときは出さない (null)。
    /// 追加は「ブランチ」の右クリック・ブランチの右クリック・コミットの右クリック・クイック起動から。
    /// </summary>
    private SidebarNode? BuildWorktreeSection(Func<string, bool> match)
    {
        if (_refs.Worktrees.Count <= 1) return null;
        var section = Section(L("ワークツリー"), "worktrees");
        foreach (var w in _refs.Worktrees.Where(w => match(w.Name) || (w.Branch != null && match(w.Branch))))
            section.Children.Add(new SidebarNode(w.Name + (w.IsMain ? L(" (メイン)") : ""), NodeKind.Worktree, 1, "worktrees/" + w.Path) { Worktree = w });
        section.Count = _refs.Worktrees.Count;
        return section;
    }

    private void AddWorktreeMenu(ContextMenu menu, SidebarNode n)
    {
        if (n.Worktree is { } w)
        {
            Add(menu, w.IsCurrent ? L("いま開いています") : L("タブで開く"), () => OpenWorktree(w), !w.IsCurrent && !w.IsPrunable);
            Add(menu, L("エクスプローラーで開く"), () => { try { Process.Start("explorer.exe", w.Path); } catch { } }, !w.IsPrunable);
            if (w.Head != null) Add(menu, L("チェックアウト中のコミットを表示"), () => JumpTo(w.Head));
            menu.Items.Add(new Separator());
            if (w.IsLocked) Add(menu, L("ロックを解除"), () => RunOp(L("ワークツリーのロックを解除"), () => Repo.UnlockWorktreeAsync(w.Path)));
            Add(menu, L("削除…"), () => RemoveWorktreeAsync(w), !w.IsMain && !w.IsCurrent);
            menu.Items.Add(new Separator());
            Add(menu, L("パスをコピー"), () => Copy(w.Path));
            return;
        }
        // セクション
        Add(menu, L("ワークツリーを追加…"), () => AddWorktreeAsync(null, null));
        Add(menu, L("記録を整理 (フォルダがなくなったものを消す)"), () => RunOp(L("ワークツリーの記録を整理"), Repo.PruneWorktreesAsync),
            _refs.Worktrees.Any(w => w.IsPrunable));
        menu.Items.Add(new Separator());
        AddTreeExpandItems(menu, n);
    }

    /// <summary>既定の作成先: メインのワークツリーの隣に「リポジトリ名-ブランチ名」。</summary>
    private string DefaultWorktreePath(string branch)
    {
        var main = _refs.Worktrees.FirstOrDefault(w => w.IsMain)?.Path ?? Repo.Root;
        var parent = Path.GetDirectoryName(main.TrimEnd('\\', '/')) ?? main;
        var safe = new string(branch.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '/' ? '-' : c).ToArray()).Trim('-', '.');
        var baseName = Path.GetFileName(main.TrimEnd('\\', '/')) + "-" + (safe.Length > 0 ? safe : "worktree");
        var path = Path.Combine(parent, baseName);
        for (int i = 2; Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any(); i++) path = Path.Combine(parent, $"{baseName}-{i}");
        return path;
    }

    /// <summary>
    /// ワークツリーを追加する。branch: 既存のブランチをチェックアウトする (null なら選ぶ)。startPoint: 新しいブランチの起点 (コミットから作るとき)。
    /// </summary>
    public async Task AddWorktreeAsync(string? branch, string? startPoint)
    {
        var free = _refs.Locals.Where(b => !b.IsCurrent && WorktreeOf(b.Name) == null).Select(b => b.Name).ToList();
        var d = new PromptDialog(Owner, L("ワークツリーを追加"), L("追加"), width: 600);
        d.AddText(L("別のフォルダにブランチをチェックアウトして、いまの作業はそのままに並行して作業できます (git worktree)。"), dim: true);

        bool startNew = startPoint != null || branch == null && free.Count == 0;
        Func<int>? mode = null;
        Action? update = null;
        ComboBox? existing = null;
        TextBox? newName = null;
        List<UIElement> existingGroup = new(), newGroup = new();
        mode = d.AddRadios(new[]
        {
            (L("既存のブランチをチェックアウト"), L("チェックアウトしていないローカルブランチを選びます")),
            (L("新しいブランチを作成"), startPoint != null ? L($"{(startPoint.Length == 40 ? startPoint[..8] : startPoint)} から作成します") : L("現在の HEAD (または指定した起点) から作成します")),
        }, startNew ? 1 : 0, _ => update?.Invoke());
        if (free.Count == 0 && branch == null) d.LastRadios[0].IsEnabled = false;
        existingGroup = d.AddGroup(() => existing = d.AddCombo(L("ブランチ"), free, branch ?? free.FirstOrDefault()));
        string? newStart = startPoint;
        newGroup = d.AddGroup(() =>
        {
            newName = d.AddTextBox(L("新しいブランチ名"), "", L("例: feature/login"), s => mode() == 1 ? ValidateRefName(s) : null);
        });
        var path = d.AddTextBox(L("作成するフォルダ"), DefaultWorktreePath(branch ?? free.FirstOrDefault() ?? "worktree"), null,
            s => string.IsNullOrWhiteSpace(s) ? L("フォルダを入力してください。")
               : Directory.Exists(s.Trim()) && Directory.EnumerateFileSystemEntries(s.Trim()).Any() ? L("フォルダが空ではありません。別のフォルダを指定してください。") : null);
        var open = d.AddCheckBox(L("追加したらタブで開く"), true);
        bool pathEdited = false;
        path.TextChanged += (_, _) => { if (path.IsKeyboardFocusWithin) pathEdited = true; };

        string Branch() => (mode() == 1 ? newName?.Text : existing?.SelectedItem as string)?.Trim() ?? "";
        void Update()
        {
            if (mode == null) return;
            PromptDialog.ShowGroup(existingGroup, mode() == 0);
            PromptDialog.ShowGroup(newGroup, mode() == 1);
            if (!pathEdited && Branch().Length > 0) path.Text = DefaultWorktreePath(Branch());
        }
        update = Update;
        if (existing != null) existing.SelectionChanged += (_, _) => Update();
        if (newName != null) newName.TextChanged += (_, _) => Update();
        Update();
        if (!await ShowDialogAsync(d, Update)) return;

        var target = path.Text.Trim();
        var name = Branch();
        bool ok = mode() == 1
            ? await RunOp(L("ワークツリーを追加"), () => Repo.AddWorktreeAsync(target, newStart ?? "HEAD", name))
            : await RunOp(L("ワークツリーを追加"), () => Repo.AddWorktreeAsync(target, name, null));
        if (!ok) return;
        SetStatus(L($"✓ ワークツリーを追加しました: {target} ({name})"), busy: false);
        if (open.IsChecked == true) OpenRepoRequested?.Invoke(target);
    }

    private async Task RemoveWorktreeAsync(WorktreeInfo w)
    {
        var d = new PromptDialog(Owner, L("ワークツリーを削除"), L("削除"), danger: true, width: 560);
        d.AddText(L($"ワークツリー {w.Name} を削除します。フォルダも削除されます (ブランチ{(w.Branch != null ? $" '{w.Branch}'" : "")} とコミットは残ります)。"));
        d.AddText(w.Path, dim: true, mono: true);
        var force = d.AddCheckBox(L("コミットしていない変更があっても削除する (--force)"), false,
            L("ワークツリーに未コミットの変更や未追跡のファイルがあると、通常は削除が止まります。チェックすると、それらも含めて削除します。元に戻せません。"));
        if (d.ShowDialog() != true) return;
        bool f = force.IsChecked == true;
        if (!await RunOp(L("ワークツリーを削除"), () => Repo.RemoveWorktreeAsync(w.Path, f))) return;
        WorktreeRemoved?.Invoke(w.Path);
        SetStatus(L($"✓ ワークツリーを削除しました: {w.Path}"), busy: false);
    }
}
