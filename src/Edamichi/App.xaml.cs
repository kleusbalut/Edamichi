using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Edamichi;

public partial class App : Application
{
    /// <summary>--screenshot 指定時の出力先 (テスト用。ウィンドウは画面外・非アクティブで開く)。</summary>
    public static string? ScreenshotPath { get; private set; }
    public static string? ScreenshotView { get; private set; }
    public static List<string> StartupRepos { get; } = new();
    /// <summary>--layout a|b で起動時のレイアウトを指定 (設定より優先)。</summary>
    public static HistoryLayout? LayoutOverride { get; private set; }
    /// <summary>テスト用: 読み込み後にレイアウトを切り替えてから撮影する。</summary>
    public static bool ScreenshotToggleLayout { get; private set; }
    /// <summary>テスト用: 読み込み後に新しいタブ (スタートページ) を開いてから撮影する。</summary>
    public static bool ScreenshotNewTab { get; private set; }
    /// <summary>撮影のウィンドウの幅 (--window-width。狭いウィンドウの表示の確認)。</summary>
    public static double? ScreenshotWindowWidth { get; private set; }
    /// <summary>テスト用: 開くリポジトリのタブを、この数だけ並べる (--repeat-tab)。</summary>
    public static int TestRepeatTab { get; private set; }
    /// <summary>テスト用: タブをドラッグしてタブバーの端に寄せた状態にする (--tab-drag-edge)。</summary>
    public static bool TestTabDragScroll { get; private set; }
    /// <summary>テスト用: テストモードでも自動フェッチを有効にする (通常テストでは無効)。</summary>
    public static bool TestAutoFetch { get; private set; }
    /// <summary>テスト用: --dialog pull|settings でダイアログの中身だけを撮影する。</summary>
    public static string? ScreenshotDialog { get; private set; }
    /// <summary>テスト用: --dialog で開いたダイアログを既定の選択のまま実行する。</summary>
    public static bool TestRunDialog { get; private set; }
    // TestMode / UiTest / GitHubApiOverride / GitHubRepoOverride は画面に依存しない部分 (Edamichi.Core) からも参照するので、値は AppEnv に置く
    /// <summary>テスト用: GitHub API の URL を差し替える (ローカルの偽サーバー)。</summary>
    public static string? GitHubApiOverride { get => AppEnv.GitHubApiOverride; private set => AppEnv.GitHubApiOverride = value; }
    /// <summary>テスト用: ファイル名の表示方法 (name / full)。</summary>
    public static string? PathModeOverride { get; private set; }
    /// <summary>テスト用: 開いたリポジトリで使うアカウント (リポジトリごとの設定の代わり)。</summary>
    public static string? TestRepoAccount { get; private set; }
    /// <summary>テスト用: Edamichi の既定のアカウント (github.com)。</summary>
    public static string? TestDefaultAccount { get; private set; }
    /// <summary>テスト用: GitHub のリポジトリ (owner/name) を指定する。</summary>
    public static string? GitHubRepoOverride { get => AppEnv.GitHubRepoOverride; private set => AppEnv.GitHubRepoOverride = value; }
    /// <summary>テスト用: pulls[:番号] / issues[:番号] / pulls:番号:files を開いて撮影する。</summary>
    public static string? ScreenshotGitHubView { get; private set; }
    /// <summary>テスト用: 自分の作業の絞り込み (review / author / assignee)。</summary>
    public static string? ScreenshotGitHubMine { get; private set; }
    /// <summary>テスト用: 一覧の並び順 (例: created-asc / number-desc)。</summary>
    public static string? ScreenshotGitHubSort { get; private set; }
    /// <summary>テスト用: Issue 作成で n 番目 (0 始まり) のテンプレートを選んだことにする。</summary>
    public static int? TestIssueTemplate { get; private set; }
    /// <summary>テスト用: 起動後にテーマを切り替え (ウィンドウ作り直し)、新しいウィンドウを撮影する。</summary>
    public static bool ScreenshotSwitchTheme { get; set; }
    /// <summary>--theme dark|light (テスト用、設定より優先)。</summary>
    public static string? ThemeOverride { get; private set; }

