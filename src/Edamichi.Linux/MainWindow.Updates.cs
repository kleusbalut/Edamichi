using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.Linux.Views;
using Edamichi.Updates;

namespace Edamichi.Linux;

/// <summary>
/// アプリの更新 (AppImage・Edamichi.app)。起動のしばらくあとと数時間ごとに新しい版を確かめ、あればタブバーに「更新があります」を出す。
/// 自動では更新しない: 「更新して再起動」を押したときだけダウンロードし、Edamichi を閉じてから入れ替えて起動し直す。
/// </summary>
public sealed partial class MainWindow
{
    private readonly UpdateSession _updates = new(() => Settings);
    private readonly DispatcherTimer _updateTimer = new() { Interval = UpdateSession.CheckInterval };
    private Flyout? _updateFlyout;

    internal UpdateSession Updates => _updates;
    internal static Control? LastUpdatePanel { get; private set; }   // テスト用: 最後に出した中身

    private void InitUpdates()
    {
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesAsync();
        _updates.Changed += () =>
        {
            UpdateUpdateButton();
            RenderUpdatePanel();
        };
    }

    /// <summary>起動したとき・設定を変えたとき: オンなら、少し待ってから (起動を遅くしないため) 確かめ、以後は定期的に確かめる。</summary>
    internal async Task StartUpdateChecksAsync()
    {
        _updateTimer.Stop();
        if (!AppUpdater.IsAvailable || !Settings.CheckForUpdates) return;
        if (!AppEnv.TestMode)
        {
            _updateTimer.Start();
            await Task.Delay(TimeSpan.FromSeconds(8));
        }
        await CheckForUpdatesAsync();
    }

    private async Task CheckForUpdatesAsync()
    {
        if ((await _updates.CheckAsync(manual: false)).Found is not { } found || !_updates.ShouldAnnounce(found)) return;
        _active?.View?.NotifyWithAction(L($"Edamichi {found.Version} に更新できます (いまの版は {AppUpdater.CurrentVersion})"), L("内容を見る…"), () => { ShowUpdatePanel(); return Task.CompletedTask; });
    }

    private void UpdateUpdateButton()
    {
        var button = _tabBar.UpdateButton;
        button.IsVisible = _updates.Update != null;
        if (_updates.Update is not { } u) return;
        ToolTip.SetTip(button, _updates.Progress >= 0 ? L($"Edamichi {u.Version} をダウンロード中… {_updates.Progress}%")
            : L($"Edamichi {u.Version} に更新できます (いまの版は {AppUpdater.CurrentVersion})。クリックで内容と更新"));
    }

