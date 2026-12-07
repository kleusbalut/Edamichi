using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// プッシュが容量の上限 (GitHub は 1 ファイル 100 MB) で拒否されたとき: エラーの出力を見せるのではなく、
/// どのファイルが上限を超えているかを示して、どうするか (Git LFS に移す / コミットから外す / 何もしない) を聞く。
/// 拒否されたプッシュは何も送っていないので、まだプッシュしていないコミットを書き換えて直せる。
/// </summary>
public partial class RepoView
{
    private Func<string, Task<List<string>>>? _largeCommitsForTest;

    private async Task ResolveLargeFilesAsync(string output)
    {
        var files = LargeFilePush.Parse(output);
        if (files.Count == 0) return;
        var cur = _refs.Current;
        var src = LargeFilePush.RejectedSource(output);
        var list = string.Join("\n", files.Select(f => $"{f.Path} ({f.SizeMb:0.##} MB)"));
        if (cur == null || (src != null && src != "HEAD" && src != cur.Name))
        {
            MessageDialog.Show(Owner, L("容量の上限を超えるファイル"),
                L($"容量の上限を超えるファイルがあるため、プッシュが拒否されました。\n\n{list}\n\nファイルを Git LFS に移すかコミットから外すには、プッシュしたブランチに切り替えてから、もう一度プッシュしてください。"));
            return;
        }
        var branch = cur.Name;
        var commits = new Dictionary<string, List<string>>();
        foreach (var f in files)
            commits[f.Path] = _largeCommitsForTest != null ? await _largeCommitsForTest(f.Path) : await Repo.UnpushedCommitsTouchingAsync(branch, f.Path);
        bool hasLfs = await Repo.HasLfsAsync();
        var limit = files.Max(f => f.LimitMb);

        var d = new PromptDialog(Owner, L("容量の上限を超えるファイル"), L("実行"), width: 620);
        d.AddText(L($"GitHub では 1 ファイル {limit:0.##} MB までです。次のファイルが上限を超えているため、プッシュが拒否されました (何もプッシュされていません)。"));
        d.AddElement(LargeFileList(files, commits));
        var choice = d.AddRadios(new (string, string)[]
        {
            (L("Git LFS で管理する"), hasLfs
                ? L("まだプッシュしていないコミットを書き換えて、ファイルの中身を LFS に移します (リポジトリには小さな目印だけを記録します)。ファイルは手元にそのまま残ります。GitHub の LFS の無料枠は 1 GB までです (おすすめ)")
                : L("Git LFS がインストールされていません。https://git-lfs.com からインストールすると選べます")),
            (L("コミットから外して .gitignore に追加"), L("まだプッシュしていないコミットからファイルを取り除きます。ファイルは手元に残りますが、Git では管理しなくなります")),
            (L("何もしない"), L("プッシュは止まったままです。あとで自分で対処します")),
        }, hasLfs ? 0 : 1, translate: false);
        if (!hasLfs) d.LastRadios[0].IsEnabled = false;
        var retry = d.AddCheckBox(L("終わったら、もう一度プッシュする"), true);
        d.AddText(L($"書き換える前の '{branch}' は、スタッシュに「退避」として残します。コミットしていない変更は、いったん退避してから戻します。"), dim: true);
        void Update() => retry.IsEnabled = choice() != 2;
        foreach (var r in d.LastRadios) r.Checked += (_, _) => Update();
        if (!await ShowDialogAsync(d)) return;

        int m = choice();
        if (m == 2) return;
        var paths = files.Select(f => f.Path).ToList();
        var ok = await RunOp(m == 0 ? L("Git LFS への移行") : L("コミットから外す"), async () =>
        {
            var tip = (await Repo.ExecAsync("rev-parse", "HEAD")).Stdout.Trim();
            await Repo.CreateBackupStashAsync(branch, tip, L("容量の上限を超えるファイルの処理の前"));
            bool stashed = await Repo.StashForSwitchAsync(L($"Edamichi: {branch} の容量の上限を超えるファイルの処理の前の変更"));
            try
            {
                if (m == 0) await Repo.MigrateToLfsAsync(branch, paths);
                else await Repo.RemoveFromUnpushedAsync(branch, paths);
            }
            finally
            {
                if (stashed) await Repo.StashPopAsync("stash@{0}");
            }
        });
        if (!ok) return;
        if (m == 1)
        {
            var ignored = GitIgnore.PatternsFor(Array.Empty<string>(), paths);
            await IgnorePatternsAsync(ignored, refresh: true);
        }
        ClearError();
        var done = m == 0
            ? L($"✓ {files.Count} 個のファイルを Git LFS に移しました")
            : L($"✓ {files.Count} 個のファイルをコミットから外し、.gitignore に追加しました (.gitignore の変更はあとでコミットしてください)");
        if (retry.IsChecked == true && await RetryPushAsync()) { ShowNotice(done + L(" — プッシュしました"), new()); return; }
        ShowNotice(done, new() { (L("プッシュ…"), () => PushAsync(null)) });
    }

