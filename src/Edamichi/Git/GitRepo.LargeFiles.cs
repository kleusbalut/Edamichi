using System.IO;

namespace Edamichi.Git;

/// <summary>プッシュで容量の上限を超えたファイルを、まだプッシュしていないコミットから外す / Git LFS に移す。</summary>
public sealed partial class GitRepo
{
    /// <summary>branch のまだプッシュしていない (どのリモート追跡ブランチにもない) コミットのうち、path を含むもの ("短い SHA 概要"、新しい順)。</summary>
    public async Task<List<string>> UnpushedCommitsTouchingAsync(string branch, string path, int max = 5)
    {
        var r = await QueryAsync("log", "--no-decorate", $"--max-count={max}", "--format=%h %s", branch, "--not", "--remotes", "--", ":(literal)" + path);
        return r.Ok ? r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : new();
    }

    /// <summary>リモート追跡ブランチ (refs/remotes/…、origin/HEAD のような別名は除く)。</summary>
    private async Task<List<string>> RemoteTrackingRefsAsync()
    {
        var r = await QueryAsync("for-each-ref", "--format=%(refname)", "refs/remotes");
        return r.Ok ? r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .Where(x => !x.EndsWith("/HEAD", StringComparison.Ordinal)).ToList() : new();
    }

    /// <summary>
    /// branch のまだプッシュしていないコミットを書き換えて、paths を Git LFS で管理する (git lfs migrate import)。
    /// .gitattributes も書き換えたコミットに入る。作業フォルダに追跡中のファイルの変更がないこと (呼び出し側で退避する)。
    /// 未追跡のファイルはそのまま残る。
    /// </summary>
    public async Task MigrateToLfsAsync(string branch, IReadOnlyCollection<string> paths)
    {
        if (!(await ProbeAsync("config", "--get", "filter.lfs.clean")).Ok)
            await ExecAsync("lfs", "install", "--local");
        var args = new List<string> { "lfs", "migrate", "import", "--yes",
            "--include=" + string.Join(",", paths.Select(LargeFilePush.LfsPattern)),
            "--include-ref=refs/heads/" + branch };
        args.AddRange((await RemoteTrackingRefsAsync()).Select(r => "--exclude-ref=" + r));
        await ExecAsync(args.ToArray());
        // migrate は作業フォルダのファイルを LFS の目印 (pointer) で置き換えるので、手元の LFS の保管場所から中身に戻す
        await ExecAsync("lfs", "checkout");
    }

    /// <summary>
    /// branch のまだプッシュしていないコミットから paths を取り除く (git filter-branch --index-filter "git rm --cached")。
    /// 作業フォルダのファイルは残す (書き換えでフォルダから消えるので、.git の中に写しを取って戻す)。
    /// 作業フォルダに追跡中のファイルの変更がないこと (呼び出し側で退避する)。
    /// </summary>
    public async Task RemoveFromUnpushedAsync(string branch, IReadOnlyCollection<string> paths)
    {
        var keep = Path.Combine(GitDir, "edamichi-large-files", Guid.NewGuid().ToString("N")[..8]);
        var moved = new List<(string From, string To)>();
        // filter-branch は「未ステージの変更があると書き換えない」を時刻だけで判断することがあるので、先にインデックスを読み直す
        await ProbeAsync("update-index", "-q", "--refresh");
        try
        {
            foreach (var p in paths)
            {
                var full = FullPathOf(p);
                if (!File.Exists(full)) continue;
                var to = Path.Combine(keep, p.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(full, to, true);   // 移すと「削除」の変更になって書き換えが止まるので、写しを取る
                moved.Add((full, to));
            }
            var filter = "git rm -q --cached --ignore-unmatch -- " + string.Join(" ", paths.Select(p => LargeFilePush.ShQuote(":(literal)" + p)));
            var args = new List<string> { "filter-branch", "--force", "--index-filter", filter, "--", branch, "--not", "--remotes" };
            var env = new Dictionary<string, string> { ["FILTER_BRANCH_SQUELCH_WARNING"] = "1" };
            var display = GitRunner.Display(args);
            CommandStarted?.Invoke(display);
            var r = await GitRunner.RunAsync(Root, WithConfig(args.ToArray()), env: env);
            CommandFinished?.Invoke(display, r);
            if (!r.Ok) throw new GitException(display, r);
            // filter-branch が残す書き換え前の記録は消す (書き換え前の状態は呼び出し側でスタッシュに退避している)
            await ProbeAsync("update-ref", "-d", "refs/original/refs/heads/" + branch);
        }
        finally
        {
            foreach (var (from, to) in moved)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(from)!);
                    if (!File.Exists(from)) File.Move(to, from);
                }
                catch (IOException) { }
            }
            try { if (Directory.Exists(keep)) Directory.Delete(keep, true); } catch (IOException) { }
        }
    }
}
