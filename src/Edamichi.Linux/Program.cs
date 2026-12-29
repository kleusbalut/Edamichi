using System.Text;
using Avalonia;
using Avalonia.Media;
using Velopack;

namespace Edamichi.Linux;

/// <summary>
/// Linux 版・macOS 版 (Avalonia) の入口。
/// 引数: [リポジトリのフォルダ …] [--screenshot out.png] [--view history|changes] [--select n] [--dialog merge:ブランチ|rebase:ブランチ|deliver:ブランチ|pull|settings] [--run-dialog] [--lang ja|en] [--terms ja|en] [--theme dark|light]
/// --screenshot を付けるとテストモード (設定を読み書きしない・本物の gh を呼ばない) で起動し、読み込み後の画面を PNG に保存して終了する。
/// </summary>
public static class Program
{
    /// <summary>引数で渡されたリポジトリ (前回のタブに足して開く)。</summary>
    public static List<string> StartupRepos { get; } = new();
    /// <summary>--screenshot: 画面を保存して終了する (テスト・確認用)。</summary>
    public static string? ScreenshotPath { get; private set; }
    /// <summary>--view changes: ローカル変更の画面で開く。</summary>
    public static string? StartView { get; private set; }
    /// <summary>--select n: n 番目 (0 始まり) のコミットを選ぶ (省略時は HEAD)。</summary>
    public static int? SelectIndex { get; private set; }
    /// <summary>--dialog merge:main など: 取り込みのダイアログを開いた状態にする。</summary>
    public static string? StartDialog { get; private set; }
    /// <summary>--run-dialog: --dialog で開いたダイアログを既定の選択のまま実行し、結果の画面を撮る。</summary>
    public static bool RunDialog { get; private set; }

    public static Settings AppSettings { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            // 更新の途中で起動されたときの処理。ダウンロード済みの更新を起動時に勝手に適用しない (「更新して再起動」を押したときだけ)。
            // この exe の Main に直接書くこと (vpk pack が、ここで呼んでいるかを確かめる)
            VelopackApp.Build().SetArgs(args).SetAutoApplyOnStartup(false).Run();
        }
        catch
        {
            // Velopack で作っていないビルドなどでも、起動は続ける
        }
        // 動作確認用 (画面なし): 更新の確認・適用だけをして終了する (tools/ci/update-test.sh)
        if (args.Length >= 2 && args[0] == "--update-selftest")
        {
            var (ok, log) = Updates.AppUpdater.SelfTestAsync(apply: args.Contains("--apply")).GetAwaiter().GetResult();
            File.WriteAllText(args[1], log);
            return ok ? 0 : 1;
        }

        // 差分の文字コード (Shift-JIS など) の判定に使う
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // git などを起動する前に
        if (OperatingSystem.IsMacOS())
            Environment.SetEnvironmentVariable("PATH", MacIntegration.AddToolPaths(Environment.GetEnvironmentVariable("PATH"), Directory.Exists));

        string? lang = null, terms = null, theme = null;
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--screenshot" && i + 1 < args.Length) ScreenshotPath = Path.GetFullPath(args[++i]);
            else if (a == "--view" && i + 1 < args.Length) StartView = args[++i];
            else if (a == "--select" && i + 1 < args.Length && int.TryParse(args[++i], out var n)) SelectIndex = n;
            else if (a == "--dialog" && i + 1 < args.Length) StartDialog = args[++i];
            else if (a == "--run-dialog") RunDialog = true;
            else if (a == "--lang" && i + 1 < args.Length) lang = args[++i];
            else if (a == "--terms" && i + 1 < args.Length) terms = args[++i];
            else if (a == "--theme" && i + 1 < args.Length) theme = args[++i];
            else if (!a.StartsWith("--", StringComparison.Ordinal)) StartupRepos.Add(Path.GetFullPath(a));
        }
        LeaveStartupFolder();   // 引数の相対パスを直したあとで

        AppEnv.TestMode = ScreenshotPath != null || Environment.GetEnvironmentVariable("EDAMICHI_TEST") == "1";
        AppSettings = AppEnv.TestMode ? new Settings() : Settings.Load();
        ApplyAppearance(lang, terms, theme);

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// カレントフォルダをホームに移す。Avalonia は、ファイルや URL を開くコマンド (open・xdg-open) を名前だけで起動するので、
    /// リポジトリの中から起動されたときに、その中の同じ名前のファイルを動かしてしまわないように。
    /// </summary>
    internal static void LeaveStartupFolder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Environment.CurrentDirectory = home.Length > 0 ? home : "/";
    }

    /// <summary>設定の言語・Git 用語・テーマを使うようにする (画面はこのあと作る)。引数で渡したものは、設定より優先し、保存しない。</summary>
    internal static void ApplyAppearance(string? lang = null, string? terms = null, string? theme = null)
    {
        // 画面の言語: 設定、なければ OS の表示言語。テストでは日本語 (Windows 版と同じ)
        Loc.Init(lang ?? AppSettings.Language ?? (AppEnv.TestMode ? "ja" : Loc.DetectLanguage()));
        // 英語の画面では Git 用語も英語 (Windows 版と同じ。カタカナ表記は日本語の画面だけ)
        Terms.English = Loc.English || (terms != null ? terms != "ja" : AppSettings.GitTermsEnglish);
        Palette.Light = string.Equals(theme ?? AppSettings.Theme, "Light", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>テスト用: 保存した設定を読み直す。</summary>
    internal static void ReloadSettings() => AppSettings = Settings.Load();

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<LinuxApp>()
            .UsePlatformDetect()
            .With(new FontManagerOptions
            {
                // 日本語を含む文言が多いので、既定の字体は日本語のあるものに (なければ OS の既定)
                DefaultFamilyName = Palette.UiFontName,
                FontFallbacks = Palette.FallbackFontNames.Select(n => new FontFallback { FontFamily = new FontFamily(n) }).ToArray(),
            })
            .LogToTrace();
}
