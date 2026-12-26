using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Updates;

namespace Edamichi.Linux.Views;

/// <summary>
/// 設定画面。左でページを選び、右に中身を出す (Windows 版の設定画面と同じ並び)。
/// この版で効くものだけを出す。
/// </summary>
public sealed class SettingsDialog
{
    public Dialog Window { get; } = new(L("設定"), L("保存"), 760);
    private readonly StackPanel _nav = new() { Margin = new Thickness(0, 0, 14, 0), Spacing = 2 };
    private readonly Panel _pages = new();
    private readonly List<(Button Tab, Control Page)> _tabs = new();
    private Action _apply = () => { };
    private readonly List<Func<Task>> _applyAccounts = new();

    private static (int Minutes, string Label)[] AutoFetchOptions => new[]
    {
        (0, L("オフ")), (1, L("1 分ごと")), (5, L("5 分ごと")), (10, L("10 分ごと")), (30, L("30 分ごと")),
    };

    public SettingsDialog(Settings s, MainWindow owner, Action openFolder)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("170,1,*"), Height = 470 };
        grid.Children.Add(_nav);
        var line = new Border { Background = Palette.BorderBrush };
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        Grid.SetColumn(_pages, 2);
        grid.Children.Add(_pages);
        Window.Add(grid);

        // ---- 表示
        Page(L("表示"));
        // 言語の名前は、どちらの言語の画面でもそのまま見せる
        Heading("言語 / Language");
        Radios(new[] { ("日本語", "Japanese"), ("English", "英語") }, Loc.English ? 1 : 0, i => s.Language = i == 1 ? "en" : "ja", translate: false);
        Heading(L("テーマ"));
        Radios(new[] { (L("ダーク"), L("既定のテーマ")), (L("ライト"), L("明るい背景のテーマ")) }, s.Theme == "Light" ? 1 : 0, i => s.Theme = i == 1 ? "Light" : "Dark");
        if (!Loc.English)
        {
            // 英語の画面では Git 用語も英語 (カタカナ表記は日本語の画面だけ)
            Heading(L("Git 用語の表示"));
            Radios(new[] { (L("英語"), "Commit, Push, Branch, Merge …"), (L("日本語"), "コミット, プッシュ, ブランチ, マージ …") },
                s.GitTermsEnglish ? 0 : 1, i => s.GitTermsEnglish = i == 0, translate: false);
        }
        Heading(L("変更ファイルの表示"));
        Radios(new[] { (L("ファイル名の後ろにフォルダ (既定)"), "LoginForm.cs  src/Views"), (L("リポジトリのルートからのパス"), "src/Views/LoginForm.cs"), (L("フォルダのツリー"), L("フォルダごとにまとめ、開いたり閉じたりできます")) },
            s.FilePathMode switch { "full" => 1, "tree" => 2, _ => 0 }, i => s.FilePathMode = i switch { 1 => "full", 2 => "tree", _ => "name" });
        Heading(L("コミット欄の位置"));
        Radios(new[]
        {
            (L("差分の下 (既定)"), L("差分を見ながらメッセージを書けます。ファイル一覧を縦に広く使えます")),
            (L("ファイル一覧の下"), L("ステージしたファイルのすぐ下で書けます。差分を縦に広く使えます")),
        }, s.CommitBoxBelowDiff ? 0 : 1, i => s.CommitBoxBelowDiff = i == 0);

        Heading(L("マージ・リベース・プルの画面"));
        var anim = Window.AddCheckBox(L("結果のプレビューをアニメーションで再生する"), s.IntegrateAnimation);
        _apply += () => s.IntegrateAnimation = anim.IsChecked == true;

        Heading(L("タブバー"));
        var quick = Window.AddCheckBox(L("クイック起動のボタンを表示する"), s.ShowQuickLaunchBar);
        _apply += () => s.ShowQuickLaunchBar = quick.IsChecked == true;

        // ---- リポジトリのフォルダ
        Page(L("リポジトリのフォルダ"));
        RepoFolders(s, owner);

        // ---- フェッチ・プル
        Page(L("フェッチ・プル"));
        Heading(L("自動フェッチの間隔"));
        var options = AutoFetchOptions;
        var interval = Window.Add(new ComboBox
        {
            ItemsSource = options.Select(o => o.Label).ToList(), MinWidth = 180, Margin = new Thickness(0, 0, 0, 6),
            SelectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Minutes == s.AutoFetchMinutes) is var at && at >= 0 ? at : Array.FindIndex(options, o => o.Minutes == 5)),
        });
        _apply += () => s.AutoFetchMinutes = options[Math.Max(0, interval.SelectedIndex)].Minutes;
        Window.AddText(Terms.T(L("チェックアウト中のブランチの追跡先 (例: origin/main) を定期的にフェッチし、")
            + L("プルできるコミット数 (↓) とグラフを最新に保ちます。資格情報の入力画面は出さず、失敗したときはステータスバーに表示します。")), dim: true);
        Heading(L("自動フェッチの対象"));
        Radios(new[]
        {
            (L("開いているすべてのタブ"), L("裏のタブも定期的にフェッチします。タブを切り替えたときには、すでに最新です")),
            (L("表示中のタブだけ (既定)"), L("裏のタブはフェッチしません (通信と負荷を減らす)。タブを表示したとき、間隔を過ぎていればその場でフェッチします")),
        }, s.AutoFetchAllTabs ? 0 : 1, i => s.AutoFetchAllTabs = i == 0);

        // ---- GitHub
        Page("GitHub");
        Heading(L("既定のアカウント"));
        var hosts = owner.Accounts.GroupBy(a => a.Host, StringComparer.OrdinalIgnoreCase).ToList();
        if (hosts.Count == 0) Window.AddText(L("ログインしているアカウントはありません。下の「アカウントの管理」から追加してください。"), dim: true);
        foreach (var g in hosts)
        {
            var account = Window.AddCombo(hosts.Count > 1 ? L($"既定のアカウント ({g.Key})") : L("既定のアカウント"), g.Select(a => a.User).ToList(), s.DefaultAccountFor(g.Key));
            _applyAccounts.Add(() => account.SelectedItem is string user && user != s.DefaultAccountFor(g.Key) ? owner.SetDefaultAccountAsync(g.Key, user) : Task.CompletedTask);
        }
        Window.AddText(Terms.T(L("リポジトリ用のアカウントを決めていないリポジトリと、クローンで使います (PR / Issue、gh でのリポジトリの作成、git の認証)。")
            + L("リポジトリ用のアカウントは、そのリポジトリを開いてタイトルバーのアカウントのアイコンから選びます。")), dim: true);
        var manage = Window.Add(new Button { Content = L("アカウントの管理… (既定の変更・追加・ログアウト)"), Margin = new Thickness(0, 0, 0, 10) });
        manage.Click += async (_, _) => await owner.ManageAccountsAsync(Window);
        Heading(L("通知"));
        var notify = Window.AddCheckBox(L("GitHub の通知を確認する (タイトルバーのベル)"), s.GitHubNotifications,
            L("ログインしているアカウントごとに、自分が作成・コメントした PR / Issue への返信、メンション、レビュー依頼を GitHub の通知から確認し、未読の数をベルに出します。"));
        _apply += () => s.GitHubNotifications = notify.IsChecked == true;

        // ---- 入力
        Page(L("入力"));
        Heading(L("コミットの送信キー"));
        Radios(new[]
        {
            (MacIntegration.IsMac ? L("⌘+Enter で送信 (既定)") : L("Ctrl+Enter で送信 (既定)"), L("Enter は改行。コミットメッセージの概要欄で Enter を押すと説明欄へ移ります")),
            (L("Enter で送信"), L("改行は Shift+Enter。日本語入力の変換確定の Enter では送信しません")),
        }, s.EnterToSend ? 1 : 0, i => s.EnterToSend = i == 1);

        // ---- エディタ
        Page(L("エディタ"));
        Heading(L("差分を開くエディタ"));
        var editors = ExternalEditors.Installed;
        var names = editors.Select(e => e.Name).Prepend(L("使わない")).ToList();
        var editor = Window.Add(new ComboBox { ItemsSource = names, SelectedIndex = editors.ToList().FindIndex(e => e.Id == s.DiffEditor) + 1, MinWidth = 220, Margin = new Thickness(0, 0, 0, 6) });
        _apply += () => s.DiffEditor = editor.SelectedIndex > 0 ? editors[editor.SelectedIndex - 1].Id : null;
        Window.AddText(Terms.T(editors.Count > 0 ? L("差分の右上に、このエディタで左右に並べて開くボタンを出します。") : L("対応しているエディタ (Visual Studio Code など) が見つかりませんでした。")), dim: true);
        Heading(".gitignore");
        var ignore = Window.AddCheckBox(L("ダブルクリックで .gitignore のエディタを開く"), s.OpenGitIgnoreInEditor);
        _apply += () => s.OpenGitIgnoreInEditor = ignore.IsChecked == true;

        Updates(s, owner);

        // ---- その他
        Page(L("その他"));
        Heading(L("設定の保存先"));
        Window.Add(new SelectableTextBlock { Text = Settings.Dir, FontFamily = Palette.MonoFont, FontSize = 12, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var open = new Button { Content = L("フォルダを開く") };
        open.Click += (_, _) => openFolder();
        Window.Add(open);

        Window.SetTarget(null);
        Select(0);
    }

    /// <summary>「更新して再起動」を押した: 保存したあと、Edamichi を閉じる。</summary>
    public bool RestartForUpdate { get; private set; }

    /// <summary>「更新」のページ。「今すぐ確認」の結果はボタンの横に出し、新しい版があればその場で「更新して再起動」できる。</summary>
    private void Updates(Settings s, MainWindow owner)
    {
        // 「更新」の訳はツールバーのボタンと同じ (Refresh) になるので、このページの名前は言語ごとに書く
        Page(Loc.English ? "Updates" : "更新");
        Heading(L("いまの版"));
        Window.AddText($"Edamichi {AppUpdater.CurrentVersion}");
        if (!AppUpdater.IsAvailable)
        {
            Window.AddText(AppUpdater.InstallHint, dim: true);
            return;
        }
        Heading(L("新しい版の確認"));
        var auto = Window.AddCheckBox(L("新しい版を自動で確認する"), s.CheckForUpdates,
            L("起動時と 6 時間ごとに GitHub の Release を確認し、新しい版があればタイトルバーに「更新があります」を出します。更新するのは「更新して再起動」を押したときだけです。"));
        _apply += () => s.CheckForUpdates = auto.IsChecked == true;

        var session = owner.Updates;
        var now = new Button { Content = L("今すぐ確認"), Margin = new Thickness(0, 0, 12, 0) };
        var install = new Button { Content = L("更新して再起動"), Classes = { "accent" }, Margin = new Thickness(0, 6, 0, 0), IsVisible = false };
        ToolTip.SetTip(install, L("設定を保存して Edamichi を閉じ、新しい版に入れ替えて起動し直します。開いているタブは起動し直したあとに開き直します。"));
        var result = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(now, Dock.Left);
        Window.Add(new DockPanel { Margin = new Thickness(0, 6, 0, 0), Children = { now, result } });
        Window.Add(install);
        var notes = Palette.LinkButton(L("変更内容を見る (GitHub の Release)"), () => { if (session.Update is { } u) _ = MainWindow.OpenUrlAsync(Window, u.ReleasePage); });
        (notes.HorizontalAlignment, notes.Margin, notes.IsVisible) = (HorizontalAlignment.Left, new Thickness(-6, 6, 0, 0), false);
        Window.Add(notes);

        void Show(string text, IBrush color, bool canInstall = false)
        {
            (result.Text, result.Foreground, install.IsVisible, notes.IsVisible) = (text, color, canInstall, session.Update != null);
        }
        void ShowState()
        {
            now.IsEnabled = session.Progress < 0;
            if (session.Update is not { } u) return;
            if (session.Progress >= 100) Show(L("ダウンロードしました。再起動しています…"), Palette.TextDim);
            else if (session.Progress >= 0) Show(L($"Edamichi {u.Version} をダウンロード中… {session.Progress}%"), Palette.TextDim);
            else if (session.Error is { } error) Show(error, Palette.StDeleted, canInstall: true);
            else Show(L($"Edamichi {u.Version} があります"), Palette.Text, canInstall: true);
        }
        ShowState();   // タブバーで見つかっていれば、開いたときから出しておく
        session.Changed += ShowState;
        Window.Closed += (_, _) => session.Changed -= ShowState;
        now.Click += async (_, _) =>
        {
            now.IsEnabled = false;
            Show(L("確認しています…"), Palette.TextDim);
            session.Error = null;
            var (found, error) = await session.CheckAsync(manual: true);
            if (error != null) Show(L("確認できませんでした: ") + error, Palette.StDeleted);
            else if (found == null) Show(L("✓ 最新の版です"), Palette.TextDim);
            now.IsEnabled = session.Progress < 0;
        };
        install.Click += async (_, _) =>
        {
            void Stop(object? sender, EventArgs e) => session.CancelDownload();   // 途中で設定を閉じたら、やめる
            Window.Closed += Stop;
            bool ready = await session.DownloadAndScheduleAsync(owner.ReadyToCloseAsync);
            Window.Closed -= Stop;
            if (!ready || !Window.IsVisible) return;
            RestartForUpdate = true;
            Window.Accept();
        };
    }

    /// <summary>登録したフォルダの一覧: 追加・外す・順番の変更 (クローンの保存先は、上から最初に見つかったフォルダ)。</summary>
    private void RepoFolders(Settings s, MainWindow owner)
    {
        Window.AddText(Terms.T(L("Git リポジトリをまとめて置いているフォルダです。新しいタブとクイック起動で、この中のリポジトリを一覧から開けます。")
            + L($"フォルダの中は {Git.RepoScanner.DefaultDepth} 階層まで探します。")), dim: true);
        Window.AddText(Terms.T(L("クローン時は、上から最初に見つかったフォルダが保存先の初期値になります。")), dim: true);
        var folders = s.RepoFolders.ToList();
        var list = Window.Add(new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 10) });
        void Refresh()
        {
            list.Children.Clear();
            if (folders.Count == 0) list.Children.Add(new TextBlock { Text = L("まだありません"), Foreground = Palette.TextDim });
            for (int i = 0; i < folders.Count; i++)
            {
                var (index, folder) = (i, folders[i]);
                void Move(int to) { folders.RemoveAt(index); folders.Insert(to, folder); Refresh(); }
                var up = Palette.SmallButton("↑", () => Move(index - 1), L("上へ"));
                var down = Palette.SmallButton("↓", () => Move(index + 1), L("下へ"));
                up.IsEnabled = i > 0;
                down.IsEnabled = i < folders.Count - 1;
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { up, down, Palette.SmallButton(L("外す"), () => { folders.RemoveAt(index); Refresh(); }, L("一覧から外します (フォルダは消えません)")) } };
                DockPanel.SetDock(buttons, Dock.Right);
                var name = Palette.Label(folder, 12);
                name.FontFamily = Palette.MonoFont;
                list.Children.Add(new Border { Background = Palette.Bg2, CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 5, 4, 5), Child = new DockPanel { Children = { buttons, name } } });
            }
        }
        Refresh();
        Window.Add(Palette.SmallButton(L("フォルダを追加… (複数選べます)"), async () =>
        {
            MainWindow.AddFolders(folders, await owner.PickFoldersAsync(L("Git リポジトリが入っているフォルダを選択 (複数選べます)"), multiple: true, ""));
            Refresh();
        }));
        _apply += () => s.RepoFolders = folders;
    }

    /// <summary>「保存」なら、選んだ内容を設定に書き込んで true。</summary>
    public async Task<bool> ShowAsync(Window owner)
    {
        if (!await Window.ShowAsync(owner)) return false;
        _apply();
        return true;
    }

    /// <summary>既定のアカウントの変更を反映する (保存したあとに呼ぶ)。</summary>
    public async Task ApplyAccountsAsync()
    {
        foreach (var apply in _applyAccounts) await apply();
    }

    private void Page(string title)
    {
        title = Terms.T(title);
        var content = new StackPanel { Margin = new Thickness(20, 0, 14, 8) };
        content.Children.Add(Palette.Label(title, 16, Palette.Text, FontWeight.SemiBold));
        content.Children.Add(new Border { Height = 12 });
        var page = new ScrollViewer { Content = content };
        _pages.Children.Add(page);
        int index = _tabs.Count;
        var tab = new Button
        {
            Content = new TextBlock { Text = title }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 7), BorderThickness = new Thickness(0),
        };
        tab.Click += (_, _) => Select(index);
        _nav.Children.Add(tab);
        _tabs.Add((tab, page));
        Window.SetTarget(content);
    }

    internal void Select(int index)
    {
        for (int i = 0; i < _tabs.Count; i++)
        {
            _tabs[i].Page.IsVisible = i == index;
            _tabs[i].Tab.Background = i == index ? Palette.Select : Brushes.Transparent;
        }
    }

    private void Heading(string text) =>
        Window.Add(new TextBlock { Text = Terms.T(text), FontWeight = FontWeight.SemiBold, Foreground = Palette.Text, Margin = new Thickness(0, 6, 0, 6) });

    private void Radios(IReadOnlyList<(string, string)> options, int selected, Action<int> apply, bool translate = true)
    {
        var get = Window.AddRadios(options, selected, translate: translate);
        _apply += () => apply(get());
    }
}
