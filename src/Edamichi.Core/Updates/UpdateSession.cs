using System.Net;

namespace Edamichi.Updates;

/// <summary>
/// 更新の確認からダウンロード・適用の予約までの状態 (画面には依存しない)。Windows 版と Linux・Mac 版の「更新があります」と設定の画面が使う。
/// 画面のスレッドから呼ぶこと (進み具合も、呼んだスレッドの SynchronizationContext で知らせる)。
/// </summary>
public sealed class UpdateSession
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private readonly Func<Settings> _settings;
    private CancellationTokenSource? _download;
    private string? _announced;
    private bool _checking;

    public UpdateSession(Func<Settings> settings) => _settings = settings;

    /// <summary>見つかった新しい版 (なければ null)。</summary>
    public AvailableUpdate? Update { get; private set; }
    /// <summary>ダウンロードの進み具合 (0 から 100。-1: ダウンロードしていない)。</summary>
    public int Progress { get; private set; } = -1;
    /// <summary>ダウンロード・適用の失敗。</summary>
    public string? Error { get; set; }
    /// <summary>上のどれかが変わった。</summary>
    public event Action? Changed;

    /// <summary>
    /// 新しい版があるかを確かめる。結果 (新しい版・失敗したときの理由) を返す。
    /// manual (設定の「今すぐ確認」) のときは、スキップした版も出す。
    /// </summary>
    public async Task<(AvailableUpdate? Found, string? Error)> CheckAsync(bool manual)
    {
        if (Progress >= 0) return (Update, null);
        while (_checking) await Task.Delay(100);   // 自動の確認の途中なら、終わるのを待ってから確かめる
        _checking = true;
        try
        {
            AvailableUpdate? found;
            try { found = await AppUpdater.CheckAsync(); }
            catch (Exception ex) { return (null, CheckError(ex)); }
            if (found != null && !manual && found.Version == _settings().SkippedUpdateVersion) found = null;
            Update = found;
            Changed?.Invoke();
            return (found, null);
        }
        finally { _checking = false; }
    }

    /// <summary>この版を初めて知らせるなら true (同じ版を何度も知らせない)。</summary>
    public bool ShouldAnnounce(AvailableUpdate found)
    {
        if (_announced == found.Version) return false;
        _announced = found.Version;
        return true;
    }

    /// <summary>確認できなかった理由。GitHub の回数の制限 (403 / 429) は、英語の応答のままではなく、待てば直ることを伝える。</summary>
    private static string CheckError(Exception ex) =>
        ex is HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests }
            ? L("GitHub へのアクセスが一時的に制限されています (同じ回線からのアクセスが多いため)。1 時間ほど待ってから、もう一度確認してください。")
            : ex.Message;

    /// <summary>更新をダウンロードし、終了後に適用して起動し直すよう Velopack に頼む。頼めたら true (失敗したときは Error)。
    /// ready: ダウンロードのあと、適用を頼む前の確認 (false なら頼まずに、押す前の状態に戻す)。</summary>
    public async Task<bool> DownloadAndScheduleAsync(Func<Task<bool>>? ready = null)
    {
        if (Update is not { } u || Progress >= 0) return false;
        Error = AppUpdater.BlockedReason;
        if (Error != null) { Changed?.Invoke(); return false; }
        _download = new CancellationTokenSource();
        SetProgress(0);
        // 遅れて届いた進み具合で、終わったあとの状態を戻さない
        IProgress<int> progress = new Progress<int>(p => { if (Progress is >= 0 and < 100) SetProgress(Math.Clamp(p, 0, 99)); });
        try { await AppUpdater.DownloadAsync(u, progress.Report, _download.Token); }
        catch (OperationCanceledException)
        {
            SetProgress(-1);
            return false;
        }
        catch (Exception ex)
        {
            Error = L("ダウンロードできませんでした: ") + ex.Message;
            SetProgress(-1);
            return false;
        }
        if (ready != null && (!await ready() || _download.IsCancellationRequested))
        {
            SetProgress(-1);
            return false;
        }
        try { AppUpdater.ApplyAfterExit(u); }
        catch (Exception ex)
        {
            Error = L("更新を始められませんでした: ") + ex.Message;
            SetProgress(-1);
            return false;
        }
        SetProgress(100);
        return true;
    }

    public void CancelDownload() => _download?.Cancel();

    /// <summary>この版は知らせない (もっと新しい版が出たら知らせる)。</summary>
    public void Skip()
    {
        if (Update == null) return;
        _settings().SkippedUpdateVersion = Update.Version;
        _settings().Save();
        Update = null;
        Changed?.Invoke();
    }

    private void SetProgress(int p)
    {
        Progress = p;
        Changed?.Invoke();
    }
}
