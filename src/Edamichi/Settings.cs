using System.Text.Json;

namespace Edamichi;

/// <summary>履歴画面のレイアウト。A = 上下分割 (既定) / B = 3カラム (ワイドモニタ向け)。</summary>
public enum HistoryLayout { Stacked, Columns }

public sealed class Settings
{
    public static string Dir { get; } = PrepareDir();

    /// <summary>
    /// 設定フォルダ (Windows は %APPDATA%\Edamichi、Mac は ~/Library/Application Support/Edamichi、Linux は ~/.config/Edamichi)。旧名 (Sprig) の設定フォルダがあり、新しいフォルダがまだないときは中身をコピーして引き継ぐ。
    /// </summary>
    private static string PrepareDir()
    {
        // テスト用: 設定の保存先を切り替える (UI テストで本物の設定を使わない)
        if (Environment.GetEnvironmentVariable("EDAMICHI_SETTINGS_DIR") is { Length: > 0 } custom)
        {
            try { Directory.CreateDirectory(custom); } catch { }
            return custom;
        }
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var dir = Path.Combine(appData, "Edamichi");
        var legacy = Path.Combine(appData, "Sprig");
        try
        {
            if (!Directory.Exists(dir) && Directory.Exists(legacy))
            {
                Directory.CreateDirectory(dir);
                foreach (var f in Directory.GetFiles(legacy))
                    File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
            }
        }
        catch { }
        return dir;
    }

    private static string FilePath => Path.Combine(Dir, "settings.json");

    public List<string> OpenRepos { get; set; } = new();
    /// <summary>タブの並び順。空文字は新しいタブ。旧設定では OpenRepos を使う。</summary>
    public List<string>? OpenTabs { get; set; }
    /// <summary>タブのグループ (名前・色・折りたたみ・入っているリポジトリ)。</summary>
    public List<TabGroupSetting> TabGroups { get; set; } = new();
    public List<TabGroupSetting> ClosedTabGroups { get; set; } = new();
    /// <summary>ピン留めしたタブの数 (OpenTabs の先頭からこの数がピン留め)。</summary>
    public int PinnedTabs { get; set; }
    /// <summary>名前を付けたタブ (リポジトリのフォルダ → 表示名)。</summary>
    public Dictionary<string, string> TabNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>ピン留めしたブランチ (キー: リポジトリのフォルダ (小文字)、値: "main" / "remote:origin/main")。</summary>
    public Dictionary<string, List<string>> PinnedBranches { get; set; } = new();
    public List<string> RecentRepos { get; set; } = new();
    /// <summary>リポジトリのフォルダ: この中の Git リポジトリを「新しいタブ」とクイック起動の一覧に出す。</summary>
    public List<string> RepoFolders { get; set; } = new();
    /// <summary>リポジトリのフォルダの中で前回見つけたリポジトリ (キー: フォルダ)。すぐ一覧を出すためのもので、開くたびに探し直す。</summary>
    public Dictionary<string, List<string>> RepoFolderCache { get; set; } = new();
    /// <summary>タイトルバーにクイック起動の入力欄を表示する (非表示でも Ctrl+P で開ける)。</summary>
    public bool ShowQuickLaunchBar { get; set; } = true;
    public int ActiveIndex { get; set; }
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public double WindowWidth { get; set; } = 1360;
    public double WindowHeight { get; set; } = 860;
    public bool WindowMaximized { get; set; }
    public bool PullRebase { get; set; }
    public Git.PullFastForward PullFastForward { get; set; } = Git.PullFastForward.Allow;
    /// <summary>画面の言語 "ja" / "en"。null は未設定 (初回起動時に OS の表示言語から決める: 日本語以外は英語)。</summary>
    public string? Language { get; set; }
    /// <summary>差分を表示する外部のエディタ (ExternalEditors の Id。null = 使わない)。</summary>
    public string? DiffEditor { get; set; }
    /// <summary>.gitignore をダブルクリックしたとき、Edamichi の .gitignore のエディタで開く (false ならほかのファイルと同じ)。</summary>
    public bool OpenGitIgnoreInEditor { get; set; } = true;
    /// <summary>ローカル変更のコミット欄を差分の下に置く (false = ファイル一覧の下)。</summary>
    public bool CommitBoxBelowDiff { get; set; } = true;
    /// <summary>"Dark" / "Light"</summary>
    public string Theme { get; set; } = "Dark";
    /// <summary>Git 用語を英語で表示する (false = カタカナ)。</summary>
    public bool GitTermsEnglish { get; set; } = true;
    /// <summary>差分を左右に並べて表示する (false = 統合表示)。</summary>
    public bool DiffSideBySide { get; set; }
    /// <summary>サイドバーをアイコンだけの細い列に折りたたむ。</summary>
    public bool SidebarCollapsed { get; set; }
    public double SidebarWidth { get; set; } = 240;
    /// <summary>コミット詳細の日時を相対表示 (n 日前) にする。</summary>
    public bool DetailRelativeDate { get; set; }
    /// <summary>現在のブランチの追跡先を自動フェッチする間隔 (分)。0 = オフ。</summary>
    public int AutoFetchMinutes { get; set; } = 5;
    /// <summary>自動フェッチの対象: true = 開いているすべてのタブ (既定) / false = 表示中のタブだけ (裏のタブは表示したときに追いつく)。</summary>
    public bool AutoFetchAllTabs { get; set; }

