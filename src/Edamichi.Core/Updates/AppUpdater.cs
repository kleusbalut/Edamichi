using Velopack;
using Velopack.Sources;

namespace Edamichi.Updates;

/// <summary>新しい版の情報 (確認の結果)。</summary>
public sealed class AvailableUpdate
{
    public AvailableUpdate(string version, long size, object? handle = null)
    {
        Version = version;
        Size = size;
        Handle = handle;
    }

    /// <summary>新しい版 (例: 0.5.0)。</summary>
    public string Version { get; }
    /// <summary>ダウンロードする大きさ (バイト。差分があれば差分の合計。わからなければ 0)。</summary>
    public long Size { get; }
    /// <summary>その版の Release のページ (変更内容)。</summary>
    public string ReleasePage => $"{AppUpdater.RepoUrl}/releases/tag/v{Version}";
    internal object? Handle { get; }
}

/// <summary>
/// アプリの更新 (Velopack)。インストーラ (またはポータブル版の zip) で入れた Edamichi だけが対象で、
/// 配布元は GitHub の Release (releases.{チャンネル}.json と .nupkg)。
/// 自動では更新しない: 確認して新しい版があれば画面で知らせ、ユーザーが「更新して再起動」を押したときだけダウンロードして適用する。
/// Windows 版・Linux 版 (AppImage) の両方から使う (画面の部分はそれぞれのアプリ)。
/// 起動時の VelopackApp.Build().Run() は、それぞれの exe の Main に直接書く (vpk pack が確かめるため)。
/// </summary>
public static class AppUpdater
{
    public const string RepoUrl = "https://github.com/kleusbalut/Edamichi";

    private static UpdateManager? _manager;
    private static UpdateInfo? _lastInfo;

    /// <summary>
    /// テスト用: 更新の確認・ダウンロード・適用を差し替える (撮影・UI テストで、本物の Release に触らずに「更新があります」を出す)。
    /// </summary>
    public static IUpdateBackend? Fake { get; set; }

    private static UpdateManager? Manager
    {
        get
        {
            if (_manager != null) return _manager;
            try
            {
                // テスト・動作確認用: 更新の配布元を、ローカルのフォルダ (vpk pack の出力) か URL に差し替える
                var custom = Environment.GetEnvironmentVariable("EDAMICHI_UPDATE_SOURCE");
                IUpdateSource source = custom is { Length: > 0 }
                    ? Directory.Exists(custom) ? new SimpleFileSource(new DirectoryInfo(custom)) : new SimpleWebSource(custom)
                    : new GithubSource(RepoUrl, null, false);
                _manager = new UpdateManager(source);
            }
            catch { _manager = null; }
            return _manager;
        }
    }

    /// <summary>更新できる (インストーラ・ポータブル版の zip で入れた Edamichi)。開発中のビルドでは false。</summary>
    public static bool IsAvailable => Fake != null || Manager?.IsInstalled == true;

    /// <summary>いまの版 (Velopack で入れていなければアセンブリの版)。</summary>
    public static string CurrentVersion
    {
        get
        {
            if (Fake != null) return Fake.CurrentVersion;
            try
            {
                if (Manager?.IsInstalled == true && Manager.CurrentVersion is { } v) return v.ToString();
            }
            catch { }
            var a = typeof(AppUpdater).Assembly.GetName().Version;
            return a == null ? "?" : $"{a.Major}.{a.Minor}.{a.Build}";
        }
    }

    /// <summary>新しい版があるかを確かめる。なければ null (更新できない環境でも null)。通信の失敗は例外。</summary>
    public static async Task<AvailableUpdate?> CheckAsync()
    {
        if (Fake != null) return await Fake.CheckAsync();
        var m = Manager;
        if (m == null || !m.IsInstalled) return null;
        var info = await m.CheckForUpdatesAsync().ConfigureAwait(false);
        if (info == null) return null;
        _lastInfo = info;
        var size = info.DeltasToTarget is { Length: > 0 } d ? d.Sum(x => x.Size) : info.TargetFullRelease.Size;
        return new AvailableUpdate(info.TargetFullRelease.Version.ToString(), size, info);
    }

