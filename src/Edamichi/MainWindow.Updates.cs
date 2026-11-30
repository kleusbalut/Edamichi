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
    /// 新しい版があるかを確かめる。manual (設定の「今すぐ確認」) のときは、なかったとき・失敗したときも知らせ、スキップした版も出す。
    /// </summary>
    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_updateChecking || _updateProgress >= 0) return;
        _updateChecking = true;
        try
        {
            AvailableUpdate? found;
            try { found = await AppUpdater.CheckAsync(); }
            catch (Exception ex)
            {
                if (manual) Dialogs.MessageDialog.Show(this, L("更新の確認"), L("新しい版を確認できませんでした。インターネットに接続しているか確かめてください。"), ex.Message);
                return;
            }
            if (found != null && !manual && found.Version == _settings.SkippedUpdateVersion) found = null;
            _update = found;
            UpdateUpdateButton();
            if (found == null)
            {
                if (manual) Dialogs.MessageDialog.Show(this, L("更新の確認"), L($"最新の版です (Edamichi {AppUpdater.CurrentVersion})。"));
                return;
            }
            if (manual)
            {
                Dialogs.MessageDialog.Show(this, L("更新の確認"),
                    L($"Edamichi {found.Version} があります (いまの版は {AppUpdater.CurrentVersion})。設定を閉じたあと、タイトルバーの「更新があります」から更新できます。"));
                return;
            }
            if (_announcedUpdate != found.Version)
            {
                _announcedUpdate = found.Version;
                _active?.View?.NotifyWithAction(L($"Edamichi {found.Version} に更新できます (いまの版は {AppUpdater.CurrentVersion})"),
                    L("内容を見る…"), () => { ShowUpdatePanel(); return Task.CompletedTask; });
            }
        }
        finally { _updateChecking = false; }
    }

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
        _active?.View?.SetWebHidden(true);   // WebView2 はポップアップより手前に描かれるので隠す
        _updatePopup.IsOpen = true;
    }

    private void OnUpdatePopupClosed(object? sender, EventArgs e) => _active?.View?.SetWebHidden(false);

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

    /// <summary>「更新して再起動」: ダウンロードしてから、終了後に適用するよう Velopack に頼み、Edamichi を閉じる。</summary>
    private async Task InstallUpdateAsync()
    {
        if (_update is not { } u || _updateProgress >= 0) return;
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
            return;
        }
        catch (Exception ex)
        {
            _updateError = L("ダウンロードできませんでした: ") + ex.Message;
            SetUpdateProgress(-1);
            return;
        }
        SetUpdateProgress(100);
        try { AppUpdater.ApplyAfterExit(u); }
        catch (Exception ex)
        {
            _updateError = L("更新を始められませんでした: ") + ex.Message;
            SetUpdateProgress(-1);
            return;
        }
        if (App.TestMode) return;   // テストでは閉じない (偽の更新)
        await Task.Delay(300);
        Close();   // タブの保存などは、ふだんの終了と同じ。閉じたあと Velopack が入れ替えて起動し直す
    }

    private void SetUpdateProgress(int p)
    {
        _updateProgress = p;
        UpdateUpdateButton();
        if (_updatePopup?.IsOpen == true) RenderUpdatePanel();
    }

    /// <summary>テスト用: 更新を確かめて、ポップアップの中身を返す。</summary>
    private async Task<Border?> BuildUpdatePanelForTestAsync()
    {
        _update = await AppUpdater.CheckAsync();
        UpdateUpdateButton();
        return _update == null ? null : BuildUpdatePanel();
    }

    /// <summary>設定の「ツール・その他」の「アップデート」の欄。保存するときに呼ぶ処理を返す。</summary>
    private Action AddUpdateSettings(Dialogs.PromptDialog d, Action<string> heading)
    {
        heading(L("アップデート"));
        if (!AppUpdater.IsAvailable)
        {
            d.AddText(L($"いまの版: {AppUpdater.CurrentVersion}。インストーラ (またはポータブル版の zip) で入れた Edamichi で、新しい版を確認して更新できます。"), dim: true);
            return () => { };
        }
        var check = d.AddCheckBox(L("新しい版を自動で確認する"), _settings.CheckForUpdates,
            L($"起動時と 6 時間ごとに GitHub の Release を確認し、新しい版があればタイトルバーに「更新があります」を出します。更新するのは、そこから「更新して再起動」を押したときだけです。いまの版: {AppUpdater.CurrentVersion}"));
        var now = new Button
        {
            Content = L("今すぐ確認"),
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 14),
        };
        now.Click += async (_, _) =>
        {
            now.IsEnabled = false;
            try { await CheckForUpdatesAsync(manual: true); }
            finally { now.IsEnabled = true; }
        };
        d.AddElement(now);
        return () =>
        {
            if ((check.IsChecked == true) == _settings.CheckForUpdates) return;
            _settings.CheckForUpdates = check.IsChecked == true;
            StartUpdateChecks();
        };
    }
}
