using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Edamichi.Git;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>git の失敗のうち、原因が分かるもの: 説明と、直す方法を選ぶ画面を出す (タグの食い違い・複数の取り込み元・大きすぎるファイル)。</summary>
public sealed partial class RepoView
{
    /// <summary>専用の画面で直せる失敗なら、それを出して true。</summary>
    private async Task<bool> ResolveKnownFailureAsync(string output)
    {
        if (TagClobber.IsClobber(output) && TagClobber.Parse(output, DefaultRemote()) is { Count: > 0 } tags) await ResolveTagClobberAsync(tags);
        else if (LargeFilePush.IsRejected(output) && LargeFilePush.Parse(output) is { Count: > 0 } files) await ResolveLargeFilesAsync(output, files);
        else if (MultipleUpstream.IsMultiple(output)) await ResolveMultipleUpstreamAsync();
        else return false;
        return true;
    }

    /// <summary>git の出力から、次にやるとよい操作を推測する。</summary>
    private IEnumerable<(string Text, Func<Task> Run)> SuggestFixes(string output)
    {
        bool Has(string s) => output.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("rejected") && (Has("fetch first") || Has("non-fast-forward") || Has("Updates were rejected")))
        {
            yield return (L("プルする"), PullAsync);
            yield return (L("分岐を解決…"), ResolveDivergenceAsync);
        }
        if (Has("Not possible to fast-forward") || Has("Diverging branches") || Has("divergent branches")) yield return (L("分岐を解決…"), ResolveDivergenceAsync);
        if (Has("would be overwritten") || Has("commit your changes or stash them") || Has("commit or stash them") || DivergencePlan.IsKeepBlocked(output)) yield return (L("スタッシュする"), StashAsync);
        if (Has("has no upstream branch") || Has("no tracking information")) yield return (L("上流を設定してプッシュ"), () => PushAsync(null));
    }

    // ---- タグの食い違い (would clobber existing tag)

    /// <summary>手元のタグとリモートのタグが別のコミットを指していて、フェッチが止まったとき: リモート側のタグで置き換えるか聞く。</summary>
    private async Task ResolveTagClobberAsync(List<ClobberedTag> tags)
    {
        var side = tags.All(t => TagClobber.IsGitHub(t.Source)) ? L("GitHub 側") : L("リモート側");
        var d = new Dialog(Terms.T(L("タグが食い違っています")), Terms.T(L($"{side}のタグで置き換える")), 600);
        d.AddText(Terms.T(L($"手元のタグ {string.Join(", ", tags.Select(t => t.Name))} と、{side}の同じ名前のタグが、別のコミットを指しているため、フェッチが止まりました。")));
        foreach (var t in tags)
        {
            var (local, remote) = (await _repo.TagCommitAsync(t.Name), await _repo.RemoteTagCommitAsync(t.Source, t.Name));
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };
            void Cell(int row, int col, string text, bool mono = false)
            {
                var cell = Palette.Label(text, 12.5, col == 0 && row > 0 ? Palette.TextDim : Palette.Text, row == 0 ? FontWeight.SemiBold : FontWeight.Normal);
                cell.Margin = new Thickness(0, 1, 12, 1);
                if (mono) cell.FontFamily = Palette.MonoFont;
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, col);
                if (row == 0) Grid.SetColumnSpan(cell, 3);
                grid.Children.Add(cell);
            }
            Cell(0, 0, t.Name);
            int row = 1;
            foreach (var (label, sha) in new[] { (L("手元"), local), (side, remote) })
            {
                Cell(row, 0, label);
                Cell(row, 1, sha is { Length: >= 7 } ? sha[..7] : L("(不明)"), mono: true);
                Cell(row++, 2, sha == null ? "" : await _repo.CommitSubjectAsync(sha) ?? L("(手元にないコミット)"));
            }
            d.AddBox(grid);
        }
        d.AddText(Terms.T(L("次のことが考えられます。")));
        d.AddText(Terms.T(L($"・{side}でタグを付け直した (リリースのやり直しなど)") + "\n" + L("・手元で同じ名前のタグを、別のコミットに付けた (まだプッシュしていないタグなど)")), dim: true);
        var keep = d.AddCheckBox(L($"置き換える前に、手元のタグを「{tags[0].Name}-local」のような名前で残す"), false);
        d.AddText(Terms.T(L("置き換えたあと、フェッチをもう一度実行します。手元のタグが正しいときはキャンセルしてください (そのタグをプッシュするには、強制プッシュが必要です)。")), dim: true);
        if (!await d.ShowAsync(_window)) return;
        await RunOp(L("タグの置き換え"), async () =>
        {
            foreach (var t in tags)
            {
                if (keep.IsChecked == true && await _repo.TagCommitAsync(t.Name) is { } local)
                {
                    var name = t.Name + "-local";
                    for (int i = 2; await _repo.TagCommitAsync(name) != null; i++) name = $"{t.Name}-local{i}";
                    await _repo.ExecAsync("tag", name, local);
                }
                await _repo.ReplaceTagFromRemoteAsync(t.Source, t.Name);
            }
            await _repo.FetchAsync();   // 止まっていたフェッチをやり直す
        });
    }

    // ---- プルの取り込み元が複数 (Cannot fast-forward to multiple branches)

    private async Task ResolveMultipleUpstreamAsync()
    {
        if (_refs.CurrentBranch is not { } branch) return;
        var (remote, refs) = await _repo.GetPullSourcesAsync(branch);
        if (refs.Count < 2)
        {
            await Dialog.ShowMessageAsync(_window, Terms.T(L("プルの取り込み元")), Terms.T(L("取り込み元はすでに 1 つになっています。もう一度プルしてください。")));
            return;
        }
        var d = new Dialog(Terms.T(L("プルの取り込み元が複数あります")), L("これを取り込み元にする"));
        d.AddText(Terms.T(L($"ブランチ {branch} には、プルで取り込むリモートブランチ (上流) が {refs.Count} つ設定されているため、どれを取り込めばよいか決まらず、プルできません。")));
        d.AddText(Terms.T(L("ほかのツールや git config --add で設定を足したときに起こります。取り込むブランチを 1 つ選んでください。")), dim: true);
        int rec = MultipleUpstream.Recommended(branch, refs);
        var reason = refs[rec] == "refs/heads/" + branch ? L("おすすめ — ブランチと同じ名前です") : L("おすすめ — いま上流として表示しているものです");
        var selected = d.AddRadios(refs.Select((r, i) => (MultipleUpstream.Display(remote, r), i == rec ? Terms.T(reason) : "")).ToList(), rec, translate: false);
        var again = d.AddCheckBox(L("設定したあと、もう一度プルする"), true);
        d.AddText(Terms.T(L($"選んだもの以外の取り込み元の設定を消します (git config --replace-all branch.{branch}.merge)。リモートのブランチは消えません。")), dim: true);
        if (!await d.ShowAsync(_window)) return;
        if (await RunOp(L("上流の設定"), () => _repo.SetSinglePullSourceAsync(branch, refs[selected()])) && again.IsChecked == true) await PullAsync();
    }

    // ---- 大きすぎるファイル

    /// <summary>ファイル名 (左) と大きさ (右) の一覧。</summary>
    private static StackPanel FileSizes(IEnumerable<(string Path, string Size, bool Over, string? Note)> files)
    {
        var list = new StackPanel();
        foreach (var (path, size, over, note) in files)
        {
            var s = Palette.Label(size, 12.5, over ? Palette.StDeleted : Palette.StModified);
            s.FontFamily = Palette.MonoFont;
            s.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(s, Dock.Right);
            list.Children.Add(new DockPanel { Margin = new Thickness(0, 1), Children = { s, Palette.Label(path) } });
            if (note != null) list.Children.Add(new TextBlock { Text = note, FontSize = 11.5, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 0, 4) });
        }
        return list;
    }

    /// <summary>プッシュが容量の上限で拒否されたとき: Git LFS に移すか、コミットから外すか。拒否されたプッシュは何も送っていないので、書き換えて直せる。</summary>
    private async Task ResolveLargeFilesAsync(string output, List<LargeFile> files)
    {
        var cur = _refs.Current;
        var src = LargeFilePush.RejectedSource(output);
        if (cur == null || src != null && src != "HEAD" && src != cur.Name)
        {
            var list = string.Join("\n", files.Select(f => $"{f.Path} ({f.SizeMb:0.##} MB)"));
            await Dialog.ShowMessageAsync(_window, L("容量の上限を超えるファイル"),
                Terms.T(L($"容量の上限を超えるファイルがあるため、プッシュが拒否されました。\n\n{list}\n\nファイルを Git LFS に移すかコミットから外すには、プッシュしたブランチに切り替えてから、もう一度プッシュしてください。")));
            return;
        }
        var branch = cur.Name;
        var rows = new List<(string, string, bool, string?)>();
        foreach (var f in files.Take(10))
        {
            var commits = await _repo.UnpushedCommitsTouchingAsync(branch, f.Path);
            rows.Add((f.Path, $"{f.SizeMb:0.##} MB", true, commits.Count > 0 ? Terms.T(L("入っているコミット: ")) + string.Join("\n", commits) : null));
        }
        bool hasLfs = await _repo.HasLfsAsync();
        var d = new Dialog(L("容量の上限を超えるファイル"), L("実行"), 620);
        d.AddText(Terms.T(L($"GitHub では 1 ファイル {files.Max(f => f.LimitMb):0.##} MB までです。次のファイルが上限を超えているため、プッシュが拒否されました (何もプッシュされていません)。")));
        d.AddBox(FileSizes(rows));
        CheckBox retry = null!;
        var choice = d.AddRadios(new[]
        {
            (L("Git LFS で管理する"), hasLfs
                ? L("まだプッシュしていないコミットを書き換えて、ファイルの中身を LFS に移します (リポジトリには小さな目印だけを記録します)。ファイルは手元にそのまま残ります。GitHub の LFS の無料枠は 1 GB までです (おすすめ)")
                : L("Git LFS がインストールされていません。https://git-lfs.com からインストールすると選べます")),
            (L("コミットから外して .gitignore に追加"), L("まだプッシュしていないコミットからファイルを取り除きます。ファイルは手元に残りますが、Git では管理しなくなります")),
            (L("何もしない"), L("プッシュは止まったままです。あとで自分で対処します")),
        }, hasLfs ? 0 : 1, i => retry.IsEnabled = i != 2);
        d.LastRadios[0].IsEnabled = hasLfs;
        retry = d.AddCheckBox(L("終わったら、もう一度プッシュする"), true);
        d.AddText(Terms.T(L($"書き換える前の '{branch}' は、スタッシュに「退避」として残します。コミットしていない変更は、いったん退避してから戻します。")), dim: true);
        if (!await d.ShowAsync(_window) || choice() == 2) return;

        bool lfs = choice() == 0;
        var paths = files.Select(f => f.Path).ToList();
        if (!await RunOp(lfs ? L("Git LFS への移行") : L("コミットから外す"), async () =>
            {
                var tip = (await _repo.ExecAsync("rev-parse", "HEAD")).Stdout.Trim();
                await _repo.CreateBackupStashAsync(branch, tip, L("容量の上限を超えるファイルの処理の前"));
                bool stashed = await _repo.StashForSwitchAsync(L($"Edamichi: {branch} の容量の上限を超えるファイルの処理の前の変更"));
                try
                {
                    if (lfs) await _repo.MigrateToLfsAsync(branch, paths);
                    else await _repo.RemoveFromUnpushedAsync(branch, paths);
                }
                finally { if (stashed) await _repo.StashPopAsync("stash@{0}"); }
            })) return;
        if (!lfs) await IgnorePatternsAsync(GitIgnore.PatternsFor(Array.Empty<string>(), paths), refresh: true);
        var done = lfs ? L($"✓ {files.Count} 個のファイルを Git LFS に移しました")
            : L($"✓ {files.Count} 個のファイルをコミットから外し、.gitignore に追加しました (.gitignore の変更はあとでコミットしてください)");
        if (retry.IsChecked == true && await RetryPushAsync()) ShowNotice(done + L(" — プッシュしました"));
        else ShowNotice(done, (L("プッシュ…"), () => PushAsync(null)));
    }

    /// <summary>テスト用: この大きさ以上を大きなファイルとみなす (既定は GitHub の警告の 50 MB)。</summary>
    internal static long LargeFileThreshold { get; set; } = GitIgnore.GitHubWarn;

    /// <summary>
    /// ステージする前に、大きなファイル (LFS で管理していない 50 MB 以上) を確かめる。
    /// ステージするパスを返す (キャンセルなら null)。Changed: LFS・無視で、元の選択から変えた。
    /// </summary>
    private async Task<(List<string> Paths, bool Changed)?> PlanStageAsync(List<FileItem> files)
    {
        var paths = files.Select(f => f.Path).ToList();
        var big = new List<(string Path, long Size)>();
        foreach (var f in files.Where(f => !f.IsLfs && f.Status != 'D'))
        {
            try { if (new FileInfo(FullPath(f.Path)) is { Exists: true } fi && fi.Length >= LargeFileThreshold) big.Add((f.Path, fi.Length)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (big.Count == 0) return (paths, false);

        bool hasLfs = await _repo.HasLfsAsync(), over = big.Any(b => b.Size > GitIgnore.GitHubLimit);
        var d = new Dialog(L("大きなファイルがあります"), Terms.T(L("ステージ")), 580);
        d.AddText(Terms.T(over
            ? L("GitHub では 100 MB を超えるファイルをプッシュできません (50 MB を超えると警告が出ます)。大きなファイルは Git LFS で管理するか、.gitignore で無視するのがおすすめです。")
            : L("GitHub では 50 MB を超えるファイルをプッシュすると警告が出ます (100 MB を超えるとプッシュできません)。大きなファイルは Git LFS で管理するのがおすすめです。")));
        d.AddBox(FileSizes(big.Take(10).Select(b => (b.Path, GitIgnore.FormatSize(b.Size), b.Size > GitIgnore.GitHubLimit, (string?)null))));
        CheckBox? byExt = null;
        var choice = d.AddRadios(new[]
        {
            (L("Git LFS で管理してステージ"), hasLfs
                ? L("ファイルの中身は LFS のサーバーに置き、リポジトリには小さな目印だけを記録します (.gitattributes に書いて、一緒にステージします)")
                : L("Git LFS がインストールされていません。https://git-lfs.com からインストールすると選べます")),
            (L(".gitignore に追加 (ステージしない)"), L("これらのファイルを無視します。追跡中のファイルはリポジトリから外します (作業フォルダのファイルは残ります)")),
            (L("そのままステージ"), over ? L("100 MB を超えるファイルがあると、GitHub へのプッシュが拒否されます") : L("GitHub へのプッシュで警告が出ます")),
        }, hasLfs ? 0 : 1, i => { if (byExt != null) byExt.IsEnabled = i == 0; });
        d.LastRadios[0].IsEnabled = hasLfs;
        var exts = big.Select(b => GitIgnore.ExtensionPattern(b.Path)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (hasLfs && exts.Count > 0) byExt = d.AddCheckBox(L($"拡張子ごとに LFS で管理する ({string.Join(", ", exts)})"), true);
        if (!await d.ShowAsync(_window)) return null;

        var bigPaths = big.Select(b => b.Path).ToHashSet(StringComparer.Ordinal);
        if (choice() == 2) return (paths, false);
        if (choice() == 0)
        {
            var patterns = bigPaths.Select(p => byExt?.IsChecked == true ? GitIgnore.ExtensionPattern(p) ?? p : p).Distinct(StringComparer.Ordinal).ToList();
            if (!await RunOp(L("LFS に登録"), () => _repo.LfsTrackAsync(patterns), full: false)) return null;
            if (!paths.Contains(".gitattributes")) paths.Add(".gitattributes");
            return (paths, true);
        }
        if (!await IgnorePatternsAsync(GitIgnore.PatternsFor(Array.Empty<string>(), bigPaths), refresh: false)) return null;
        return (paths.Where(p => !bigPaths.Contains(p)).ToList(), true);
    }
}
