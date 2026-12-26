using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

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
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        if (OperatingSystem.IsMacOS()) MacIntegration.OpenActivatedFolders(this);
        base.OnFrameworkInitializationCompleted();
    }
}