    /// <summary>テスト用: 取り込みのプレビューをテストでもアニメーションさせる (途中の状態を撮る)。</summary>
    public static bool TestAnimate { get; private set; }
    /// <summary>テスト用: タブのグループ ("名前:色:タブの番号,番号[:collapsed]")。</summary>
    public static List<string> TestTabGroups { get; } = new();
    /// <summary>テスト用: ピン留めするブランチ (--pin main --pin remote:origin/main)。</summary>
    public static List<string> TestPins { get; } = new();
    /// <summary>テスト用: 先頭からこの数のタブをピン留めする (--pin-tabs)。</summary>
    public static int TestPinTabs { get; private set; }
    /// <summary>テスト用: リポジトリのフォルダ (--repo-folder、複数可)。</summary>
    public static List<string> TestRepoFolders { get; } = new();
    /// <summary>テスト用: 最近使ったリポジトリ (--recent、複数可)。</summary>
    public static List<string> TestRecent { get; } = new();
    /// <summary>テスト用: 選んだコミットの変更ファイルからこのファイルを選ぶ (--commit-file)。</summary>
    public static string? TestCommitFile { get; private set; }
    /// <summary>テスト用: メニューの n 番目の項目を選択中 (マウスが乗った状態) にして撮る (--highlight-item)。</summary>
    public static int? TestHighlightItem { get; private set; }
    /// <summary>テスト用: タイトルバーのクイック起動の入力欄を隠す (--hide-quick-bar)。</summary>
    public static bool TestHideQuickBar { get; private set; }
    /// <summary>テスト用: ファイルブラウザで選ぶファイル (--browse-file)。</summary>
    public static string? TestBrowseFile { get; private set; }
    /// <summary>テスト用: ダイアログを n 枚の連番画像で撮る (アニメーションの GIF 作成用。--screenshot は frame-{0:000}.png のような書式)。</summary>
    public static int GifFrames { get; private set; }
    /// <summary>テスト用: コミットの検索欄にこの文字列を入れてから撮影する。</summary>
    public static string? ScreenshotSearch { get; private set; }
    /// <summary>テスト用: クイック起動をこの文字列で開いてから撮影する。</summary>
    public static string? ScreenshotQuick { get; private set; }
    /// <summary>テスト用: サイドバーを折りたたんだ状態で開く。</summary>
    public static bool TestSidebarCollapsed { get; private set; }
    /// <summary>テスト用: 現在のブランチをプッシュしてみる (拒否されたときのエラー表示を確認)。</summary>
    public static bool ScreenshotTryPush { get; private set; }
    /// <summary>テスト用: 指定ブランチをマージしてみる (コンフリクト表示の確認)。</summary>
    public static string? ScreenshotTryMerge { get; private set; }
    /// <summary>テスト用: n 番目 (0 始まり) のコンフリクトファイルを選んで撮影する。</summary>
    public static int ScreenshotConflictIndex { get; private set; }
    /// <summary>テスト用: 差分を左右表示で開く。</summary>
    public static bool TestSideBySide { get; private set; }
    /// <summary>テスト用: ローカル変更の差分で変更行を n 行選択してから撮影する。</summary>
    public static int ScreenshotSelectLines { get; private set; }
    /// <summary>撮影用: ローカル変更の差分で文字列を選ぶ (行:位置:行:位置[:側])。</summary>
    public static string? ScreenshotSelectText { get; private set; }
    /// <summary>撮影用: ローカル変更の一覧で選ぶ行のパス (未ステージから探す)。</summary>
    public static string? ScreenshotSelectChange { get; private set; }

    /// <summary>
    /// --ui-test: UI テスト (tests/Edamichi.UiTests) から操作される。テストモード (偽の gh・設定を読まない) のまま、
    /// ウィンドウを画面に出して前面に表示する (撮影用のテストモードは画面外に置く)。
    /// </summary>
    public static bool UiTest { get => AppEnv.UiTest; private set => AppEnv.UiTest = value; }

    /// <summary>--diff-editor vscode (テスト用: 差分を表示するエディタ)。</summary>
    public static string? DiffEditorOverride { get; private set; }

    /// <summary>--lang en|ja (テスト用、設定より優先)。</summary>
    public static string? LanguageOverride { get; private set; }

    /// <summary>--terms en|ja (テスト用、設定より優先)。</summary>
    public static bool? TermsOverride { get; private set; }

    public static bool IsDark { get; private set; } = true;

    /// <summary>配色を読み込む。切り替え後は MainWindow を作り直して反映する (StaticResource のため)。</summary>
    public static void ApplyTheme(string theme)
    {
        var name = string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        IsDark = name == "Dark";
        var md = Current.Resources.MergedDictionaries;
        md.Clear();
        md.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/Edamichi;component/Themes/Colors.{name}.xaml") });
        md.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Edamichi;component/Themes/Controls.xaml") });
        Graph.GraphCell.RefreshTheme();
    }
    public static bool TestMode { get => AppEnv.TestMode; private set => AppEnv.TestMode = value; }

