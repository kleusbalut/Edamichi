using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>アプリ全体: Fluent テーマ を Windows 版の配色に寄せ、メインウィンドウを開く。</summary>
public sealed class LinuxApp : Application
{
    public override void Initialize()
    {
        Name = "Edamichi";   // macOS のメニューバーに出る名前
        if (OperatingSystem.IsMacOS()) MacIntegration.SetAppMenu(this);
        ApplyTheme();
    }

    /// <summary>Palette.Light に合わせて、部品の配色を作り直す (起動時と、設定でテーマを変えたとき)。</summary>
    public void ApplyTheme()
    {
        RequestedThemeVariant = Palette.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        Styles.Clear();
        Styles.Add(new FluentTheme());
        // メニューやツールチップ (ウィンドウの外に出るので、ウィンドウの字体を引き継がない) も同じ字体に
        Resources["ContentControlThemeFontFamily"] = Palette.UiFont;
        // Fluent の強調色・背景を Windows 版の色に
        Resources["SystemAccentColor"] = Palette.CAccent;
        Resources["SystemAccentColorLight1"] = Color.Parse(Palette.Light ? "#4C86E4" : "#5A93EE");
        Resources["SystemAccentColorDark1"] = Color.Parse(Palette.Light ? "#2459B3" : "#2F6AD0");
        Resources["SystemRegionColor"] = Palette.CBg0;

        // 一覧の行: 余白なし (行の中身で決める)・選択中は Windows 版と同じ色
        Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(Layoutable.MinHeightProperty, 0d),
            },
        });
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":pointerover").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Palette.Hover) },
        });
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":selected").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Palette.Select) },
        });
        // ツールバーのボタン: 使えないときは枠を出さずに薄く
        Styles.Add(new Style(x => x.OfType<Button>().Class("tool").Class(":disabled").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) },
        });
        Styles.Add(new Style(x => x.OfType<Button>().Class("tool").Class(":disabled"))
        {
            Setters = { new Setter(Visual.OpacityProperty, 0.4) },
        });
        // 差分の行: 行に背景の色があるので、選択は上に半透明の色を重ねて示す
        Styles.Add(new Style(x => x.OfType<Border>().Class("linesel"))
        {
            Setters = { new Setter(Visual.IsVisibleProperty, false) },
        });
        Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":selected").Descendant().OfType<Border>().Class("linesel"))
        {
            Setters = { new Setter(Visual.IsVisibleProperty, true) },
        });
        Styles.Add(new Style(x => x.OfType<ListBox>())
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent) },
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += OnUnhandled;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        if (OperatingSystem.IsMacOS()) MacIntegration.OpenActivatedFolders(this);
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>テスト用: 予期しないエラーを知らせるダイアログの親 (画面のないテストには ApplicationLifetime がない)。</summary>
    internal static Window? ErrorOwner { get; set; }
    /// <summary>エラーのダイアログを閉じてから、同じエラーを知らせない時間 (テストで変える)。</summary>
    internal static TimeSpan ErrorQuietTime { get; set; } = TimeSpan.FromSeconds(30);
    private bool _showingError;
    /// <summary>知らせたエラー (型とスタック) と、次に知らせてよい時刻。</summary>
    private readonly Dictionary<string, DateTime> _quietUntil = new();

    /// <summary>予期しないエラー: 記録して知らせ、アプリは続ける (Windows 版の App.OnUnhandled に相当)。自動テストでは、見逃さないように隠さない。</summary>
    private async void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (AppEnv.TestMode) return;
        e.Handled = true;
        var error = e.Exception;
        // Avalonia は一度見た例外に印 (ただの object のキー) を付け、同じものが 2 回目に届くと、ここを呼ばずに落とす (1 つの Task を 2 か所で待っていると起きる)
        foreach (var mark in error.Data.Keys.Cast<object>().Where(k => k.GetType() == typeof(object)).ToList()) error.Data.Remove(mark);
        Console.Error.WriteLine(error);
        // 閉じたばかりのエラーは、知らせず記録もしない: 閉じるとウィンドウに戻って読み直すので、それが失敗し続けると終わらない
        var key = error.GetType() + "\n" + error.StackTrace;
        if (_quietUntil.TryGetValue(key, out var until) && DateTime.UtcNow < until) return;
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.AppendAllText(Path.Combine(Settings.Dir, "error.log"), DateTime.Now + " " + error + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(ex); }

        var owner = ErrorOwner ?? (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (_showingError || owner is not { IsVisible: true }) return;
        _showingError = true;
        _quietUntil[key] = DateTime.MaxValue;   // 表示している間
        try { await Dialog.ShowMessageAsync(owner, L("予期しないエラー"), error.Message, error.ToString()); }
        catch (Exception ex) { Console.Error.WriteLine(ex); }   // 投げ直すと、またここに来て終わらなくなる
        finally { _showingError = false; _quietUntil[key] = DateTime.UtcNow + ErrorQuietTime; }
    }
}
