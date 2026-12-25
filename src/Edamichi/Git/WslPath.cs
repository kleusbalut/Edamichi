using System.Globalization;

namespace Edamichi.Git;

/// <summary>
/// Windows から見た WSL の中のフォルダ (\\wsl.localhost\Ubuntu\home\… / \\wsl$\Ubuntu\…)。
/// ファイルの所有者が Linux のユーザーなので、Windows の git は「detected dubious ownership in repository」で止まり、
/// リポジトリとして開けない。WSL の中で動かす git・gh にだけ、環境変数 (GIT_CONFIG_COUNT …) で設定を足す
/// (ユーザーの git の設定ファイルは書き換えない。gh や git が中で起動する git にも引き継がれる)。
/// </summary>
public static class WslPath
{
    private static readonly string[] Hosts = { "wsl.localhost", "wsl$" };

    private static readonly (string Key, string Value)[] GitConfig =
    {
        // パスを書く形は、git の版や wsl$ / wsl.localhost の違いで一致しないことがあるので、* にする (WSL の中で動かすときだけ渡す)
        ("safe.directory", "*"),
        // Windows からは実行権限が見えない。Linux で作ったリポジトリの設定 (true) のままだと、実行できるファイルがすべて変更ありになる
        ("core.fileMode", "false"),
    };

    /// <summary>WSL の中のパスか (\\wsl.localhost\名前… / \\wsl$\名前…。区切りは / でもよい。\\?\UNC\ で始まる形も含む)。</summary>
    public static bool IsWsl(string? path)
    {
        if (path == null) return false;
        var p = path.Replace('/', '\\');
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p[8..];
        if (!p.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var parts = p[2..].Split('\\');
        return parts.Length >= 2 && parts[1].Length > 0 && Hosts.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>workDir が WSL の中なら、git に渡す設定を環境変数に足す (すでに GIT_CONFIG_COUNT があれば、その後ろに)。ほかのパスでは何もしない。</summary>
    public static void AddGitConfig(IDictionary<string, string?> env, string workDir)
    {
        if (!IsWsl(workDir)) return;
        int n = env.TryGetValue("GIT_CONFIG_COUNT", out var c) && int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
        foreach (var (key, value) in GitConfig)
        {
            env[$"GIT_CONFIG_KEY_{n}"] = key;
            env[$"GIT_CONFIG_VALUE_{n}"] = value;
            n++;
        }
        env["GIT_CONFIG_COUNT"] = n.ToString(CultureInfo.InvariantCulture);
    }
}
