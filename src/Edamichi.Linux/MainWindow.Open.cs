using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Edamichi.Git;
using Edamichi.Linux.Views;
using Edamichi.Views;

namespace Edamichi.Linux;

/// <summary>「新しいタブ」の画面、リポジトリを開く・クローン・初期化、クイック起動。</summary>
public sealed partial class MainWindow
{
    private RepoFoldersPanel _folders = null!;
    private QuickLaunchPanel _quick = null!;
    internal RepoFoldersPanel FoldersForTest => _folders;
    internal QuickLaunchPanel QuickForTest => _quick;

    // ---- 「新しいタブ」の画面

    private readonly StackPanel _recent = new();

    private void BuildStartPage()
    {
        _folders = new RepoFoldersPanel(Settings);
        _folders.OpenRequested += OpenRepoAsync;
        _folders.AddRequested += AddRepoFoldersAsync;
        _folders.RevealRequested += RevealAsync;
        Button Big(string text, Func<Task> run, bool accent = false)
        {
            var b = new Button { Content = Terms.T(text), Padding = new Thickness(18, 6), Margin = new Thickness(0, 0, 8, 0) };
            if (accent) b.Classes.Add("accent");
            b.Click += async (_, _) => await run();
            return b;
        }
        (_recent.Parent as ContentControl)?.ClearValue(ContentControl.ContentProperty);
        var left = new DockPanel
        {
            Children =
            {
                new TextBlock { Text = "Edamichi", FontSize = 22, Foreground = Palette.Text, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = L("フォルダをウィンドウにドラッグ＆ドロップしても開けます"), Foreground = Palette.TextDim, Margin = new Thickness(0, 6, 0, 14), TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Children = { Big(L("リポジトリを開く"), OpenWithPromptAsync, accent: true), Big(L("クローン…"), CloneAsync) } },
                new TextBlock { Text = Terms.T(L("最近使ったリポジトリ")), Foreground = Palette.Text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 22, 0, 6) },
                new ScrollViewer { Content = _recent },
            },
        };
        foreach (var c in left.Children.Take(4)) DockPanel.SetDock(c, Dock.Top);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,40,*"), Margin = new Thickness(40, 36), MaxWidth = 1100, Children = { left, _folders } };
        Grid.SetColumn(_folders, 2);
        _startPage.Background = Palette.Bg0;
        _startPage.Child = grid;
    }

    /// <summary>「新しいタブ」を表示したとき。</summary>
    private void RefreshStartPage()
    {
        _recent.Children.Clear();
        foreach (var path in Settings.RecentRepos.Where(Directory.Exists).Take(12))
        {
            var row = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Padding = new Thickness(8, 5),
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = FolderName(path), Foreground = Palette.Text },
                        new TextBlock { Text = path, Foreground = Palette.TextDim, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
            };
            row.Click += async (_, _) => await OpenRepoAsync(path);
            _recent.Children.Add(row);
        }
        _folders.Shown();
    }

    private static string FolderName(string path) => Path.GetFileName(path.TrimEnd('/', '\\'));

    internal async Task RevealAsync(string path)
    {
        if (Directory.Exists(path)) await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(path));
    }

    /// <summary>フォルダを選んでもらう (選択画面を出せない環境では、パスを入力してもらう)。</summary>
    internal async Task<List<string>> PickFoldersAsync(string title, bool multiple, string initial)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Terms.T(title), AllowMultiple = multiple });
            return folders.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        }
        catch
        {
            // ポータルや GTK がない
            var d = new Dialog(Terms.T(title), "OK");
            var box = d.AddTextBox(L("フォルダを入力してください。"), initial);
            return await d.ShowAsync(this) && !string.IsNullOrWhiteSpace(box.Text) ? new() { box.Text.Trim() } : new();
        }
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private async Task AddRepoFoldersAsync()
    {
        var picked = await PickFoldersAsync(L("Git リポジトリが入っているフォルダを選択 (複数選べます)"), multiple: true, Home);
        if (picked.Count == 0) return;
        AddFolders(Settings.RepoFolders, picked);
        Settings.Save();
        await _folders.ScanAsync();
    }

    internal static void AddFolders(List<string> folders, IEnumerable<string> add)
    {
        foreach (var f in add.Select(f => f.Length > 1 ? f.TrimEnd('/', '\\') : f))
            if (!folders.Any(x => string.Equals(x, f, PathComparison))) folders.Add(f);
    }

    internal async Task OpenWithPromptAsync()
    {
        var picked = await PickFoldersAsync(L("リポジトリを開く"), multiple: false, _active?.View?.Repo.Root ?? Home);
        if (picked.Count > 0) await OpenRepoAsync(picked[0]);
    }

    // ---- クローン

    internal async Task CloneAsync()
    {
        var baseDir = Settings.RepoFolders.FirstOrDefault(Directory.Exists) ?? (Directory.Exists(Settings.CloneDirectory) ? Settings.CloneDirectory! : Home);
        var d = new Dialog(Terms.T(L("リポジトリをクローン")), Terms.T(L("クローン")));
        var url = d.AddTextBox(Terms.T(L("リポジトリの URL")), "", "https://github.com/user/repo.git", s => string.IsNullOrWhiteSpace(s) ? L("URL を入力してください。") : null);
        var parent = d.AddTextBox(L("保存先の親フォルダ"), baseDir, null, s => string.IsNullOrWhiteSpace(s) ? L("保存先を入力してください。") : null);
        d.Add(Palette.SmallButton(L("参照…"), async () => { if (await PickFoldersAsync(L("保存先の親フォルダ"), false, parent.Text ?? baseDir) is [var p, ..]) parent.Text = p; }));
        d.Add(new Border { Height = 10 });
        TextBox name = null!;
        name = d.AddTextBox(L("フォルダ名"), "", L("URL から自動で決まります"), s =>
        {
            if (string.IsNullOrWhiteSpace(s)) return L("フォルダ名を入力してください。");
            var dest = Path.Combine(parent.Text!.Trim(), s.Trim());
            return Directory.Exists(dest) && Directory.EnumerateFileSystemEntries(dest).Any() || File.Exists(dest) ? L($"保存先のフォルダが空ではありません:\n{dest}") : null;
        });
        url.TextChanged += (_, _) => name.Text = RepoInit.FolderNameOf(url.Text ?? "");
        if (!await d.ShowAsync(this)) return;
        var (from, to) = (url.Text!.Trim(), Path.Combine(parent.Text!.Trim(), name.Text!.Trim()));
        Settings.CloneDirectory = parent.Text.Trim();
        Settings.Save();
        var old = Title;
        Title = Terms.T(L($"クローン中… {GitRepo.MaskUrl(from)}"));
        var r = await GitRepo.CloneAsync(from, to, GitRunner.CredentialArgs(Settings.DefaultAccounts));
        Title = old;
        if (!r.Ok) { await Dialog.ShowMessageAsync(this, Terms.T(L("クローンに失敗しました")), r.Stderr.Trim()); return; }
        await OpenRepoAsync(to);
    }

    // ---- 初期化 (リポジトリではないフォルダを開いたとき)

    private async Task OfferInitAsync(string path)
    {
        path = Path.GetFullPath(path);
        var suggestions = await Task.Run(() => GitignoreTemplates.Detect(path));
        bool hasIgnore = File.Exists(Path.Combine(path, ".gitignore"));
        var branchName = (await GitRunner.RunAsync(path, new[] { "config", "--get", "init.defaultBranch" })).Stdout.Trim();
        var d = new Dialog(Terms.T(L("Git リポジトリとして初期化")), L("初期化"), 620);
        d.AddText(Terms.T(L($"このフォルダは Git リポジトリではありません:\n{path}")));
        d.AddText(Terms.T(L("Git リポジトリとして初期化 (git init) すると、Edamichi で変更の記録 (コミット) を始められます。フォルダの中のファイルは変更しません。")), dim: true);
        var branch = d.AddTextBox(Terms.T(L("最初のブランチ名")), branchName.Length > 0 ? branchName : "main", null, RefName.Validate);
        d.AddText(L(".gitignore (Git で管理しないファイル)")).FontWeight = FontWeight.SemiBold;
        if (hasIgnore) d.AddText(L("このフォルダにはすでに .gitignore があります。テンプレートを選ぶと、今の内容の後ろに追加します。"), dim: true);
        var checks = suggestions.Select(s => (Box: d.AddCheckBox($"{s.Name}   —   {s.Reason}", s.Checked && !hasIgnore), s.Path)).ToList();
        var commit = d.AddCheckBox(L("初期化したら .gitignore だけを最初のコミットにする (ほかのファイルはローカル変更で確認してからコミット)"), false);
        if (!await d.ShowAsync(this)) return;

        var templates = checks.Where(c => c.Box.IsChecked == true).Select(c => c.Path).ToList();
        string? ignore = null;
        if (templates.Count > 0)
        {
            try { ignore = GitignoreTemplates.Compose(templates.Zip(await Task.WhenAll(templates.Select(GitignoreTemplates.FetchAsync)))); }
            catch (InvalidOperationException ex)
            {
                if (!await Dialog.ConfirmAsync(this, L("Git リポジトリとして初期化"), ex.Message + L("\n\n.gitignore を作らずに初期化しますか？"), L("初期化する"))) return;
            }
        }
        var (ok, error) = await RepoInit.RunAsync(path, branch.Text!.Trim(), ignore, commit.IsChecked == true);
        if (!ok) { await Dialog.ShowMessageAsync(this, Terms.T(L("Git リポジトリとして初期化")), L("初期化できませんでした: ") + error); return; }
        if (error != null)
            await Dialog.ShowMessageAsync(this, Terms.T(L("最初のコミット")), Terms.T(L("初期化はできましたが、.gitignore をコミットできませんでした (名前とメールアドレスの設定 user.name / user.email が必要な場合があります)。")) + "\n\n" + error);
        await OpenRepoAsync(path);
        if (_active?.View is { } v && v.Repo.Root == path) v.ShowView(RepoView.NavKind.Changes);
    }

    // ---- クイック起動

    internal void ToggleQuickLaunch()
    {
        if (_quick.IsVisible) { _quick.Close(); return; }
        _quick.Open(QuickItems());
    }

    internal static QuickItem Command(string title, string keywords, string icon, Func<Task> run, string key = "") => new()
    {
        Group = L("コマンド"), Title = Terms.T(title), Keywords = title + " " + keywords, Glyph = icon, Shortcut = Shortcut(key), IsCommand = true, Run = run,
    };

    /// <summary>"Ctrl+Shift+F" → macOS では "⇧⌘F"。</summary>
    internal static string Shortcut(string key) => !MacIntegration.IsMac || !key.StartsWith("Ctrl+", StringComparison.Ordinal) ? key
        : key.StartsWith("Ctrl+Shift+", StringComparison.Ordinal) ? "⇧⌘" + key["Ctrl+Shift+".Length..] : "⌘" + key["Ctrl+".Length..];

    private List<QuickItem> QuickItems()
    {
        static Func<Task> Do(Action a) => () => { a(); return Task.CompletedTask; };
        var items = new List<QuickItem>();
        if (_active?.View is { } view) items.AddRange(view.QuickItems());
        items.Add(Command(L("新しいタブ"), "new tab", "plus", Do(NewTab), "Ctrl+T"));
        items.Add(Command(L("リポジトリを開く…"), "open repository folder", "open", OpenWithPromptAsync, "Ctrl+O"));
        items.Add(Command(L("リポジトリをクローン…"), "clone", "fetch", CloneAsync));
        items.Add(Command(L("GitHub のアカウント: 既定の変更・追加・ログアウト…"), "github account gh auth login switch user", "person", () => ManageAccountsAsync(this)));
        items.Add(Command(L("通知 (GitHub)"), "notifications bell github", "bell", ShowNotificationsAsync));
        items.Add(Command(L("設定…"), "settings theme dark light terms enter submit language", "settings", OpenSettingsAsync, "Ctrl+,"));
        items.Add(Command(L("キーボードショートカット一覧"), "keyboard shortcuts help keys", "", ShowShortcutsAsync, "F1"));
        if (_active != null) items.Add(Command(L("タブを閉じる"), "close tab", "close", Do(() => { if (_active != null) CloseTab(_active); }), "Ctrl+W"));
        QuickItem Repo(string group, string title, string path, Func<Task> run) => new() { Group = group, Title = title, Desc = path, Glyph = "open", Run = run };
        foreach (var t in _tabs.Where(t => t != _active && t.View != null)) items.Add(Repo(L("タブ"), t.Name, t.Path, Do(() => Activate(t))));
        var recent = Settings.RecentRepos.Where(p => Directory.Exists(p) && FindTab(p) == null).ToList();
        items.AddRange(recent.Select(p => Repo(L("最近使ったリポジトリ"), FolderName(p), p, () => OpenRepoAsync(p))));
        items.AddRange(_folders.Repos().Where(p => FindTab(p) == null && !recent.Contains(p)).Select(p => Repo(L("フォルダのリポジトリ"), FolderName(p), p, () => OpenRepoAsync(p))));
        return items;
    }

    internal async Task ShowShortcutsAsync()
    {
        var d = new Dialog(L("キーボードショートカット"), L("閉じる"), 520);
        d.CancelButton.IsVisible = false;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("190,*") };
        foreach (var (key, what) in ShortcutList())
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var k = new TextBlock { Text = key, FontFamily = Palette.MonoFont, FontSize = 12, Foreground = Palette.Text, Margin = new Thickness(0, 4) };
            var w = new TextBlock { Text = Terms.T(what), Foreground = Palette.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4) };
            Grid.SetRow(k, grid.RowDefinitions.Count - 1);
            Grid.SetRow(w, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(w, 1);
            grid.Children.Add(k);
            grid.Children.Add(w);
        }
        d.Add(new ScrollViewer { MaxHeight = 520, Content = grid });
        await d.ShowAsync(this);
    }

    private static List<(string Key, string What)> ShortcutList() => new()
    {
        (Shortcut("Ctrl+P"), L("クイック起動")),
        (Shortcut("Ctrl+T") + " / " + Shortcut("Ctrl+W"), L("新しいタブ / タブを閉じる")),
        ("Ctrl+Tab / Ctrl+Shift+Tab", L("次 / 前のタブ")),
        (Shortcut("Ctrl+O"), L("リポジトリを開く")),
        (Shortcut("Ctrl+1") + " / " + Shortcut("Ctrl+2"), L("ローカル変更 / すべてのコミット")),
        (Shortcut("Ctrl+3") + " / " + Shortcut("Ctrl+4") + " / " + Shortcut("Ctrl+5"), L("プルリクエスト / Issue / ファイル")),
        (MacIntegration.IsMac ? "⌘[ / ⌘]" : "Alt+← / Alt+→", L("戻る / 進む (見た場所の履歴)")),
        (Shortcut("Ctrl+F"), L("コミットを検索")),
        ("J / K", L("コミットの一覧で下 / 上へ")),
        ("F7 / Shift+F7", L("差分の次 / 前のハンク")),
        (Shortcut("Ctrl+Shift+F") + " / " + Shortcut("Ctrl+Shift+L") + " / " + Shortcut("Ctrl+Shift+P"), L("フェッチ / プル / プッシュ")),
        (Shortcut("Ctrl+Shift+S") + " / " + Shortcut("Ctrl+Shift+B"), L("スタッシュ / ブランチ作成")),
        ("Enter / Space", L("ファイル一覧でステージ・ステージ解除")),
        ("Delete", L("未ステージのファイルの変更を破棄")),
        (Shortcut("Ctrl+C"), L("差分で選択した行をコピー")),
        (MacIntegration.IsMac ? "⌘R" : "F5 / Ctrl+R", L("更新")),
        (Shortcut("Ctrl+,"), L("設定")),
        ("F1", L("この一覧")),
    };
}