    private void ShowUpdatePanel()
    {
        if (_updates.Update == null) return;
        _updateFlyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight, Content = new Border { Width = 360, Padding = new Thickness(4) } };
        _updateFlyout.Closed += (_, _) => _updateFlyout = null;
        RenderUpdatePanel();
        _updateFlyout.ShowAt(_tabBar.UpdateButton);
    }

    private void RenderUpdatePanel()
    {
        if (_updateFlyout?.Content is not Border host) return;
        if (_updates.Update is { } u) LastUpdatePanel = host.Child = UpdatePanel(u);
        else _updateFlyout.Hide();
    }

    /// <summary>「更新があります」の中身: 版・大きさ・変更内容へのリンク・進み具合・ボタン。</summary>
    private StackPanel UpdatePanel(AvailableUpdate u)
    {
        static TextBlock Small(string text, IBrush color, double top) => new() { Text = text, FontSize = 11.5, Foreground = color, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0) };
        var size = AppUpdater.FormatSize(u.Size);
        var notes = Palette.LinkButton(L("変更内容を見る (GitHub の Release)"), () => _ = OpenUrlAsync(u.ReleasePage), u.ReleasePage);
        (notes.HorizontalAlignment, notes.Margin) = (HorizontalAlignment.Left, new Thickness(-6, 6, 0, 0));
        var root = new StackPanel
        {
            Children =
            {
                Palette.Label(L($"Edamichi {u.Version} があります"), 15, Palette.Text, FontWeight.SemiBold),
                Small(L($"いまの版: {AppUpdater.CurrentVersion}") + (size.Length > 0 ? L($" ・ ダウンロード: {size}") : ""), Palette.TextDim, 3),
                notes,
                Small(L("更新すると Edamichi を閉じて新しい版に入れ替え、起動し直します。開いているタブは起動し直したあとに開き直します。"), Palette.TextDim, 8),
            },
        };
        int progress = _updates.Progress;
        if (progress >= 0)
        {
            root.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = progress, Height = 6, Margin = new Thickness(0, 12, 0, 0) });
            root.Children.Add(Small(progress >= 100 ? L("ダウンロードしました。再起動しています…") : L($"ダウンロード中… {progress}%"), Palette.TextDim, 4));
        }
        if (_updates.Error is { } error) root.Children.Add(Small(error, Palette.StDeleted, 10));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (progress < 0)
        {
            var skip = Palette.LinkButton(L("この版はスキップ"), _updates.Skip, L("この版は知らせません (もっと新しい版が出たら知らせます)。設定の「今すぐ確認」からはいつでも更新できます"));
            (skip.VerticalAlignment, skip.Margin) = (VerticalAlignment.Center, new Thickness(-6, 0, 0, 0));
            DockPanel.SetDock(skip, Dock.Left);
            row.Children.Add(skip);
            var later = new Button { Content = L("あとで") };
            later.Click += (_, _) => _updateFlyout?.Hide();
            var install = new Button { Content = L("更新して再起動"), Classes = { "accent" } };
            install.Click += async (_, _) => await InstallUpdateAsync();
            buttons.Children.Add(later);
            buttons.Children.Add(install);
        }
        else if (progress < 100)
        {
            var cancel = new Button { Content = L("キャンセル") };
            cancel.Click += (_, _) => _updates.CancelDownload();
            buttons.Children.Add(cancel);
        }
        row.Children.Add(buttons);
        root.Children.Add(row);
        return root;
    }

    private async Task InstallUpdateAsync()
    {
        if (await _updates.DownloadAndScheduleAsync(ReadyToCloseAsync)) await CloseForUpdateAsync();
    }

    private bool _confirmingClose;

    /// <summary>閉じてよいか: 適用していない変更のある .gitignore のエディタを、1 つずつ確かめる。</summary>
    private async Task<bool> ConfirmEditorsAsync()
    {
        if (_confirmingClose) return false;
        _confirmingClose = true;
        try
        {
            foreach (var editor in OwnedWindows.OfType<GitIgnoreWindow>().ToList())
                if (!await editor.ConfirmCloseAsync()) return false;
            return true;
        }
        finally { _confirmingClose = false; }
    }

    private void CloseConfirmed()
    {
        foreach (var editor in OwnedWindows.OfType<GitIgnoreWindow>()) editor.AllowClose();
        Close();
    }

    /// <summary>エディタの確認で閉じるのが止まったとき: 確認してから、本体も閉じる。</summary>
    internal async Task CloseAfterConfirmAsync()
    {
        if (await ConfirmEditorsAsync()) CloseConfirmed();
    }

    /// <summary>
    /// 更新の適用を頼む前に、閉じられる状態にする。頼んだあとは、更新のプログラムが終了を待つのは 60 秒だけなので、
    /// 確認や git の操作で待たせない。
    /// </summary>
    internal async Task<bool> ReadyToCloseAsync()
    {
        while (_tabs.Any(t => t.View?.IsBusy == true)) await Task.Delay(50);   // git の操作の途中で終わらない
        return await ConfirmEditorsAsync();
    }

    /// <summary>Edamichi を閉じる (タブの保存などは、ふだんの終了と同じ)。閉じたあと Velopack が入れ替えて起動し直す。テストでは閉じない (偽の更新)。</summary>
    private async Task CloseForUpdateAsync()
    {
        if (AppEnv.TestMode) return;
        while (_tabs.Any(t => t.View?.IsBusy == true)) await Task.Delay(50);   // git の操作の途中で終わらない
        await Task.Delay(300);
        CloseConfirmed();   // エディタの確認は ReadyToCloseAsync で済んでいる
    }
}
