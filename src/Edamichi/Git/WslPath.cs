using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Edamichi.Git;

/// <summary>WSL の中の場所。Host: wsl.localhost / wsl$ (書かれていたまま)、Distro: ディストリビューションの名前、LinuxPath: 中でのパス (/home/me/app)。</summary>
public sealed record WslLocation(string Host, string Distro, string LinuxPath);

/// <summary>
/// Windows から見た WSL の中のフォルダ (\\wsl.localhost\Ubuntu\home\… / \\wsl$\Ubuntu\…)。
/// ここを Windows の git で扱うと、所有者の確認で止まるだけでなく、書き換えたファイルの実行権限が消え、改行が CRLF になり、
/// シンボリックリンクを登録できない。そのため git は WSL の中のものを動かす (<see cref="GitRunner"/>)。
/// パスは、git に渡すときに Linux の形に、git から受け取ったときに Windows の形に直す。
/// </summary>
public static class WslPath
{
    private static readonly string[] Hosts = { "wsl.localhost", "wsl$" };

    /// <summary>WSL の中のパスか (\\wsl.localhost\名前… / \\wsl$\名前…。区切りは / でもよい。\\?\UNC\ で始まる形も含む)。</summary>
    public static bool IsWsl(string? path) => Parse(path) != null;

    /// <summary>WSL の中のパスを分ける (違えば null)。</summary>
    public static WslLocation? Parse(string? path)
    {
        if (path == null) return null;
        var p = path.Replace('/', '\\');
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p[8..];
        if (!p.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        var parts = p[2..].Split('\\');
        if (parts.Length < 2 || parts[1].Length == 0 || !Hosts.Contains(parts[0], StringComparer.OrdinalIgnoreCase)) return null;
        return new WslLocation(parts[0], parts[1], "/" + string.Join('/', parts.Skip(2).Where(s => s.Length > 0)));
    }

    /// <summary>
    /// git が出力したフルパスを、このアプリで使えるフルパスにする。
    /// WSL の中の git は /home/me/app の形で返すので、workDir と同じディストリビューションのパスに直す。
    /// </summary>
    public static string FromGit(string path, string workDir) =>
        path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) && Parse(workDir) is { } w
            ? $@"\\{w.Host}\{w.Distro}" + path.Replace('/', '\\')
            : Path.GetFullPath(path);

    /// <summary>WSL の中の git に渡す引数。フルパス (同じディストリビューションの中・ドライブ) だけを Linux の形に直す。</summary>
    public static string ToLinuxArg(string arg, WslLocation at)
    {
        if (Parse(arg) is { } w)
            return string.Equals(w.Distro, at.Distro, StringComparison.OrdinalIgnoreCase) ? w.LinuxPath : arg;
        // C:\… は /mnt/c/… (WSL の既定のマウント先)
        if (arg.Length >= 3 && char.IsAsciiLetter(arg[0]) && arg[1] == ':' && arg[2] is '\\' or '/')
            return "/mnt/" + char.ToLowerInvariant(arg[0]) + "/" + arg[3..].Replace('\\', '/');
        return arg;
    }

    /// <summary>
    /// フォルダがあるか。WSL の中は、止まっていると起動するまで (数秒) 返らず、画面のスレッドで調べると固まるので、調べずにあることにする
    /// (最近使ったリポジトリの一覧など。なければ、開くときに「見つかりません」と出る)。
    /// </summary>
    public static bool ExistsOrWsl(string path) => IsWsl(path) || Directory.Exists(path);

    /// <summary>ネットワークドライブに割り当てた WSL のフォルダ (Z:\home\me) を、\\wsl.localhost\… の形に直す。ほかのパスはそのまま。</summary>
    public static string ResolveDrive(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Length < 2 || !char.IsAsciiLetter(path[0]) || path[1] != ':') return path;
        var remote = new StringBuilder(1024);
        int size = remote.Capacity;
        if (WNetGetConnection(path[..2], remote, ref size) != 0 || !IsWsl(remote.ToString())) return path;
        return remote.ToString().TrimEnd('\\') + (path.Length > 2 ? "\\" + path[2..].TrimStart('\\', '/') : "");
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);

    /// <summary>
    /// gh (Windows のもの) が中で動かす Windows の git のための設定。workDir が WSL の中なら、所有者の確認を外す設定を環境変数に足す
    /// (すでに GIT_CONFIG_COUNT があれば、その後ろに)。ほかのパスでは何もしない。ユーザーの git の設定ファイルは書き換えない。
    /// gh は作業フォルダのファイルを書き換えない使い方だけなので、実行権限や改行には影響しない。
    /// </summary>
    public static void AddGitConfig(IDictionary<string, string?> env, string workDir)
    {
        if (!IsWsl(workDir)) return;
        int n = env.TryGetValue("GIT_CONFIG_COUNT", out var c) && int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
        // パスを書く形は、git の版や wsl$ / wsl.localhost の違いで一致しないことがあるので、* にする (WSL の中で動かすときだけ渡す)
        env[$"GIT_CONFIG_KEY_{n}"] = "safe.directory";
        env[$"GIT_CONFIG_VALUE_{n}"] = "*";
        env["GIT_CONFIG_COUNT"] = (n + 1).ToString(CultureInfo.InvariantCulture);
    }
}