    /// <summary>
    /// テスト用: 撮影の途中経過を書き出す (環境変数 EDAMICHI_TRACE のファイルに)。撮影が時間切れになったとき、どこで止まったかを調べるため。
    /// </summary>
    public static void Trace(string message)
    {
        if (Environment.GetEnvironmentVariable("EDAMICHI_TRACE") is not { Length: > 0 } path) return;
        try { File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}\n"); } catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        for (int i = 0; i < e.Args.Length; i++)
        {
            var a = e.Args[i];
            if (a == "--screenshot" && i + 1 < e.Args.Length) ScreenshotPath = e.Args[++i];
            else if (a == "--view" && i + 1 < e.Args.Length) ScreenshotView = e.Args[++i];
            else if (a == "--layout" && i + 1 < e.Args.Length)
                LayoutOverride = e.Args[++i].ToLowerInvariant() is "b" or "columns" ? HistoryLayout.Columns : HistoryLayout.Stacked;
            else if (a == "--toggle-layout") ScreenshotToggleLayout = true;
            else if (a == "--theme" && i + 1 < e.Args.Length) ThemeOverride = e.Args[++i];
            else if (a == "--new-tab") ScreenshotNewTab = true;
            else if (a == "--tab-drag-edge") TestTabDragScroll = true;
            else if (a == "--repeat-tab" && i + 1 < e.Args.Length) TestRepeatTab = int.Parse(e.Args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else if (a == "--window-width" && i + 1 < e.Args.Length) ScreenshotWindowWidth = double.Parse(e.Args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else if (a == "--auto-fetch") TestAutoFetch = true;
            else if (a == "--switch-theme") ScreenshotSwitchTheme = true;
            else if (a == "--diff-side") TestSideBySide = true;
            else if (a == "--quick" && i + 1 < e.Args.Length) ScreenshotQuick = e.Args[++i];
            else if (a == "--search" && i + 1 < e.Args.Length) ScreenshotSearch = e.Args[++i];
            else if (a == "--animate") TestAnimate = true;
            else if (a == "--settings-page" && i + 1 < e.Args.Length) Edamichi.MainWindow.SettingsStartPage = int.Parse(e.Args[++i], CultureInfo.InvariantCulture);
            else if (a == "--tab-group" && i + 1 < e.Args.Length) TestTabGroups.Add(e.Args[++i]);
            else if (a == "--pin" && i + 1 < e.Args.Length) TestPins.Add(e.Args[++i]);
            else if (a == "--pin-tabs" && i + 1 < e.Args.Length) TestPinTabs = int.Parse(e.Args[++i], CultureInfo.InvariantCulture);
            else if (a == "--repo-folder" && i + 1 < e.Args.Length) TestRepoFolders.Add(Path.GetFullPath(e.Args[++i]));
            else if (a == "--hide-quick-bar") TestHideQuickBar = true;
            else if (a == "--prefer-preview") Views.DiffView.PreferPreview = true;
            else if (a == "--highlight-item" && i + 1 < e.Args.Length) TestHighlightItem = int.Parse(e.Args[++i], CultureInfo.InvariantCulture);
            else if (a == "--commit-file" && i + 1 < e.Args.Length) TestCommitFile = e.Args[++i];
            else if (a == "--recent" && i + 1 < e.Args.Length) TestRecent.Add(Path.GetFullPath(e.Args[++i]));
            else if (a == "--browse-file" && i + 1 < e.Args.Length) TestBrowseFile = e.Args[++i];
            else if (a == "--frames" && i + 1 < e.Args.Length) { GifFrames = int.Parse(e.Args[++i], CultureInfo.InvariantCulture); TestAnimate = true; }
            else if (a == "--sidebar-collapsed") TestSidebarCollapsed = true;
            else if (a == "--try-push") ScreenshotTryPush = true;
            else if (a == "--try-merge" && i + 1 < e.Args.Length) ScreenshotTryMerge = e.Args[++i];
            else if (a == "--conflict-index" && i + 1 < e.Args.Length) ScreenshotConflictIndex = int.Parse(e.Args[++i], CultureInfo.InvariantCulture);
            else if (a == "--select-lines" && i + 1 < e.Args.Length) ScreenshotSelectLines = int.Parse(e.Args[++i], CultureInfo.InvariantCulture);
            else if (a == "--select-text" && i + 1 < e.Args.Length) ScreenshotSelectText = e.Args[++i];
            else if (a == "--select-change" && i + 1 < e.Args.Length) ScreenshotSelectChange = e.Args[++i];
            else if (a == "--ui-test") UiTest = true;
            else if (a == "--diff-editor" && i + 1 < e.Args.Length) DiffEditorOverride = e.Args[++i];
            else if (a == "--lang" && i + 1 < e.Args.Length) LanguageOverride = e.Args[++i].ToLowerInvariant();
            else if (a == "--terms" && i + 1 < e.Args.Length) TermsOverride = e.Args[++i].ToLowerInvariant() != "ja";
            else if (a == "--dialog" && i + 1 < e.Args.Length) ScreenshotDialog = e.Args[++i];
            else if (a == "--run-dialog") TestRunDialog = true;
            else if (a == "--path-mode" && i + 1 < e.Args.Length) PathModeOverride = e.Args[++i];
            else if (a == "--repo-account" && i + 1 < e.Args.Length) TestRepoAccount = e.Args[++i];
            else if (a == "--default-account" && i + 1 < e.Args.Length) TestDefaultAccount = e.Args[++i];
            else if (a == "--github-api" && i + 1 < e.Args.Length) GitHubApiOverride = e.Args[++i];
            else if (a == "--github-repo" && i + 1 < e.Args.Length) GitHubRepoOverride = e.Args[++i];
            else if (a == "--github-view" && i + 1 < e.Args.Length) ScreenshotGitHubView = e.Args[++i];
            else if (a == "--github-mine" && i + 1 < e.Args.Length) ScreenshotGitHubMine = e.Args[++i];
            else if (a == "--github-sort" && i + 1 < e.Args.Length) ScreenshotGitHubSort = e.Args[++i];
            else if (a == "--issue-template" && i + 1 < e.Args.Length) TestIssueTemplate = int.Parse(e.Args[++i], CultureInfo.InvariantCulture);
            else if (a == "--update-available" && i + 1 < e.Args.Length) Updates.AppUpdater.Fake = new Updates.FakeUpdateBackend(e.Args[++i]);
            else if (!a.StartsWith("--", StringComparison.Ordinal)) StartupRepos.Add(a);
        }
        TestMode = ScreenshotPath != null || UiTest || Environment.GetEnvironmentVariable("EDAMICHI_TEST") == "1";
        var settings = TestMode && !UiTest ? new Settings() : Settings.Load();
        // 画面の言語は、ほかのクラスが文言を作るより先に決める (static な一覧なども L() で作るため)。
        // 初回は OS の表示言語から決めて保存する (日本語以外は英語)。テストは既定で日本語
        var language = LanguageOverride ?? settings.Language;
        if (language == null)
        {
            language = TestMode ? "ja" : Loc.DetectLanguage();
            if (!TestMode) { settings.Language = language; settings.Save(); }
        }
        Loc.Init(language);
        if (TestMode)
        {
            // テストでは本物の GitHub CLI・GitHub に触らない (gh は偽物、gitignore のテンプレートは偽の API から。なければ取得しない)
            Git.GhCli.Fake = Git.GhCliFake.RunAsync;
            var api = GitHubApiOverride ?? "http://127.0.0.1:9";
            Git.GitignoreTemplates.ApiBase = api;
            Git.GitignoreTemplates.RawBase = api.TrimEnd('/') + "/gitignore/raw";
        }

        DispatcherUnhandledException += OnUnhandled;
        ApplyTheme(ThemeOverride ?? settings.Theme);
        // 英語の画面では Git 用語も英語
        Terms.English = Loc.English || (TermsOverride ?? settings.GitTermsEnglish);
        Views.SubmitKey.EnterSends = settings.EnterToSend;
        Views.IntegratePreview.Animate = settings.IntegrateAnimation;
        Views.MenuIcons.Register();
        base.OnStartup(e);

        var w = new MainWindow(); // テスト時の画面外・非アクティブ配置は MainWindow のコンストラクタで行う
        MainWindow = w;
        w.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // 訳の確認用: 英語の画面で訳がなかった文言を書き出す
        if (Environment.GetEnvironmentVariable("EDAMICHI_LOC_MISSING") is { Length: > 0 } path)
            try { Loc.WriteMissing(path); } catch { }
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (TestMode)
        {
            Console.Error.WriteLine(e.Exception);
            try { File.AppendAllText(Path.Combine(Settings.Dir, "error.log"), DateTime.Now + " " + e.Exception + "\n"); } catch { }
            return;
        }
        Dialogs.MessageDialog.Show(MainWindow, L("予期しないエラー"), e.Exception.Message, e.Exception.ToString());
    }
}
