using System.Globalization;
using System.Net;
using Velopack;
using Velopack.Logging;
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
/// 一覧とパッケージは、最新の Release の添付ファイルを直接読む (releases/latest/download/…)。GitHub の API は使わない:
/// サインインしていない API の呼び出しは同じ IP アドレスから 1 時間に 60 回までで、会社の回線や VPN などでは
/// ほかの人・ほかのツールの分で使い切られ、「403 rate limit exceeded」で確認できなくなるため (<see cref="ReleaseFeedSource"/>)。
/// 自動では更新しない: 確認して新しい版があれば画面で知らせ、ユーザーが「更新して再起動」を押したときだけダウンロードして適用する。
/// Windows 版・Linux 版 (AppImage)・Mac 版 (Edamichi.app) から使う (画面の部分はそれぞれのアプリ)。
/// 起動時の VelopackApp.Build().Run() は、それぞれの exe の Main に直接書く (vpk pack が確かめるため)。
/// </summary>
public static class AppUpdater
{
    public const string RepoUrl = "https://github.com/kleusbalut/Edamichi";
    /// <summary>最新の Release の添付ファイルの置き場所 (ファイル名を続けると、そのファイルに転送される)。</summary>
    public const string LatestDownloadUrl = RepoUrl + "/releases/latest/download/";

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
                    : new ReleaseFeedSource(new SimpleWebSource(LatestDownloadUrl), new GithubSource(RepoUrl, null, false));
                _manager = new UpdateManager(source);
            }
            catch { _manager = null; }
            return _manager;
        }
    }

    /// <summary>更新できる (インストーラ・ポータブル版の zip で入れた Edamichi)。開発中のビルドでは false。</summary>
    public static bool IsAvailable => Fake != null || Manager?.IsInstalled == true;

    /// <summary>
    /// いまの置き場所のままでは更新できない理由 (なければ null)。macOS は、ダウンロードしたアプリを移動せずに開くと、
    /// 読み取り専用の一時的な場所 (AppTranslocation) から動かすので、入れ替えられない。
    /// </summary>
    public static string? BlockedReason => IsTranslocated(AppContext.BaseDirectory)
        ? L("いまの場所からは更新できません。Edamichi を終了して、Edamichi.app を「アプリケーション」フォルダに移してから開き直してください。") : null;

    public static bool IsTranslocated(string appFolder) => appFolder.Contains("/AppTranslocation/", StringComparison.Ordinal);

    /// <summary>更新できない環境で、更新できる入れ方を案内する文。</summary>
    public static string InstallHint => OperatingSystem.IsMacOS() ? L("Release の zip から取り出した Edamichi.app で、新しい版を確認して更新できます。")
        : OperatingSystem.IsLinux() ? L("Release の AppImage で起動した Edamichi で、新しい版を確認して更新できます。")
        : L("インストーラー (またはポータブル版の zip) で入れた Edamichi で、新しい版を確認して更新できます。");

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
            log.AppendLine(CultureInfo.InvariantCulture, $"available={IsAvailable} current={CurrentVersion}");
            var u = await CheckAsync();
            log.AppendLine(CultureInfo.InvariantCulture, $"update={u?.Version ?? "none"} size={u?.Size}");
            if (u != null && apply)
            {
                var last = -1;
                await DownloadAsync(u, p => last = p);
                log.AppendLine(CultureInfo.InvariantCulture, $"downloaded progress={last}");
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

/// <summary>
/// 更新の配布元: ふだんは最新の Release の添付ファイルを直接読み (direct。回数の制限がない)、
/// そこに一覧がないとき (404) だけ GitHub の API で探す (api)。
/// 一覧がないのは、Release を作ってから配布物を添付し終えるまでの間 (署名の承認待ちを含む)。
/// API は一覧のない Release を読み飛ばして、ひとつ前の Release の一覧を返す。
/// </summary>
public sealed class ReleaseFeedSource : IUpdateSource
{
    private readonly IUpdateSource _direct, _api;
    private IUpdateSource _last;   // 一覧を返した配布元 (パッケージも同じところから取る)

    public ReleaseFeedSource(IUpdateSource direct, IUpdateSource api)
    {
        _direct = direct;
        _api = api;
        _last = direct;
    }

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        try
        {
            var feed = await _direct.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease).ConfigureAwait(false);
            _last = _direct;
            return feed;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            var feed = await _api.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease).ConfigureAwait(false);
            _last = _api;
            return feed;
        }
    }

    public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default) =>
        _last.DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken);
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
