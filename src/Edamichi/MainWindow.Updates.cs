using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Edamichi.Updates;

namespace Edamichi;

/// <summary>
/// アプリの更新。起動のしばらくあとと数時間ごとに新しい版を確かめ、あればタイトルバーに「更新があります」を出す (リポジトリの画面の下にも一度だけ知らせる)。
/// 自動では更新しない: ポップアップの「更新して再起動」を押したときだけダウンロードし、Edamichi を閉じてから適用して起動し直す
/// (開いているタブは、ふだんの終了と同じく保存して、次の起動で開き直す)。
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);

    private AvailableUpdate? _update;
    private string? _announcedUpdate;
    private DispatcherTimer? _updateTimer;
    private Popup? _updatePopup;
    private CancellationTokenSource? _updateDownload;
    private int _updateProgress = -1;   // -1: ダウンロードしていない
    private string? _updateError;
    private bool _updateChecking;

    /// <summary>起動時: 設定がオンなら、少し待ってから (起動を遅くしないため) 確かめ、以後は定期的に確かめる。</summary>
    private void StartUpdateChecks()
    {
        if (!AppUpdater.IsAvailable) return;
        if (_updateTimer == null)
        {
            _updateTimer = new DispatcherTimer { Interval = UpdateCheckInterval };
            _updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync(manual: false);
        }
        if (!_settings.CheckForUpdates) { _updateTimer.Stop(); return; }
        if (!App.TestMode) _updateTimer.Start();
        _ = Dispatcher.InvokeAsync(async () =>
        {
            if (!App.TestMode) await Task.Delay(TimeSpan.FromSeconds(8));
            await CheckForUpdatesAsync(manual: false);
        }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// 新しい版があるかを確かめる。結果 (新しい版・失敗したときの理由) を返す。
    /// manual (設定の「今すぐ確認」) のときは、スキップした版も出し、リポジトリの画面には知らせない (結果は設定の画面に出す)。
    /// </summary>
    private async Task<(AvailableUpdate? Found, string? Error)> CheckForUpdatesAsync(bool manual)
    {
        if (_updateProgress >= 0) return (_update, null);
        while (_updateChecking) await Task.Delay(100);   // 自動の確認の途中なら、終わるのを待ってから確かめる
        _updateChecking = true;
        try
        {
            AvailableUpdate? found;
            try { found = await AppUpdater.CheckAsync(); }
            catch (Exception ex) { return (null, UpdateCheckError(ex)); }
            if (found != null && !manual && found.Version == _settings.SkippedUpdateVersion) found = null;
            _update = found;
            UpdateUpdateButton();
            if (found == null || manual) return (found, null);
            if (_announcedUpdate != found.Version)
            {
                _announcedUpdate = found.Version;
                _active?.View?.NotifyWithAction(L($"Edamichi {found.Version} に更新できます (いまの版は {AppUpdater.CurrentVersion})"),
                    L("内容を見る…"), () => { ShowUpdatePanel(); return Task.CompletedTask; });
            }
            return (found, null);
        }
        finally { _updateChecking = false; }
    }

    /// <summary>確認できなかった理由。GitHub の回数の制限 (403 / 429) は、英語の応答のままではなく、待てば直ることを伝える。</summary>
    private static string UpdateCheckError(Exception ex) =>
        ex is System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests }
            ? L("GitHub へのアクセスが一時的に制限されています (同じ回線からのアクセスが多いため)。1 時間ほど待ってから、もう一度確認してください。")
            : ex.Message;

    private void UpdateUpdateButton()
    {
        if (UpdateButton == null) return;
        UpdateButton.Visibility = _update != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.ToolTip = _update == null ? null
            : _updateProgress >= 0 ? L($"Edamichi {_update.Version} をダウンロード中… {_updateProgress}%")
            : L($"Edamichi {_update.Version} に更新できます (いまの版は {AppUpdater.CurrentVersion})。クリックで内容と更新");
    }

    private void OnUpdateButton(object sender, RoutedEventArgs e)
    {
        if (_updatePopup?.IsOpen == true) { _updatePopup.IsOpen = false; return; }
        ShowUpdatePanel();
    }

    private void ShowUpdatePanel()
    {
        if (_update == null) return;
        _updatePopup ??= new Popup
        {
            PlacementTarget = UpdateButton,
            Placement = PlacementMode.Bottom,
            HorizontalOffset = -250,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
        };
        _updatePopup.Closed -= OnUpdatePopupClosed;
        _updatePopup.Closed += OnUpdatePopupClosed;
        RenderUpdatePanel();
        _webHider.Hide(_active?.View);   // WebView2 はポップアップより手前に描かれるので隠す
        _updatePopup.IsOpen = true;
    }

    private void OnUpdatePopupClosed(object? sender, EventArgs e) => _webHider.RestoreAll();

    private void RenderUpdatePanel()
    {
        if (_updatePopup == null) return;
        var panel = BuildUpdatePanel();
        panel.Margin = new Thickness(8, 2, 8, 10);   // 影の分
        _updatePopup.Child = panel;
    }

    /// <summary>「更新があります」のポップアップの中身 (テストではこれだけを描画して撮る)。</summary>
    private Border BuildUpdatePanel()
    {
        var u = _update!;
        var root = new StackPanel { Width = 360, Margin = new Thickness(16, 14, 16, 14) };
        root.Children.Add(new TextBlock { Text = L($"Edamichi {u.Version} があります"), FontSize = 15, FontWeight = FontWeights.SemiBold });
        var size = AppUpdater.FormatSize(u.Size);
        root.Children.Add(new TextBlock
        {
            Text = L($"いまの版: {AppUpdater.CurrentVersion}") + (size.Length > 0 ? L($" ・ ダウンロード: {size}") : ""),
            FontSize = 11.5, Foreground = Dim, Margin = new Thickness(0, 3, 0, 0),
        });
        var notes = new Button
        {
            Style = (Style)FindResource("LinkButton"),
            Content = new TextBlock { Text = L("変更内容を見る (GitHub の Release)"), FontSize = 12, Foreground = Res("Accent") },
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0),
            ToolTip = u.ReleasePage,
        };
        notes.Click += (_, _) => Views.GitHubView.OpenUrl(u.ReleasePage);
        root.Children.Add(notes);

        root.Children.Add(new TextBlock
        {
            Text = L("更新すると Edamichi を閉じて新しい版に入れ替え、起動し直します。開いているタブは起動し直したあとに開き直します。"),
            FontSize = 11.5, Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
        });

        if (_updateProgress >= 0)
        {
            root.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = _updateProgress, Height = 6, Margin = new Thickness(0, 12, 0, 4) });
            root.Children.Add(new TextBlock
            {
                Text = _updateProgress >= 100 ? L("ダウンロードしました。再起動しています…") : L($"ダウンロード中… {_updateProgress}%"),
                FontSize = 11.5, Foreground = Dim,
            });
        }
        if (_updateError != null)
            root.Children.Add(new TextBlock
            {
                Text = _updateError, FontSize = 11.5, Foreground = Res("St.Deleted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0),
            });

        var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        if (_updateProgress < 0)
        {
            var skip = new Button
            {
                Style = (Style)FindResource("LinkButton"),
                Content = new TextBlock { Text = L("この版はスキップ"), FontSize = 12, Foreground = Dim },
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = L("この版は知らせません (もっと新しい版が出たら知らせます)。設定の「今すぐ確認」からはいつでも更新できます"),
            };
            skip.Click += (_, _) => SkipUpdate();
            DockPanel.SetDock(skip, Dock.Left);
            buttons.Children.Add(skip);
            var install = new Button { Content = L("更新して再起動"), Style = (Style)FindResource("AccentButton"), MinWidth = 110, Margin = new Thickness(8, 0, 0, 0) };
            install.Click += async (_, _) => await InstallUpdateAsync();
            DockPanel.SetDock(install, Dock.Right);
            buttons.Children.Add(install);
            var later = new Button { Content = L("あとで"), Style = (Style)FindResource("FlatButton"), MinWidth = 72 };
            later.Click += (_, _) => { if (_updatePopup != null) _updatePopup.IsOpen = false; };
            DockPanel.SetDock(later, Dock.Right);
            buttons.Children.Add(later);
        }
        else if (_updateProgress < 100)
        {
            var cancel = new Button { Content = L("キャンセル"), Style = (Style)FindResource("FlatButton"), MinWidth = 72 };
            cancel.Click += (_, _) => _updateDownload?.Cancel();
            DockPanel.SetDock(cancel, Dock.Right);
            buttons.Children.Add(cancel);
        }
        root.Children.Add(buttons);

        return new Border
        {
            Background = Res("Bg1"),
            BorderBrush = Res("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = root,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black },
        };
    }

    private void SkipUpdate()
    {
        if (_update == null) return;
        _settings.SkippedUpdateVersion = _update.Version;
        _settings.Save();
        _update = null;
        if (_updatePopup != null) _updatePopup.IsOpen = false;
        UpdateUpdateButton();
    }

    /// <summary>「更新して再起動」(タイトルバーのポップアップ): ダウンロードしてから、終了後に適用するよう Velopack に頼み、Edamichi を閉じる。</summary>
    private async Task InstallUpdateAsync()
    {
        if (!await DownloadAndScheduleUpdateAsync() || App.TestMode) return;   // テストでは閉じない (偽の更新)
        await Task.Delay(300);
        Close();   // タブの保存などは、ふだんの終了と同じ。閉じたあと Velopack が入れ替えて起動し直す
    }

    /// <summary>更新をダウンロードし、Edamichi の終了後に適用して起動し直すよう Velopack に頼む。頼めたら true (失敗したときは _updateError)。</summary>
    private async Task<bool> DownloadAndScheduleUpdateAsync()
    {
        if (_update is not { } u || _updateProgress >= 0) return false;
        _updateError = null;
        _updateDownload = new CancellationTokenSource();
        SetUpdateProgress(0);
        try
        {
            await AppUpdater.DownloadAsync(u, p => Dispatcher.BeginInvoke(() => SetUpdateProgress(Math.Clamp(p, 0, 99))), _updateDownload.Token);
        }
        catch (OperationCanceledException)
        {
            SetUpdateProgress(-1);
            return false;
        }
        catch (Exception ex)
        {
            _updateError = L("ダウンロードできませんでした: ") + ex.Message;
            SetUpdateProgress(-1);
            return false;
        }
        try { AppUpdater.ApplyAfterExit(u); }
        catch (Exception ex)
        {
            _updateError = L("更新を始められませんでした: ") + ex.Message;
            SetUpdateProgress(-1);
            return false;
        }
        SetUpdateProgress(100);
        return true;
    }

    /// <summary>ダウンロードの進み具合が変わったとき (設定の画面の表示を合わせる)。</summary>
    private event Action? UpdateStateChanged;

    private void SetUpdateProgress(int p)
    {
        _updateProgress = p;
        UpdateUpdateButton();
        if (_updatePopup?.IsOpen == true) RenderUpdatePanel();
        UpdateStateChanged?.Invoke();
    }

    /// <summary>テスト用: 更新を確かめて、ポップアップの中身を返す。</summary>
    private async Task<Border?> BuildUpdatePanelForTestAsync()
    {
        _update = await AppUpdater.CheckAsync();
        UpdateUpdateButton();
        return _update == null ? null : BuildUpdatePanel();
    }

    /// <summary>設定画面で「更新して再起動」を押した: 設定を保存して閉じたあと、Edamichi を閉じる (Velopack が入れ替えて起動し直す)。</summary>
    private bool _restartForUpdate;

    /// <summary>
    /// 設定の「更新」のページ。「今すぐ確認」の結果はボタンの横に出し、新しい版があればその場で「更新して再起動」できる。
    /// 保存するときに呼ぶ処理を返す。
    /// </summary>
    private Action AddUpdateSettings(Dialogs.PromptDialog d, Func<string, string, StackPanel> page, Action<string> heading)
    {
        // 「更新」の訳はツールバーのボタンと同じ (Refresh) になるので、このページの名前は言語ごとに書く
        page(Loc.English ? "Updates" : "更新", "\uE777");
        heading(L("いまの版"));
        d.AddText($"Edamichi {AppUpdater.CurrentVersion}");
        if (!AppUpdater.IsAvailable)
        {
            d.AddText(L("インストーラー (またはポータブル版の zip) で入れた Edamichi で、新しい版を確認して更新できます。"), dim: true);
            return () => { };
        }
        heading(L("新しい版の確認"));
        var check = d.AddCheckBox(L("新しい版を自動で確認する"), _settings.CheckForUpdates,
            L("起動時と 6 時間ごとに GitHub の Release を確認し、新しい版があればタイトルバーに「更新があります」を出します。更新するのは「更新して再起動」を押したときだけです。"));

        // 「今すぐ確認」と、その横の結果 (確認中 / 最新 / 新しい版 + 「更新して再起動」/ 失敗)
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) };
        var now = new Button { Content = L("今すぐ確認"), Style = (Style)FindResource("FlatButton"), VerticalAlignment = VerticalAlignment.Center };
        var result = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 };
        var install = new Button
        {
            Content = L("更新して再起動"), Style = (Style)FindResource("AccentButton"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed,
            ToolTip = L("設定を保存して Edamichi を閉じ、新しい版に入れ替えて起動し直します。開いているタブは起動し直したあとに開き直します。"),
        };
        row.Children.Add(now);
        row.Children.Add(result);
        row.Children.Add(install);
        d.AddElement(row);
        var notes = new Button
        {
            Style = (Style)FindResource("LinkButton"),
            Content = new TextBlock { Text = L("変更内容を見る (GitHub の Release)"), FontSize = 12, Foreground = Res("Accent") },
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed,
        };
        notes.Click += (_, _) => { if (_update != null) Views.GitHubView.OpenUrl(_update.ReleasePage); };
        d.AddElement(notes);

        void Show(string text, Brush color, bool canInstall)
        {
            result.Text = text;
            result.Foreground = color;
            install.Visibility = canInstall ? Visibility.Visible : Visibility.Collapsed;
            notes.Visibility = _update != null ? Visibility.Visible : Visibility.Collapsed;
        }
        void ShowState()
        {
            if (_update == null) return;
            if (_updateProgress >= 100) Show(L("ダウンロードしました。再起動しています…"), Dim, false);
            else if (_updateProgress >= 0) Show(L($"Edamichi {_update.Version} をダウンロード中… {_updateProgress}%"), Dim, false);
            else if (_updateError != null) Show(_updateError, Res("St.Deleted"), true);
            else Show(L($"Edamichi {_update.Version} があります"), Res("Text"), true);
            now.IsEnabled = _updateProgress < 0;
        }
        // タイトルバーで見つかっていれば、開いたときから出しておく
        ShowState();
        UpdateStateChanged += ShowState;
        d.Closed += (_, _) => UpdateStateChanged -= ShowState;

        now.Click += async (_, _) =>
        {
            now.IsEnabled = false;
            Show(L("確認しています…"), Dim, false);
            try
            {
                var (found, error) = await CheckForUpdatesAsync(manual: true);
                if (error != null) Show(L("確認できませんでした: ") + error, Res("St.Deleted"), false);
                else if (found == null) Show(L("✓ 最新の版です"), Dim, false);
                else { _updateError = null; ShowState(); }
            }
            finally { now.IsEnabled = _updateProgress < 0; }
        };
        install.Click += async (_, _) =>
        {
            _updateError = null;
            if (!await DownloadAndScheduleUpdateAsync()) { ShowState(); return; }
            if (App.TestMode) return;   // テストでは閉じない (偽の更新)
            _restartForUpdate = true;
            d.DialogResult = true;   // 設定は「保存」と同じく保存してから閉じる (OnSettingsClick で Edamichi も閉じる)
        };

        return () =>
        {
            if ((check.IsChecked == true) == _settings.CheckForUpdates) return;
            _settings.CheckForUpdates = check.IsChecked == true;
            StartUpdateChecks();
        };
    }
}
