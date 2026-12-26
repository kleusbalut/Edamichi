using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Edamichi.Git;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>
/// Linux 版・macOS 版のメインウィンドウ: タブバーと、タブごとのリポジトリの画面 (RepoView)、「新しいタブ」の画面。
/// タブの操作は MainWindow.Tabs.cs。
/// </summary>
public sealed partial class MainWindow : Window
{
    private static Settings Settings => Program.AppSettings;
    private readonly Panel _host = new();
    private readonly Border _startPage = new();
    private TabBar _tabBar = null!;

    public MainWindow()
    {
        Title = "Edamichi";
        Width = 1360;
        Height = 860;
        MinWidth = 800;
        MinHeight = 500;
        FontFamily = Palette.UiFont;
        FontSize = 13;
        try { Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Edamichi.Linux/Assets/Edamichi.png"))); } catch { }
        RestoreWindowState();
        BuildFrame();

        // フォルダをウィンドウにドラッグ＆ドロップして開く
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            foreach (var f in e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>())
                if (f.TryGetLocalPath() is { } dropped && Directory.Exists(dropped)) await OpenRepoAsync(dropped);
        });
        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        InitUpdates();
        _notifyTimer.Tick += async (_, _) => await RefreshNotificationsAsync();
        Opened += async (_, _) =>
        {
            try { await OnStartupAsync(); }
            finally { _started.TrySetResult(); }
        };
        // ほかのツール (ターミナルの git など) で変えたときのために、ウィンドウに戻ったら読み直す
        Activated += async (_, _) => { if (_started.Task.IsCompleted && Program.ScreenshotPath == null && _active?.View is { } v) await v.OnActivatedAsync(); };
        // しばらくぶりに戻ってきたら、通知も確かめる
        Activated += async (_, _) => { if (_notifyTimer.IsEnabled && _notifications.LastChecked is { } at && DateTimeOffset.Now - at > TimeSpan.FromSeconds(60)) await RefreshNotificationsAsync(); };
        Closing += (_, _) =>
        {
            SaveWindowState();
            _notifyTimer.Stop();
            _updateTimer.Stop();
            foreach (var t in _tabs) t.View?.Dispose();
        };
    }

    /// <summary>枠 (タブバー・メニューバー・背景) を作る。テーマや言語を変えたときも呼ぶ。</summary>
    private void BuildFrame()
    {
        Background = Palette.Bg0;
        (_host.Parent as Panel)?.Children.Remove(_host);
        _tabBar = new TabBar();
        WireTabBar();
        BuildStartPage();
        if (_startPage.Parent == null) _host.Children.Add(_startPage);
        var root = new DockPanel();
        DockPanel.SetDock(_tabBar, Dock.Top);
        root.Children.Add(_tabBar);
        root.Children.Add(_host);
        _quick = new QuickLaunchPanel();
        Content = new Panel { Children = { root, _quick } };
        if (MacIntegration.IsMac) BuildMacMenu();
    }

    // ------------------------------------------------------------------ メニューバー・ショートカット

    private Task Run(RepoCommand command) => _active?.View?.RunCommandAsync(command) ?? Task.CompletedTask;

    private Task Show(RepoView.NavKind kind)
    {
        _active?.View?.ShowView(kind);
        return Task.CompletedTask;
    }

    /// <summary>PR / Issue の画面 (GitHub のリポジトリのときだけ)。</summary>
    private Task ShowGitHub(bool pulls) => _active?.View is { GitHubRepo: not null } ? Show(pulls ? RepoView.NavKind.Pulls : RepoView.NavKind.Issues) : Task.CompletedTask;

    private Task Search()
    {
        _active?.View?.FocusSearch();
        return Task.CompletedTask;
    }

    private Task Go(int delta) => _active?.View?.GoAsync(delta) ?? Task.CompletedTask;

    /// <summary>差分の表示 (統合 / 左右) を、すべてのタブで切り替えて覚える。</summary>
    internal void SetDiffSideBySide(bool side)
    {
        if (Settings.DiffSideBySide == side) return;
        Settings.DiffSideBySide = side;
        Settings.Save();
        foreach (var t in _tabs) t.View?.SetDiffSideBySide(side);
    }

    /// <summary>そのフォルダを開いているタブを閉じる (ワークツリーを削除したとき)。</summary>
    internal void CloseRepo(string path)
    {
        if (FindTab(path) is { } tab) CloseTab(tab);
    }

    /// <summary>ブラウザで開く (http / https だけ)。</summary>
    internal Task OpenUrlAsync(string url) => OpenUrlAsync(this, url);

    /// <summary>テスト用: ブラウザで開く代わりに呼ぶ。</summary>
    internal static Action<string>? UrlOpened { get; set; }

    internal static async Task OpenUrlAsync(TopLevel from, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        if (UrlOpened is { } opened) opened(url);
        else if (!AppEnv.TestMode) await from.Launcher.LaunchUriAsync(uri);
    }

    private Task CloseActiveOrWindow()
    {
        if (_active != null) CloseTab(_active);
        else Close();
        return Task.CompletedTask;
    }

    /// <summary>macOS のメニューバー。キーは Windows 版の Ctrl を ⌘ にしたもの。</summary>
    private void BuildMacMenu()
    {
        NativeMenuItem Item(string header, Func<Task> action, Key key = Key.None, bool shift = false) => MacIntegration.Item(this, header, action, key, shift);
        Func<Task> Do(Action action) => () => { action(); return Task.CompletedTask; };
        NativeMenu.SetMenu(this, new NativeMenu
        {
            new NativeMenuItem(L("ファイル"))
            {
                Menu = new NativeMenu
                {
                    Item(L("新しいタブ"), Do(NewTab), Key.T),
                    Item(Terms.T(L("リポジトリを開く…")), OpenWithPromptAsync, Key.O),
                    Item(Terms.T(L("リポジトリをクローン…")), CloneAsync),
                    Item(L("タブを閉じる"), CloseActiveOrWindow, Key.W),
                    Item(L("クイック起動"), Do(ToggleQuickLaunch), Key.P),
                    new NativeMenuItemSeparator(),
                    Item(L("設定…"), OpenSettingsAsync, Key.OemComma),
                },
            },
            new NativeMenuItem(L("表示"))
            {
                Menu = new NativeMenu
                {
                    Item(L("ローカル変更"), () => Show(RepoView.NavKind.Changes), Key.D1),
                    Item(Terms.T(L("すべてのコミット")), () => Show(RepoView.NavKind.History), Key.D2),
                    Item(Terms.T(L("プルリクエスト")), () => ShowGitHub(pulls: true), Key.D3),
                    Item("Issue", () => ShowGitHub(pulls: false), Key.D4),
                    Item(L("ファイル"), () => Show(RepoView.NavKind.Files), Key.D5),
                    Item(Terms.T(L("コミットを検索")), Search, Key.F),
                    Item(L("戻る"), () => Go(-1), Key.OemOpenBrackets),
                    Item(L("進む"), () => Go(1), Key.OemCloseBrackets),
                    Item(L("更新"), () => Run(RepoCommand.Refresh), Key.R),
                },
            },
            new NativeMenuItem(Terms.T(L("リポジトリ")))
            {
                Menu = new NativeMenu
                {
                    Item(Terms.T(L("フェッチ")), () => Run(RepoCommand.Fetch), Key.F, shift: true),
                    Item(Terms.T(L("プル")), () => Run(RepoCommand.Pull), Key.L, shift: true),
                    Item(Terms.T(L("プッシュ")), () => Run(RepoCommand.Push), Key.P, shift: true),
                    Item(Terms.T(L("スタッシュ…")), () => Run(RepoCommand.Stash), Key.S, shift: true),
                    Item(Terms.T(L("最新のスタッシュを適用…")), () => Run(RepoCommand.Pop)),
                    Item(Terms.T(L("ブランチを作成")), () => Run(RepoCommand.Branch), Key.B, shift: true),
                    Item(Terms.T(L("マージ")), () => Run(RepoCommand.Merge)),
                },
            },
        });
    }

    /// <summary>ショートカット (Windows 版と同じ)。macOS ではメニューバーのキーが受けるので、Ctrl+Tab だけ。</summary>
    private async void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _tabBar.IsDragging) { e.Handled = true; _tabBar.EndDrag(); return; }
        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))
        {
            e.Handled = true;
            CycleTab(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            return;
        }
        if (_quick.IsVisible && !(e.Key == Key.P && e.KeyModifiers == KeyModifiers.Control)) return;   // キーはクイック起動の入力欄に渡す
        if (e.Key == Key.F1) { e.Handled = true; await ShowShortcutsAsync(); return; }
        // F7 / Shift+F7: 前後のハンク
        if (e.Key == Key.F7 && _active?.View is { } view) { e.Handled = true; view.JumpHunk(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1); return; }
        if (MacIntegration.IsMac) return;
        Func<Task>? run = (e.KeyModifiers, e.Key) switch
        {
            (KeyModifiers.None, Key.F5) or (KeyModifiers.Control, Key.R) => () => Run(RepoCommand.Refresh),
            (KeyModifiers.Control, Key.P) => () => { ToggleQuickLaunch(); return Task.CompletedTask; },
            (KeyModifiers.Control, Key.T) => () => { NewTab(); return Task.CompletedTask; },
            (KeyModifiers.Control, Key.W) => CloseActiveOrWindow,
            (KeyModifiers.Control, Key.O) => OpenWithPromptAsync,
            (KeyModifiers.Control, Key.OemComma) => OpenSettingsAsync,
            (KeyModifiers.Control, Key.D1) => () => Show(RepoView.NavKind.Changes),
            (KeyModifiers.Control, Key.D2) => () => Show(RepoView.NavKind.History),
            (KeyModifiers.Control, Key.D3) => () => ShowGitHub(pulls: true),
            (KeyModifiers.Control, Key.D4) => () => ShowGitHub(pulls: false),
            (KeyModifiers.Control, Key.D5) => () => Show(RepoView.NavKind.Files),
            (KeyModifiers.Control, Key.F) => Search,
            (KeyModifiers.Alt, Key.Left) => () => Go(-1),
            (KeyModifiers.Alt, Key.Right) => () => Go(1),
            (KeyModifiers.Control | KeyModifiers.Shift, Key.F) => () => Run(RepoCommand.Fetch),
            (KeyModifiers.Control | KeyModifiers.Shift, Key.L) => () => Run(RepoCommand.Pull),
            (KeyModifiers.Control | KeyModifiers.Shift, Key.P) => () => Run(RepoCommand.Push),
            (KeyModifiers.Control | KeyModifiers.Shift, Key.S) => () => Run(RepoCommand.Stash),
            (KeyModifiers.Control | KeyModifiers.Shift, Key.B) => () => Run(RepoCommand.Branch),
            _ => null,
        };
        if (run == null) return;
        e.Handled = true;
        await run();
    }

    // ------------------------------------------------------------------ 起動・開く

    private readonly TaskCompletionSource _started = new();

    /// <summary>OS から渡されたフォルダを開く (macOS の Dock など)。起動の途中なら、終わるのを待ってから。</summary>
    public async Task OpenFromOsAsync(string path)
    {
        await _started.Task;
        await OpenRepoAsync(path);
    }

    private async Task OnStartupAsync()
    {
        // gh の確認には時間がかかることがあるので、待たずに始める (撮影では、実際のアカウントを写さない)
        if (Program.ScreenshotPath == null)
        {
            _ = LoadAccountsAsync();
            _ = StartNotificationsAsync();
        }
        await RestoreTabsAsync();
        if (Program.ScreenshotPath == null) _ = StartUpdateChecksAsync();
        foreach (var path in Program.StartupRepos) await OpenRepoAsync(path);
        if (_active?.View is { } v)
        {
            if (Program.StartView == "changes") v.ShowView(RepoView.NavKind.Changes);
            if (Program.SelectIndex is { } si) v.SelectCommit(si);
        }
        if (Program.ScreenshotPath is { } shot) await TakeScreenshotAsync(shot);
        else _ = InitializeBackgroundTabsAsync();
    }

    private static async Task<bool> GitWorksAsync() =>
        (await GitRunner.RunAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), new[] { "--version" })).Ok;

    private static string GitMissingMessage => MacIntegration.IsMac
        ? L("git を使えません。ターミナルで xcode-select --install を実行するか、Homebrew (brew install git) でインストールしてから、もう一度開いてください。")
        : L("git を使えません。git をインストールしてから、もう一度開いてください。");

    /// <summary>リポジトリを開く。開いているタブがあればそこへ移り、なければタブを足す (「新しいタブ」を表示中ならそのタブで開く)。</summary>
    internal async Task OpenRepoAsync(string path)
    {
        var repo = await GitRepo.OpenAsync(path);
        if (repo == null)
        {
            // git がない (macOS では、コマンドラインツールを入れるまで /usr/bin/git が失敗する) のを、リポジトリではないと言わない
            var hasGit = await GitWorksAsync();
            var msg = hasGit ? Terms.T(L($"このフォルダは Git リポジトリではありません:\n{path}")) : GitMissingMessage;
            if (hasGit && Program.ScreenshotPath == null && Directory.Exists(path)) { await OfferInitAsync(path); return; }
            if (Program.ScreenshotPath == null) await Dialog.ShowMessageAsync(this, Terms.T(L("リポジトリを開く")), msg);
            else Console.Error.WriteLine(msg);
            return;
        }
        await RestorePendingTabsAsync();
        var tab = OpenTab(repo);
        await tab.View!.EnsureInitializedAsync();
    }

    // ------------------------------------------------------------------ 設定

    internal async Task OpenSettingsAsync()
    {
        var s = Settings;
        var (language, theme, terms, checkUpdates) = (Loc.English, s.Theme, s.GitTermsEnglish, s.CheckForUpdates);
        var d = new SettingsDialog(s, this, async () =>
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(Settings.Dir));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        });
        if (!await d.ShowAsync(this)) return;
        s.Save();
        _tabBar.QuickButton.IsVisible = s.ShowQuickLaunchBar;
        await d.ApplyAccountsAsync();
        _ = StartNotificationsAsync();
        if (d.RestartForUpdate)
        {
            await CloseForUpdateAsync();   // 言語・テーマも、起動し直したときに反映される
            return;
        }
        if (s.CheckForUpdates != checkUpdates) _ = StartUpdateChecksAsync();
        _ = _folders.ScanAsync();
        if ((s.Language == "en") != language || s.Theme != theme || s.GitTermsEnglish != terms) await RebuildAsync();
        else foreach (var t in _tabs) t.View?.ApplySettings();
    }

    /// <summary>言語・テーマ・Git 用語を変えたとき: 画面を作り直す (タブ・表示中の画面・書きかけのコミットメッセージは引き継ぐ)。</summary>
    private async Task RebuildAsync()
    {
        // 操作の途中で画面を捨てない (結果やコンフリクトを知らせられなくなる)
        while (_tabs.Any(t => t.View?.IsBusy == true)) await Task.Delay(50);
        Program.ApplyAppearance();
        (Application.Current as LinuxApp)?.ApplyTheme();
        var states = _tabs.Where(t => t.View != null).Select(t => (Tab: t, State: t.View!.SaveState())).ToList();
        foreach (var (tab, _) in states) ReplaceView(tab);
        BuildFrame();
        ShowActive();
        foreach (var (tab, state) in states.OrderByDescending(x => x.Tab == _active))
            if (tab.View is { } v) await v.RestoreStateAsync(state);
    }

    // ------------------------------------------------------------------ ウィンドウの位置と大きさ

    private Rect? _normal;   // 最大化する前の位置 (画面の画素) と大きさ

    private void RestoreWindowState()
    {
        if (AppEnv.TestMode) return;
        var s = Settings;
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        if (!double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop))
        {
            // 外したモニターの上には出さない
            var at = new PixelPoint((int)s.WindowLeft, (int)s.WindowTop);
            if (Screens.All.Any(x => x.WorkingArea.Contains(at + new PixelVector(80, 20))))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = at;
            }
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
        void Remember() { if (WindowState == WindowState.Normal && IsVisible) _normal = new Rect(Position.X, Position.Y, ClientSize.Width, ClientSize.Height); }
        PositionChanged += (_, _) => Remember();
        SizeChanged += (_, _) => Remember();
    }

    private void SaveWindowState()
    {
        if (AppEnv.TestMode) return;
        Settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (_normal is { } r) (Settings.WindowLeft, Settings.WindowTop, Settings.WindowWidth, Settings.WindowHeight) = (r.X, r.Y, r.Width, r.Height);
        SaveTabs();
    }

    // ------------------------------------------------------------------ 撮影

    /// <summary>テスト・確認用: 読み込みを待って画面 (--dialog ならそのダイアログ) を PNG に保存して終了する。</summary>
    private async Task TakeScreenshotAsync(string path)
    {
        try
        {
            await Settle();
            bool saved = false;
            if (Program.StartDialog == "settings")
            {
                var d = new SettingsDialog(Settings, this, () => { });
                _ = d.ShowAsync(this);
                await Settle();
                Save(d.Window);
                d.Window.Close();
                saved = true;
            }
            else if (Program.StartDialog is { } dlg && _active?.View is { } v) saved = await v.ShootDialogAsync(dlg, Program.RunDialog, Settle, Save);
            if (!saved) Save(this);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Environment.ExitCode = 1;
        }
        Close();

        static async Task Settle()
        {
            for (int i = 0; i < 6; i++)
            {
                await Task.Delay(150);
                Dispatcher.UIThread.RunJobs();
            }
        }

        void Save(TopLevel w)
        {
            var scale = w.RenderScaling;
            var size = new PixelSize((int)Math.Ceiling(w.ClientSize.Width * scale), (int)Math.Ceiling(w.ClientSize.Height * scale));
            using var bmp = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
            bmp.Render(w);
            bmp.Save(path, PngBitmapEncoderOptions.Default);
            Console.WriteLine(path);
        }
    }
}
