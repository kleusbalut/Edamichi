using Avalonia.Input;
using Avalonia.Threading;
using Edamichi.Git;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>ツールバーと同じ操作 (メニューバーとショートカットから呼ぶ)。</summary>
internal enum RepoCommand { Refresh, Fetch, Pull, Push, Stash, Pop, Branch, Merge }

/// <summary>画面を作り直すとき (テーマ・言語の変更) に引き継ぐもの。</summary>
internal sealed record RepoViewState(RepoView.NavKind View, string? Summary, string? Description, string? Commit, bool Amend, int? Item = null);

/// <summary>タブとしての動き: 表示されたときの読み直し・自動フェッチ・設定の反映・画面の作り直し。</summary>
public sealed partial class RepoView
{
    /// <summary>変更の数かブランチが変わったかもしれない (タブの印とウィンドウの題名を更新する)。</summary>
    public event Action? HeaderChanged;

    public GitRepo Repo => _repo;
    public string? CurrentBranch => _refs.CurrentBranch;
    public bool HasChanges => ChangeCount > 0;
    internal bool IsBusy => _busy || _autoFetching;

    internal Task RunCommandAsync(RepoCommand command)
    {
        var (button, run) = command switch
        {
            RepoCommand.Fetch => (_fetchBtn, FetchAsync),
            RepoCommand.Pull => (_pullBtn, PullAsync),
            RepoCommand.Push => (_pushBtn, () => PushAsync(null)),
            RepoCommand.Stash => (_stashBtn, StashAsync),
            RepoCommand.Pop => (_popBtn, PopLatestStashAsync),
            RepoCommand.Branch => (_branchBtn, NewBranchFromSelectionAsync),
            RepoCommand.Merge => (_mergeBtn, () => IntegrateAsync(null, rebase: false)),
            _ => (_refreshBtn, (Func<Task>)RefreshEverythingAsync),
        };
        // ボタンが使えないときは、メニューからも実行しない
        return button.IsEnabled ? run() : Task.CompletedTask;
    }

    /// <summary>タブを表示した・ウィンドウに戻ったとき。ほかのツール (ターミナルの git など) で変えたかもしれないので読み直す。</summary>
    public async Task OnActivatedAsync()
    {
        if (_init == null) { await EnsureInitializedAsync(); return; }
        if (!_init.IsCompleted || _busy) return;
        await RefreshAllAsync();
        await _githubPanel.OnActivatedAsync();
        // 裏にいた間に自動フェッチの間隔を過ぎていたら、少し待って、まだ見ていればフェッチする
        if (!AutoFetchEnabled || DateTime.Now - _lastFetch <= _autoFetch.Interval) return;
        var req = ++_switchFetchReq;
        await Task.Delay(2000);
        if (req == _switchFetchReq && IsVisible) await AutoFetchAsync();
    }

    // ---- 自動フェッチ

    private readonly DispatcherTimer _autoFetch = new();
    private bool _autoFetching, _disposed;
    private DateTime _lastFetch = DateTime.MinValue;
    private int _switchFetchReq;

    private static bool AutoFetchEnabled => Program.AppSettings.AutoFetchMinutes > 0 && !AppEnv.TestMode;

    private async Task FetchAsync()
    {
        _lastFetch = DateTime.Now;
        await RunOp(L("フェッチ"), () => _repo.FetchAsync());
    }

    private async Task StartAutoFetchAsync()
    {
        if (!AutoFetchEnabled) return;
        await Task.Delay(3000);   // 開いた直後に 1 回
        await AutoFetchAsync();
    }

    /// <summary>チェックアウト中のブランチの追跡先だけを、資格情報の入力なしでフェッチする (失敗してもステータスに出すだけ)。</summary>
    internal async Task AutoFetchAsync()
    {
        if (_disposed || _busy || _autoFetching || !_refresh.IsIdle) return;
        if (!Program.AppSettings.AutoFetchAllTabs && !IsVisible) return;   // 表示したとき (OnActivatedAsync) に追いつく
        _lastFetch = DateTime.Now;
        if (_refs.Current?.Upstream is not { } upstream) return;
        var remote = _refs.RemoteNames.Where(rn => upstream.StartsWith(rn + "/", StringComparison.Ordinal)).OrderByDescending(rn => rn.Length).FirstOrDefault();
        if (remote == null) return;
        _autoFetching = true;
        try
        {
            var r = await _repo.FetchBranchQuietAsync(remote, upstream[(remote.Length + 1)..]);
            if (_disposed) return;
            var time = DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            if (!_busy && _statusActions.Children.Count == 0)   // 次にすることのボタンを消さない
                SetStatus(Terms.T(r.Ok ? L($"✓ 自動フェッチ {upstream} ({time})") : L($"✗ 自動フェッチに失敗しました ({time}) — {r.Message.Trim().Split('\n')[0]}")));
            if (r.Ok) await RefreshAllAsync();
        }
        finally { _autoFetching = false; }
    }

