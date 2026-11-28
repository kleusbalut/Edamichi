using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Edamichi.Views;

/// <summary>
/// GitHub と同じ見た目で Markdown (HTML) を表示する枠 (Windows 標準の Edge WebView2)。
/// リンクは既定のブラウザで開き、ページ内の「編集」などは edamichi: リンクとして受け取る。
/// </summary>
public sealed class MarkdownView : UserControl
{
    private static Task<CoreWebView2Environment>? s_env;
    private readonly WebView2 _web = new();
    private Task? _init;
    private TaskCompletionSource<bool>? _navDone;

    public MarkdownView()
    {
        var bg = (Application.Current.TryFindResource("C.Bg0") as Color?) ?? Colors.Black;
        _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.A, bg.R, bg.G, bg.B);
        Content = _web;
    }

    /// <summary>ページ内の edamichi:xxx リンクが押された (xxx を渡す)。</summary>
    public event Action<string>? CommandRequested;

    public WebView2 Web => _web;

    private Task EnsureAsync() => _init ??= InitAsync();

    /// <summary>アプリの WebView2 で共通の環境 (作業用フォルダは %LOCALAPPDATA%\Edamichi\WebView2。exe の横にフォルダを作らない)。</summary>
    public static Task<CoreWebView2Environment> SharedEnvironmentAsync() =>
        s_env ??= CoreWebView2Environment.CreateAsync(null,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Edamichi", "WebView2"));

    private async Task InitAsync()
    {
        // 作業用フォルダは %LOCALAPPDATA%\Edamichi\WebView2 (exe の横にフォルダを作らない)
        await _web.EnsureCoreWebView2Async(await SharedEnvironmentAsync());
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.NavigationStarting += OnNavigationStarting;
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
        core.NavigationCompleted += (_, _) => _navDone?.TrySetResult(true);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        var uri = e.Uri ?? "";
        if (uri.StartsWith("data:") || uri.StartsWith("about:")) return; // 自分で表示したページ
        e.Cancel = true;
        if (uri.StartsWith("edamichi:")) CommandRequested?.Invoke(uri["edamichi:".Length..]);
        else OpenExternal(uri);
    }

    private static void OpenExternal(string uri)
    {
        if (!uri.StartsWith("https://") && !uri.StartsWith("http://")) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    /// <summary>HTML を表示して、表示が終わるまで待つ。keepScroll = 読み直しでもスクロール位置を保つ (自動更新など)。</summary>
    public async Task ShowAsync(string html, bool keepScroll = false)
    {
        try
        {
            await EnsureAsync();
            string? y = null;
            if (keepScroll && _web.CoreWebView2 != null)
                try { y = await _web.ExecuteScriptAsync("window.scrollY"); } catch { }
            _navDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _web.NavigateToString(html);
            await Task.WhenAny(_navDone.Task, Task.Delay(5000));
            if (y != null && double.TryParse(y, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var top) && top > 0)
                try { await _web.ExecuteScriptAsync($"window.scrollTo(0, {top.ToString(System.Globalization.CultureInfo.InvariantCulture)})"); } catch { }
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // WebView2 がない環境: 原文の表示にとどめる
            Content = new TextBlock
            {
                Text = L("表示に必要な Microsoft Edge WebView2 ランタイムが見つかりません。\n(Windows 11 には標準で入っています)"),
                Foreground = (Brush)FindResource("TextDim"),
                Margin = new Thickness(16),
                TextWrapping = TextWrapping.Wrap,
            };
        }
    }
}
