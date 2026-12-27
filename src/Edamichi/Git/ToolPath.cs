using System.Collections.Concurrent;
using System.Diagnostics;

namespace Edamichi.Git;

/// <summary>
/// 外部のツールの実行ファイルの場所。名前だけで起動すると、PATH より先にアプリのカレントフォルダが調べられ、
/// 開いているリポジトリの中の同じ名前のファイルを動かしてしまうことがあるので、絶対パスを求めてから起動する。
/// </summary>
public static class ToolPath
{
    private static readonly ConcurrentDictionary<(string Name, string? Path), string> s_found = new();

    public static string Wsl => Path.Combine(Environment.SystemDirectory, "wsl.exe");
    public static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    public static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>
    /// 起動に使う絶対パス。exe は名前か絶対パス。PATH になければ空文字 (名前のまま返すと、カレントフォルダのものが動く)。
    /// あとからインストールされることがあるので、覚えるのは見つかったものだけにする。
    /// </summary>
    public static string Resolve(string exe)
    {
        if (Path.IsPathFullyQualified(exe)) return exe;
        var key = (exe, Environment.GetEnvironmentVariable("PATH"));
        if (s_found.TryGetValue(key, out var known) && IsExecutable(known)) return known;
        return Find(exe, key.Item2) is { } found ? s_found[key] = found : "";
    }

    /// <summary>path (環境変数 PATH の形) のフォルダから実行ファイルを探す。なければ null。</summary>
    public static string? Find(string name, string? path)
    {
        var file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        return Folders(path).Select(d => Path.Combine(d, file)).FirstOrDefault(IsExecutable);
    }

    /// <summary>path (環境変数 PATH の形) のフォルダ。相対パスの項目はカレントフォルダからの場所になるので除く。</summary>
    public static IEnumerable<string> Folders(string? path) =>
        (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Trim('"')).Where(Path.IsPathFullyQualified).Distinct();

    /// <summary>起動する。実行ファイルが見つかっていないとき (FileName が空) は、その説明の例外にする。</summary>
    public static void Start(Process p)
    {
        if (p.StartInfo.FileName.Length == 0) throw new FileNotFoundException(L("PATH に見つかりません"));
        p.Start();
    }

    private static bool IsExecutable(string file)
    {
        if (!File.Exists(file)) return false;
        if (OperatingSystem.IsWindows()) return true;
        try { return (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }   // 切れたリンク (File.Exists は true になる) など
    }
}
