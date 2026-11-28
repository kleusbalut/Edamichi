using System.Net.Http;
using System.Text.Json;

namespace Edamichi.Git;

/// <summary>フォルダの中身から選んだ .gitignore のテンプレートの候補。Path は github/gitignore の中のパス (拡張子なし)。</summary>
public sealed record GitignoreSuggestion(string Name, string Path, string Reason, bool Checked);

/// <summary>
/// .gitignore のテンプレート。Git 本体にはテンプレートがないため、GitHub 公式の github/gitignore
/// (https://github.com/github/gitignore。GitHub でリポジトリを作るときに選べるもの) を使う。
/// フォルダの中のファイル (*.csproj, package.json など) から、合うテンプレートを推測する。
/// </summary>
public static class GitignoreTemplates
{
    public const string SourceUrl = "https://github.com/github/gitignore";
    /// <summary>テンプレート名の一覧 (GitHub API)。テスト時は偽の API に向ける。</summary>
    public static string ApiBase { get; set; } = "https://api.github.com";
    /// <summary>テンプレートの本文 (リポジトリのファイルをそのまま取得)。</summary>
    public static string RawBase { get; set; } = "https://raw.githubusercontent.com/github/gitignore/main";

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Edamichi");
        return h;
    }

    /// <summary>一覧が取れないとき (オフラインなど) に出す、よく使うテンプレート。</summary>
    public static readonly string[] Common =
    {
        "VisualStudio", "Dotnet", "Node", "Python", "Java", "Maven", "Gradle", "Go", "Rust", "C++", "C", "CMake",
        "Unity", "UnrealEngine", "Android", "Swift", "Ruby", "Dart", "Composer", "Terraform", "Qt", "Delphi", "R",
    };

    /// <summary>OS やエディタのテンプレート (github/gitignore の Global フォルダ)。</summary>
    public static readonly (string Name, string Path)[] Globals =
    {
        ("Windows", "Global/Windows"), ("macOS", "Global/macOS"), ("Linux", "Global/Linux"),
        ("VisualStudioCode", "Global/VisualStudioCode"), ("JetBrains", "Global/JetBrains"),
    };

    private sealed record Rule(string Name, string Path, string Reason, Func<Scan, bool> Match);

    private sealed class Scan
    {
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);   // ファイル名
        public HashSet<string> Exts { get; } = new(StringComparer.OrdinalIgnoreCase);    // 拡張子
        public HashSet<string> Dirs { get; } = new(StringComparer.OrdinalIgnoreCase);    // 直下のフォルダ名
        public bool Any(params string[] names) => names.Any(n => n.StartsWith('.') ? Exts.Contains(n) : Files.Contains(n));
    }

    private static readonly Rule[] Rules =
    {
        new("VisualStudio", "VisualStudio", L("*.sln / *.csproj などがある (Visual Studio・.NET)"), s => s.Any(".sln", ".csproj", ".vbproj", ".fsproj", ".vcxproj", ".slnx")),
        new("Node", "Node", L("package.json がある (Node.js)"), s => s.Any("package.json")),
        new("Python", "Python", L("*.py / requirements.txt / pyproject.toml がある"), s => s.Any(".py", "requirements.txt", "pyproject.toml", "setup.py", "Pipfile")),
        new("Maven", "Maven", L("pom.xml がある"), s => s.Any("pom.xml")),
        new("Gradle", "Gradle", L("build.gradle がある"), s => s.Any("build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts")),
        new("Java", "Java", L("*.java がある"), s => s.Any(".java", "pom.xml", "build.gradle")),
        new("Go", "Go", L("go.mod / *.go がある"), s => s.Any("go.mod", ".go")),
        new("Rust", "Rust", L("Cargo.toml がある"), s => s.Any("Cargo.toml")),
        new("Unity", "Unity", L("Assets と ProjectSettings フォルダがある (Unity)"), s => s.Dirs.Contains("Assets") && s.Dirs.Contains("ProjectSettings")),
        new("UnrealEngine", "UnrealEngine", L("*.uproject がある (Unreal Engine)"), s => s.Any(".uproject")),
        new("CMake", "CMake", L("CMakeLists.txt がある"), s => s.Any("CMakeLists.txt")),
        new("C++", "C++", L("*.cpp / *.hpp がある"), s => s.Any(".cpp", ".cc", ".cxx", ".hpp", ".hh")),
        new("C", "C", L("*.c がある"), s => s.Any(".c") && !s.Any(".cpp", ".cc")),
        new("Android", "Android", L("AndroidManifest.xml がある"), s => s.Any("AndroidManifest.xml")),
        new("Swift", "Swift", L("*.swift / Package.swift がある"), s => s.Any(".swift", "Package.swift")),
        new("Ruby", "Ruby", L("Gemfile / *.rb がある"), s => s.Any("Gemfile", ".rb")),
        new("Dart", "Dart", L("pubspec.yaml がある (Dart / Flutter)"), s => s.Any("pubspec.yaml")),
        new("Composer", "Composer", L("composer.json がある (PHP)"), s => s.Any("composer.json")),
        new("Terraform", "Terraform", L("*.tf がある"), s => s.Any(".tf")),
        new("Qt", "Qt", L("*.pro / *.ui がある (Qt)"), s => s.Any(".pro", ".ui")),
        new("Delphi", "Delphi", L("*.dpr / *.dproj がある"), s => s.Any(".dpr", ".dproj")),
        new("R", "R", L("*.R / *.Rproj がある"), s => s.Any(".R", ".Rproj")),
        new("VisualStudioCode", "Global/VisualStudioCode", L(".vscode フォルダがある"), s => s.Dirs.Contains(".vscode")),
        new("JetBrains", "Global/JetBrains", L(".idea フォルダがある (JetBrains の IDE)"), s => s.Dirs.Contains(".idea")),
    };

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "node_modules", "bin", "obj", ".vs", "packages", "target", "build", "dist", "Library", "venv", ".venv", "__pycache__" };

    /// <summary>フォルダの中 (3 階層まで) を見て、合いそうなテンプレートを返す。Windows (Thumbs.db など) は常に候補に入れる。</summary>
    public static List<GitignoreSuggestion> Detect(string folder)
    {
        var scan = new Scan();
        int count = 0;
        void Walk(string dir, int depth)
        {
            IEnumerable<string> files, dirs;
            try { files = Directory.EnumerateFiles(dir); dirs = Directory.EnumerateDirectories(dir); }
            catch { return; }
            foreach (var f in files)
            {
                if (++count > 20000) return;
                scan.Files.Add(System.IO.Path.GetFileName(f));
                var ext = System.IO.Path.GetExtension(f);
                if (ext.Length > 0) scan.Exts.Add(ext);
            }
            foreach (var d in dirs)
            {
                var name = System.IO.Path.GetFileName(d);
                if (depth == 0) scan.Dirs.Add(name);
                if (depth < 2 && !SkipDirs.Contains(name) && !name.StartsWith('.')) Walk(d, depth + 1);
            }
        }
        Walk(folder, 0);

        var list = Rules.Where(r => r.Match(scan)).Select(r => new GitignoreSuggestion(r.Name, r.Path, r.Reason, true)).ToList();
        // Java は Maven / Gradle があればそちらに含まれるものが多いが、GitHub でも併用されるので両方を候補に残す
        list.Add(new GitignoreSuggestion("Windows", "Global/Windows", L("Windows が作るファイル (Thumbs.db, desktop.ini など)"), true));
        return list;
    }

    /// <summary>テンプレート名の一覧 (取得できなければよく使うものだけ)。</summary>
    public static async Task<List<string>> ListAsync()
    {
        try
        {
            var json = await Http.GetStringAsync(ApiBase.TrimEnd('/') + "/gitignore/templates");
            var names = JsonSerializer.Deserialize<List<string>>(json);
            if (names is { Count: > 0 }) return names;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }
        return Common.ToList();
    }

    /// <summary>テンプレートの本文を取得する (path は "VisualStudio" や "Global/Windows")。</summary>
    public static async Task<string> FetchAsync(string path)
    {
        var url = RawBase.TrimEnd('/') + "/" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString)) + ".gitignore";
        try { return await Http.GetStringAsync(url); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException(L($"テンプレート {path} を取得できませんでした ({ex.Message})。ネットワークを確認してください"), ex);
        }
    }

    /// <summary>選んだテンプレートを 1 つの .gitignore にまとめる (どこから取ったかを見出しに書く)。</summary>
    public static string Compose(IEnumerable<(string Path, string Text)> parts)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(L("# Edamichi で作成: ")).Append(SourceUrl).Append(L(" のテンプレートを組み合わせています\n"));
        foreach (var (path, text) in parts)
        {
            sb.Append("\n# ==================== ").Append(path).Append(".gitignore ====================\n");
            sb.Append(text.Replace("\r\n", "\n").TrimEnd('\n')).Append('\n');
        }
        return sb.ToString();
    }
}