    /// <summary>いまのブランチを、追跡先 (なければ既定のリモートの同じ名前のブランチ) にもう一度プッシュする。</summary>
    private async Task<bool> RetryPushAsync()
    {
        var b = _refs.Current;
        if (b == null || _refs.RemoteNames.Count == 0) return false;
        string remote = DefaultRemote();
        if (b.Upstream != null)
        {
            var r = _refs.RemoteNames.Where(rn => b.Upstream.StartsWith(rn + "/", StringComparison.Ordinal)).OrderByDescending(rn => rn.Length).FirstOrDefault();
            if (r != null) remote = r;
        }
        var remoteBranch = b.Upstream != null && b.Upstream.StartsWith(remote + "/", StringComparison.Ordinal) ? b.Upstream[(remote.Length + 1)..] : b.Name;
        return await RunOp(L("プッシュ"), () => Repo.PushAsync(remote, b.Name, remoteBranch, b.Upstream == null, false, false));
    }

    /// <summary>上限を超えたファイル (大きさは赤) と、それが入っているまだプッシュしていないコミット。</summary>
    private static FrameworkElement LargeFileList(List<LargeFile> files, Dictionary<string, List<string>> commits)
    {
        var sp = new StackPanel();
        var mono = (FontFamily)Application.Current.FindResource("MonoFont");
        var dim = (Brush)Application.Current.FindResource("TextDim");
        foreach (var f in files.Take(10))
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var size = new TextBlock
            {
                Text = $"{f.SizeMb:0.##} MB",
                FontFamily = mono,
                Foreground = (Brush)Application.Current.FindResource("St.Deleted"),
                Margin = new Thickness(12, 0, 0, 0),
            };
            DockPanel.SetDock(size, Dock.Right);
            row.Children.Add(size);
            row.Children.Add(new TextBlock { Text = f.Path, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = f.Path });
            sp.Children.Add(row);
            if (commits.TryGetValue(f.Path, out var cs) && cs.Count > 0)
                sp.Children.Add(new TextBlock
                {
                    Text = L("入っているコミット: ") + string.Join("\n", cs),
                    FontSize = 11.5,
                    Foreground = dim,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12, 0, 0, 4),
                });
        }
        if (files.Count > 10)
            sp.Children.Add(new TextBlock { Text = L($"… ほか {files.Count - 10} 件"), Foreground = dim });
        return new Border
        {
            Background = (Brush)Application.Current.FindResource("Bg0"),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 4, 0, 8),
            Child = sp,
        };
    }

    /// <summary>撮影用: プッシュが容量の上限で拒否されたときの確認を出す。</summary>
    public Task ShowLargePushForTestAsync()
    {
        _largeCommitsForTest = p => Task.FromResult(new List<string> { "3f9c2ab Blender のモデルを追加" });
        var branch = _refs.CurrentBranch ?? "main";
        var output =
            "remote: error: Trace: 117e6fafe237b6becab1ad17ed1ee8559ad219db40991887479444fd11a380cc\n" +
            "remote: error: See https://gh.io/lfs for more information.\n" +
            "remote: error: File Armor/etc/Blender/Armor.blend is 134.81 MB; this exceeds GitHub's file size limit of 100.00 MB\n" +
            "remote: error: GH001: Large files detected. You may want to try Git Large File Storage - https://git-lfs.github.com.\n" +
            "To https://github.com/example/app.git\n" +
            $" ! [remote rejected] HEAD -> {branch} (pre-receive hook declined)\n";
        return ResolveLargeFilesAsync(output);
    }
}
