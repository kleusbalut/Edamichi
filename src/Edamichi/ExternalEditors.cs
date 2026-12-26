using System.Diagnostics;

namespace Edamichi;

/// <summary>
/// 外部のエディタ (いまは VS Code)。ファイル・フォルダを開く、2 つのファイルの差分を表示する。
/// 別のエディタに対応するときは <see cref="ExternalEditors.Known"/> に候補を足す (実行ファイルの場所と、引数の組み立て)。
/// </summary>
public sealed record ExternalEditor(string Id, string Name, string Exe, ExternalEditorArgs Args)
{
    public void OpenFile(string fullPath) => Start(Args.OpenFile(fullPath));

    /// <summary>フォルダ (リポジトリのルート) を開き、file があればそのファイルも開く。</summary>
    public void OpenFolder(string folder, string? file = null) => Start(Args.OpenFolder(folder, file));

    /// <summary>left (変更前) と right (変更後) の差分を表示する。</summary>
    public void Diff(string left, string right) => Start(Args.Diff(left, right));

    private void Start(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }
}

/// <summary>エディタごとの引数の組み立て。</summary>
public sealed record ExternalEditorArgs(
    Func<string, IEnumerable<string>> OpenFile,
    Func<string, string?, IEnumerable<string>> OpenFolder,
    Func<string, string, IEnumerable<string>> Diff);

public static class ExternalEditors
{
    /// <summary>VS Code の引数 (code コマンドと同じ: フォルダ + -g ファイル、--diff 左 右)。</summary>
    public static readonly ExternalEditorArgs VsCodeArgs = new(
        file => new[] { file },
        (folder, file) => file == null ? new[] { folder } : new[] { folder, "-g", file },
        (left, right) => new[] { "--diff", left, right });

    /// <summary>対応しているエディタ: Id・表示名・実行ファイルの候補・引数。</summary>
    private static readonly (string Id, string Name, Func<IEnumerable<string>> Candidates, ExternalEditorArgs Args)[] Known =
    {
        ("vscode", "VS Code", VsCodeCandidates, VsCodeArgs),
    };

    private static IEnumerable<string> VsCodeCandidates()
    {
        string? Env(string name) => Environment.GetEnvironmentVariable(name);
        if (!OperatingSystem.IsWindows())
        {
            // code コマンド。Finder から起動した Mac のアプリの PATH には /usr/local/bin などがないので、決まった場所も見る
            foreach (var dir in (Env("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).Concat(new[] { "/usr/local/bin", "/opt/homebrew/bin", "/snap/bin", "/usr/bin" }))
                yield return Path.Combine(dir, "code");
            foreach (var apps in new[] { "/Applications", Path.Combine(Env("HOME") ?? "/", "Applications") })
                yield return Path.Combine(apps, "Visual Studio Code.app/Contents/Resources/app/bin/code");
            yield break;
        }
        if (Env("LOCALAPPDATA") is { } local) yield return Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe");
        if (Env("ProgramFiles") is { } pf) yield return Path.Combine(pf, "Microsoft VS Code", "Code.exe");
        if (Env("ProgramFiles(x86)") is { } pf86) yield return Path.Combine(pf86, "Microsoft VS Code", "Code.exe");
        // PATH の code コマンド (…\Microsoft VS Code\bin\code.cmd) から、隣の Code.exe を探す
        foreach (var dir in (Env("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string cmd;
            try { cmd = Path.Combine(dir.Trim(), "code.cmd"); } catch { continue; }
            if (File.Exists(cmd) && Path.GetDirectoryName(Path.GetDirectoryName(cmd)) is { } home)
                yield return Path.Combine(home, "Code.exe");
        }
    }

    private static IReadOnlyList<ExternalEditor>? s_installed;

    /// <summary>インストールされているエディタ (最初に調べた結果を使う)。テストでは Override で差し替える。</summary>
    public static IReadOnlyList<ExternalEditor> Installed => Override ?? (s_installed ??= Detect());

    /// <summary>テスト用: 見つかったことにするエディタ。</summary>
    public static IReadOnlyList<ExternalEditor>? Override { get; set; }

    private static List<ExternalEditor> Detect()
    {
        var list = new List<ExternalEditor>();
        foreach (var (id, name, candidates, args) in Known)
            if (candidates().FirstOrDefault(File.Exists) is { } exe)
                list.Add(new ExternalEditor(id, name, exe, args));
        return list;
    }

    public static ExternalEditor? Find(string? id) => id == null ? null : Installed.FirstOrDefault(e => e.Id == id);

    /// <summary>差分の表示用に、ある時点のファイルの中身を一時フォルダに書き出す (名前は「ラベル_ファイル名」)。</summary>
    public static string WriteTemp(string label, string path, byte[] bytes)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Edamichi", "diff", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{label}_{Path.GetFileName(path)}");
        File.WriteAllBytes(file, bytes);
        return file;
    }
}