    /// <summary>更新をダウンロードする (progress: 0 から 100)。</summary>
    public static async Task DownloadAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancel = default)
    {
        if (Fake != null) { await Fake.DownloadAsync(update, progress, cancel); return; }
        var info = update.Handle as UpdateInfo ?? _lastInfo ?? throw new InvalidOperationException("update info is missing");
        await Manager!.DownloadUpdatesAsync(info, progress, cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// ダウンロードした更新を、このアプリが終了したあとに適用して再起動するよう Velopack に頼む。
    /// 呼んだあと、アプリは状態を保存して自分で終了すること (終了を待ってから適用する)。
    /// </summary>
    public static void ApplyAfterExit(AvailableUpdate update, bool restart = true)
    {
        if (Fake != null) { Fake.ApplyAfterExit(update); return; }
        var info = update.Handle as UpdateInfo ?? _lastInfo ?? throw new InvalidOperationException("update info is missing");
        Manager!.WaitExitThenApplyUpdates(info.TargetFullRelease, silent: !restart, restart: restart);
    }

    /// <summary>
    /// 動作確認用 (画面なし): 更新を確かめ、apply なら更新をダウンロードして、終了後に適用する (起動し直さない)。結果の文字列を返す。
    /// インストーラで入れた Edamichi に --update-selftest &lt;結果のファイル&gt; [--apply] を付けて起動すると呼ばれる。
    /// </summary>
    public static async Task<(bool Ok, string Log)> SelfTestAsync(bool apply)
    {
        var log = new System.Text.StringBuilder();
        try
        {
            log.AppendLine($"available={IsAvailable} current={CurrentVersion}");
            var u = await CheckAsync();
            log.AppendLine($"update={u?.Version ?? "none"} size={u?.Size}");
            if (u != null && apply)
            {
                var last = -1;
                await DownloadAsync(u, p => last = p);
                log.AppendLine($"downloaded progress={last}");
                ApplyAfterExit(u, restart: false);
                log.AppendLine("apply=scheduled");
            }
            return (true, log.ToString());
        }
        catch (Exception ex)
        {
            log.AppendLine("error=" + ex);
            return (false, log.ToString());
        }
    }

    /// <summary>ダウンロードの大きさの表示 (例: 12.3 MB)。</summary>
    public static string FormatSize(long bytes) =>
        bytes <= 0 ? "" : bytes >= 1024 * 1024 ? $"{bytes / 1024d / 1024d:0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";
}

/// <summary>テスト用の差し替え (AppUpdater.Fake)。</summary>
public interface IUpdateBackend
{
    string CurrentVersion { get; }
    Task<AvailableUpdate?> CheckAsync();
    Task DownloadAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancel);
    void ApplyAfterExit(AvailableUpdate update);
}

/// <summary>テスト用: いつも指定の版があることにする。ダウンロードは少しずつ進むふりをし、適用は何もしない。</summary>
public sealed class FakeUpdateBackend : IUpdateBackend
{
    private readonly string _version;
    public FakeUpdateBackend(string version, string current = "0.4.0")
    {
        _version = version;
        CurrentVersion = current;
    }

    public string CurrentVersion { get; }
    public bool Applied { get; private set; }

    public Task<AvailableUpdate?> CheckAsync() => Task.FromResult<AvailableUpdate?>(new AvailableUpdate(_version, 3_456_789));

    public async Task DownloadAsync(AvailableUpdate update, Action<int> progress, CancellationToken cancel)
    {
        for (int p = 0; p <= 100; p += 20)
        {
            progress(p);
            await Task.Delay(60, cancel);
        }
    }

    public void ApplyAfterExit(AvailableUpdate update) => Applied = true;
}
