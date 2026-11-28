namespace Edamichi;

/// <summary>
/// 起動のしかた (テストモードなど) のうち、画面に依存しない部分 (Git / GitHub 連携・設定の保存) が参照するもの。
/// 値は起動時にアプリ (Windows 版は App、Linux 版は Program) が設定する。
/// </summary>
public static class AppEnv
{
    /// <summary>テストモード (本物の gh を呼ばない。設定を保存しない)。</summary>
    public static bool TestMode { get; set; }
    /// <summary>UI テスト (テストモードのまま、設定はテスト用の保存先に保存する)。</summary>
    public static bool UiTest { get; set; }
    /// <summary>テスト用: GitHub API の URL を差し替える (ローカルの偽サーバー)。</summary>
    public static string? GitHubApiOverride { get; set; }
    /// <summary>テスト用: GitHub のリポジトリ (owner/name) を指定する。</summary>
    public static string? GitHubRepoOverride { get; set; }
}
