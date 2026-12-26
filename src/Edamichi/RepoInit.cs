using System.Text;
using Edamichi.Git;

namespace Edamichi;

/// <summary>フォルダを Git リポジトリとして初期化する (git init・.gitignore・最初のコミット)。</summary>
public static class RepoInit
{
    /// <summary>
    /// ignoreText があれば .gitignore に書く (すでにあれば後ろに足す)。commit なら .gitignore だけを最初のコミットにする。
    /// Ok = false は初期化の失敗。Ok = true で Error があるときは、初期化はできたがコミットできなかった。
    /// </summary>
    public static async Task<(bool Ok, string? Error)> RunAsync(string path, string branch, string? ignoreText, bool commit)
    {
        var r = await GitRunner.RunAsync(path, new[] { "init", "-b", branch });
        if (!r.Ok)
        {
            // 古い git (2.28 より前) は -b がない
            r = await GitRunner.RunAsync(path, new[] { "init" });
            if (r.Ok) await GitRunner.RunAsync(path, new[] { "symbolic-ref", "HEAD", "refs/heads/" + branch });
        }
        if (!r.Ok) return (false, r.Message);
        var ignore = Path.Combine(path, ".gitignore");
        if (ignoreText != null)
        {
            var old = File.Exists(ignore) ? (await File.ReadAllTextAsync(ignore)).TrimEnd('\r', '\n') + "\n\n" : "";
            await File.WriteAllTextAsync(ignore, old + ignoreText, new UTF8Encoding(false));
        }
        if (!commit || !File.Exists(ignore)) return (true, null);
        await GitRunner.RunAsync(path, new[] { "add", "--", ".gitignore" });
        var c = await GitRunner.RunAsync(path, new[] { "commit", "-m", "Add .gitignore", "--", ".gitignore" });
        return (true, c.Ok ? null : c.Message);
    }

    /// <summary>クローンする URL から決めるフォルダの名前。</summary>
    public static string FolderNameOf(string url)
    {
        var n = url.Trim().TrimEnd('/', '\\');
        n = n[(n.LastIndexOfAny(new[] { '/', '\\', ':' }) + 1)..];
        return n.EndsWith(".git", StringComparison.Ordinal) ? n[..^4] : n;
    }
}