    // ---- 設定

    /// <summary>設定 (自動フェッチの間隔・コミット欄の位置・ファイルの表示・送信キー) を画面に反映する。</summary>
    internal void ApplySettings()
    {
        var s = Program.AppSettings;
        _autoFetch.Stop();
        if (AutoFetchEnabled)
        {
            _autoFetch.Interval = TimeSpan.FromMinutes(s.AutoFetchMinutes);
            _autoFetch.Start();
        }
        var (place, other) = s.CommitBoxBelowDiff ? (_commitBoxBelowDiff, _commitBoxInList) : (_commitBoxInList, _commitBoxBelowDiff);
        if (place.Child != _commitBox)
        {
            other.Child = null;
            place.Child = _commitBox;
        }
        place.IsVisible = true;
        other.IsVisible = false;
        _githubPanel.SetAutoRefresh(s.AutoFetchMinutes);
        // 行を作り直す (ファイルの表示)
        SetChangeLists();
        SetCommitFiles(keepSelection: true);
        SetDiffSideBySide(s.DiffSideBySide);
        var keys = s.EnterToSend ? "Enter" : MacIntegration.IsMac ? "⌘+Enter" : "Ctrl+Enter";
        Avalonia.Controls.ToolTip.SetTip(_commitBtn, Terms.T(L("コミット")) + $" ({keys})");
    }

    /// <summary>コミットメッセージの欄のキー: 送信キーでコミット、概要の Enter は説明へ移る。</summary>
    private async void OnCommitBoxKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        bool send = e.KeyModifiers == (MacIntegration.IsMac ? KeyModifiers.Meta : KeyModifiers.Control)
            || Program.AppSettings.EnterToSend && e.KeyModifiers == KeyModifiers.None;
        if (send)
        {
            e.Handled = true;
            if (_commitBtn.IsEnabled) await CommitAsync();
        }
        else if (sender == _summary && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            _description.Focus();
        }
    }

    // ---- 作り直し

    internal RepoViewState SaveState() =>
        new(CurrentView, _summary.Text, _description.Text, (_commitList.SelectedItem as CommitInfo)?.Sha, _amend.IsChecked == true,
            CurrentView is NavKind.Pulls or NavKind.Issues ? _githubPanel.Current?.Number : null);

    /// <summary>作り直す前の状態に戻す (書きかけのコミットメッセージも)。読み込んでから呼ぶ。</summary>
    internal async Task RestoreStateAsync(RepoViewState s)
    {
        _summary.Text = s.Summary;
        _description.Text = s.Description;
        await EnsureInitializedAsync();
        if (s.Commit != null) SelectCommit(_commits.FindIndex(c => c.Sha == s.Commit));
        _amend.IsChecked = s.Amend;
        if (s.Item is { } number) await OpenGitHubItemAsync(number, s.View == NavKind.Pulls);
        else ShowView(s.View);
    }

    /// <summary>タブを閉じるとき。</summary>
    internal void Dispose()
    {
        _disposed = true;
        _autoFetch.Stop();
        _githubPanel.StopTimers();
    }

    /// <summary>撮影用 (--dialog): 取り込みのダイアログを開いて保存する。--run-dialog なら実行した結果の画面を撮るので false を返す。</summary>
    internal async Task<bool> ShootDialogAsync(string spec, bool run, Func<Task> settle, Action<Avalonia.Controls.TopLevel> save)
    {
        if (_refs.Current is not { } cur) return false;
        var (kind, arg) = (spec.Split(':', 2)[0], spec.Contains(':') ? spec.Split(':', 2)[1] : null);
        var d = kind == "pull"
            ? new IntegrateDialog(_repo, _refs, cur, null, rebase: false, deliver: false, pull: true)
            : new IntegrateDialog(_repo, _refs, cur, arg, rebase: kind == "rebase", deliver: kind == "deliver");
        var shown = d.ShowAsync(_window);
        await Task.WhenAny(d.Ready, Task.Delay(15000));
        await settle();
        if (!run)
        {
            save(d.Window);
            d.Window.Close();
            return true;
        }
        // 既定の選択のまま実行する
        d.Accept();
        if (await shown is { } choice) await ExecuteIntegrateAsync(cur, choice, pull: kind == "pull");
        await settle();
        return false;
    }
}