    public HistoryLayout Layout { get; set; } = HistoryLayout.Stacked;
    // 上下分割: 下段 (詳細) の高さ / 詳細左列 (情報+ファイル) の幅
    public double StackedDetailHeight { get; set; } = 320;
    public double StackedInfoWidth { get; set; } = 380;
    // 3カラム: 右列 (詳細) の幅 / 右列上段 (情報+ファイル) の高さ
    public double ColumnsDetailWidth { get; set; } = 560;
    public double ColumnsInfoHeight { get; set; } = 300;
    public string? CloneDirectory { get; set; }
    /// <summary>プルリクエスト / Issue 一覧の並び順 (created / updated / number と -desc / -asc)。古い設定 (種類ごとの設定がないときの並び順)。</summary>
    public string GitHubSort { get; set; } = "updated-desc";
    /// <summary>プルリクエストの一覧の絞り込み (状態・自分の作業・並び順)。Issue とは別に覚える。</summary>
    public GhListFilter? GitHubPullsFilter { get; set; }
    /// <summary>Issue の一覧の絞り込み (状態・自分の作業・並び順)。プルリクエストとは別に覚える。</summary>
    public GhListFilter? GitHubIssuesFilter { get; set; }
    /// <summary>コメントの送信・コミットを Enter で行う (false = Ctrl+Enter。既定)。</summary>
    public bool EnterToSend { get; set; }
    /// <summary>ファイル一覧の表示: "name" = ファイル名の後ろにフォルダ (既定) / "full" = リポジトリのルートからのパス。</summary>
    public string FilePathMode { get; set; } = "name";
    /// <summary>リポジトリごとにメインで使う GitHub のアカウント (キー: リポジトリのフォルダ (小文字)、値: "ホスト/ユーザー")。ないリポジトリは gh の使用中のアカウント。</summary>
    public Dictionary<string, string> RepoAccounts { get; set; } = new();
    /// <summary>Edamichi で使う既定の GitHub のアカウント (キー: ホスト、値: ユーザー)。リポジトリごとの設定がないときに使う。ないホストは gh の使用中のアカウント。</summary>
    public Dictionary<string, string> DefaultAccounts { get; set; } = new();
    /// <summary>GitHub のアカウントごとの、コミットに使う名前とメール (キー: "ホスト/ユーザー" (小文字))。</summary>
    public Dictionary<string, Git.CommitIdentity> AccountIdentities { get; set; } = new();
    /// <summary>GitHub の通知 (自分が作成・コメントした PR / Issue への返信、メンション、レビュー依頼) を確認して、タイトルバーのベルに出す。</summary>
    public bool GitHubNotifications { get; set; } = true;
    /// <summary>PR のマージの方法 (前回選んだもの): merge / squash / rebase。</summary>
    public string GitHubMergeMethod { get; set; } = "merge";
    /// <summary>PR のマージ後にリモートの head ブランチを削除する (前回の選択)。</summary>
    public bool GitHubDeleteBranchAfterMerge { get; set; } = true;
    /// <summary>PR のマージ後に手元の head ブランチも削除する (前回の選択)。</summary>
    public bool GitHubDeleteLocalBranchAfterMerge { get; set; } = true;
    /// <summary>PR のマージ後に取り込み先をチェックアウトして最新にする (前回の選択)。</summary>
    public bool GitHubCheckoutBaseAfterMerge { get; set; } = true;
    /// <summary>「必要なツール」のガイドで「次回から表示しない」にした、足りないツールの組み合わせ (例: "gh,webview2")。</summary>
    public string? DismissedToolGuide { get; set; }
    /// <summary>マージ / リベースのダイアログで、結果のプレビューをアニメーションで再生する (オフなら結果だけ)。</summary>
    public bool IntegrateAnimation { get; set; } = true;
    /// <summary>起動時と数時間ごとに、新しい版がないかを確かめる (見つかってもタイトルバーに知らせるだけ。更新はユーザーが押したときだけ)。</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>「この版はスキップ」にした版 (この版の通知は出さない。もっと新しい版が出たら知らせる)。</summary>
    public string? SkippedUpdateVersion { get; set; }

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), JsonOptions) ?? new Settings();
        }
        catch { }
        return new Settings();
    }

    /// <summary>
    /// 保存の形式。ウィンドウの位置の初期値 (NaN = まだ決まっていない) も書けるようにする
    /// (書けないと、初回の起動でウィンドウを閉じるまでの保存がすべて失敗する)。
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public void Save()
    {
        if (AppEnv.TestMode && !AppEnv.UiTest) return;   // UI テストでは、テスト用の保存先 (EDAMICHI_SETTINGS_DIR) に保存して確かめる
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch { }
    }

    /// <summary>ホストの Edamichi の既定のアカウント (なければ null = gh の使用中)。</summary>
    public string? DefaultAccountFor(string host) =>
        DefaultAccounts.FirstOrDefault(kv => string.Equals(kv.Key, host, StringComparison.OrdinalIgnoreCase)).Value;

    public void SetDefaultAccount(string host, string? user)
    {
        foreach (var k in DefaultAccounts.Keys.Where(k => string.Equals(k, host, StringComparison.OrdinalIgnoreCase)).ToList())
            DefaultAccounts.Remove(k);
        if (user != null) DefaultAccounts[host.ToLowerInvariant()] = user;
    }

    /// <summary>
    /// ホストごとの既定のアカウントを必ず 1 つに決める: 未設定、またはログインしていないアカウントが既定のときは、
    /// gh で使用中のアカウント (なければ最初のアカウント) にする。変えたら true。
    /// </summary>
    public bool NormalizeDefaultAccounts(IEnumerable<Git.GhAccount> accounts)
    {
        bool changed = false;
        foreach (var g in accounts.GroupBy(a => a.Host, StringComparer.OrdinalIgnoreCase))
        {
            var def = DefaultAccountFor(g.Key);
            if (def != null && g.Any(a => a.User == def)) continue;
            SetDefaultAccount(g.Key, (g.FirstOrDefault(a => a.Active) ?? g.First()).User);
            changed = true;
        }
        return changed;
    }

    private static string IdentityKey(string host, string user) => $"{host}/{user}".ToLowerInvariant();

    public Git.CommitIdentity? IdentityFor(string host, string user) =>
        AccountIdentities.TryGetValue(IdentityKey(host, user), out var id) ? id : null;

    public void SetIdentity(string host, string user, Git.CommitIdentity? id)
    {
        if (id == null) AccountIdentities.Remove(IdentityKey(host, user));
        else AccountIdentities[IdentityKey(host, user)] = id;
    }

    public void AddRecent(string path)
    {
        RecentRepos.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentRepos.Insert(0, path);
        if (RecentRepos.Count > 20) RecentRepos.RemoveRange(20, RecentRepos.Count - 20);
    }
}

/// <summary>設定に保存するタブのグループ。</summary>
public sealed class TabGroupSetting
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "blue";
    public bool Collapsed { get; set; }
    /// <summary>ピン留めしたグループ (閉じたグループを開き直すときに戻す)。</summary>
    public bool Pinned { get; set; }
    public int? StartIndex { get; set; }
    public List<string> Paths { get; set; } = new();
}

/// <summary>プルリクエスト / Issue の一覧の絞り込み (画面の上のセレクター)。</summary>
public sealed class GhListFilter
{
    /// <summary>open / closed / all。</summary>
    public string State { get; set; } = "open";
    /// <summary>"" (すべて) / author:@me / review-requested:@me / assignee:@me。</summary>
    public string Mine { get; set; } = "";
    /// <summary>並び順 (GhSort の Id)。</summary>
    public string Sort { get; set; } = "updated-desc";
}
