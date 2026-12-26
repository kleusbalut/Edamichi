using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Edamichi.Updates;

namespace Edamichi.Linux;

/// <summary>macOS だけで要る処理 (メニューバー・Dock からのフォルダ・PATH)。IsMac のほかは、ほかの OS では呼ばない。</summary>
public static class MacIntegration
{
    public static readonly bool IsMac = OperatingSystem.IsMacOS();

    /// <summary>
    /// Finder や Dock から起動したアプリの PATH には /usr/bin などしかなく、Homebrew の git・git-lfs・Git Credential Manager・gh が
    /// 見つからない。よくある置き場所を PATH の先頭に足す (すでに入っているもの = ターミナルから起動したときなどは、順番も変えない)。
    /// </summary>
    public static string AddToolPaths(string? path, Func<string, bool> exists)
    {
        var current = (path ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries);
        var add = new[] { "/opt/homebrew/bin", "/opt/homebrew/sbin", "/usr/local/bin" }.Where(d => !current.Contains(d) && exists(d));
        return string.Join(':', add.Concat(current));
    }

    /// <summary>アプリのメニュー (「Edamichi」)。設定しないと Avalonia の「About Avalonia」が出る。隠す・終了などは Avalonia が足す。</summary>
    public static void SetAppMenu(Application app)
    {
        var about = new NativeMenuItem(L("Edamichi について"));
        about.Click += async (_, _) =>
        {
            if (Window(app) is { } w && !HasDialog(w))
                await Views.Dialog.ShowMessageAsync(w, "Edamichi", $"Edamichi {AppUpdater.CurrentVersion}\n{AppUpdater.RepoUrl}");
        };
        NativeMenu.SetMenu(app, new NativeMenu { about });
    }

    /// <summary>Dock のアイコンや Finder の「このアプリケーションで開く」で渡されたフォルダを開く。</summary>
    public static void OpenActivatedFolders(Application app)
    {
        if (app.TryGetFeature<IActivatableLifetime>() is not { } lifetime) return;
        lifetime.Activated += async (_, e) =>
        {
            if (e is FileActivatedEventArgs f && f.Files.FirstOrDefault()?.TryGetLocalPath() is { } path && Window(app) is { } w)
                await w.OpenFromOsAsync(path);
        };
    }

    /// <summary>ダイアログを開いているか。並べて使うウィンドウ (.gitignore のエディタ) は数えない。</summary>
    private static bool HasDialog(Window owner) => owner.OwnedWindows.OfType<Views.Dialog>().Any();

    /// <summary>
    /// git が使う形のパス。Finder やファイルの選択画面は「が」を「か」と濁点に分けた形 (NFD) で返すことがあるが、
    /// macOS の git は合わせた形 (NFC) で扱う (core.precomposeunicode)。ほかの OS の git は名前をそのまま比べるので、変えない。
    /// </summary>
    public static string GitPath(string path, bool mac) => mac ? path.Normalize(NormalizationForm.FormC) : path;

    /// <summary>メニューの項目。ダイアログを開いている間は何もしない。</summary>
    public static NativeMenuItem Item(Window owner, string header, Func<Task> action, Key key = Key.None, bool shift = false)
    {
        var item = new NativeMenuItem(header);
        if (key != Key.None) item.Gesture = new KeyGesture(key, shift ? KeyModifiers.Meta | KeyModifiers.Shift : KeyModifiers.Meta);
        item.Click += async (_, _) => { if (!HasDialog(owner)) await action(); };
        return item;
    }

    private static MainWindow? Window(Application app) =>
        (app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;
}
