using System.Diagnostics;

namespace Edamichi.Git;

/// <summary>WSL の中のリポジトリで、WSL の中の git を動かす (wsl.exe -d 名前 --cd / --exec env … git -C フォルダ …)。</summary>
public static class WslGit
{
    /// <summary>WSL の中に git がないときの終了コード (env が返す)。</summary>
    public const int NotInstalled = 127;

    /// <summary>
    /// wsl.exe の引数と環境変数を入れる。--exec はシェルを通さないので、引数は書いたとおりに git に届く。
    /// 場所は git -C で指定する: wsl.exe の --cd は、フォルダがないと別の場所のまま動かしてしまう (-C なら git が止まる)。
    /// Windows の環境変数は WSL に引き継がれないので、git に渡すものは env で渡す。
    /// </summary>
    public static void Fill(ProcessStartInfo psi, WslLocation at, IEnumerable<string> gitArgs, IEnumerable<KeyValuePair<string, string>> env)
    {
        var vars = new Dictionary<string, string>(env)
        {
            // 鍵のパスフレーズやホストの確認を端末に聞いて、見えないまま止まらないように (答えられないので失敗にする)
            ["SSH_ASKPASS"] = "/bin/false",
            ["SSH_ASKPASS_REQUIRE"] = "force",
        };
        foreach (var a in new[] { "-d", at.Distro, "--cd", "/", "--exec", "env" }) psi.ArgumentList.Add(a);
        foreach (var kv in vars) psi.ArgumentList.Add($"{kv.Key}={kv.Value}");
        foreach (var a in new[] { "git", "-C", at.LinuxPath }) psi.ArgumentList.Add(a);
        string? prev = null;
        foreach (var a in gitArgs)
        {
            psi.ArgumentList.Add(prev == "-m" ? a : WslPath.ToLinuxArg(a, at));   // メッセージは直さない
            prev = a;
        }
        psi.Environment["WSL_UTF8"] = "1";   // wsl.exe 自身のエラーを UTF-8 で
        // WSL の中から起動する Windows の Git Credential Manager と gh (GH_TOKEN など) まで届ける
        foreach (var name in vars.Keys.Where(k => k == "GCM_INTERACTIVE" || k.EndsWith("_TOKEN", StringComparison.Ordinal)))
        {
            psi.Environment[name] = vars[name];
            psi.Environment["WSLENV"] = psi.Environment.TryGetValue("WSLENV", out var w) && !string.IsNullOrEmpty(w) ? w + ":" + name : name;
        }
    }

    private static readonly HashSet<string> NetworkCommands = new(StringComparer.Ordinal)
        { "fetch", "pull", "push", "clone", "ls-remote", "remote", "submodule", "credential", "lfs" };

    /// <summary>リモートに接続する (資格情報が要るかもしれない) コマンドか。前に付く -c key=value は飛ばす。</summary>
    public static bool UsesNetwork(IReadOnlyList<string> args)
    {
        int i = 0;
        while (i + 1 < args.Count && args[i] == "-c") i += 2;
        return i < args.Count && NetworkCommands.Contains(args[i]);
    }

    /// <summary>Windows の Git Credential Manager を WSL の中の git から使う設定。exe は Windows のパス。</summary>
    public static string[] CredentialHelperArgs(string exe) =>
        new[] { "-c", "credential.helper=!\"$(wslpath '" + exe.Replace("'", "'\\''") + "')\"" };

    private static Task<string?>? s_manager;

    /// <summary>Git for Windows に入っている Git Credential Manager (なければ null)。</summary>
    public static Task<string?> FindCredentialManagerAsync() => s_manager ??= FindAsync();

    private static async Task<string?> FindAsync()
    {
        var r = await GitRunner.RunAsync(Environment.SystemDirectory, new[] { "--exec-path" }).ConfigureAwait(false);
        if (!r.Ok) return null;
        var core = r.Stdout.Trim();   // C:/Program Files/Git/mingw64/libexec/git-core
        return new[] { Path.Combine(core, "..", "..", "bin"), core }
            .SelectMany(d => new[] { "git-credential-manager.exe", "git-credential-manager-core.exe" }.Select(n => Path.GetFullPath(Path.Combine(d, n))))
            .FirstOrDefault(File.Exists);
    }
}
