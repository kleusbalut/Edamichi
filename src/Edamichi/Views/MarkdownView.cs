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

    /// <summary>
    /// 表示中にマウスの戻る/進むボタン・Alt+←/→ などが押された (-1 = 戻る、+1 = 進む)。
    /// 表示は毎回 NavigateToString で入れ替えているため、WebView2 自身の履歴では戻らせず、表示する側に任せる。
    /// </summary>
    public event Action<int>? HistoryRequested;

    /// <summary>
    /// ページ内の edamichi:xxx リンク (アカウント名・ラベルなど) に対応する GitHub のページのアドレスを返す (xxx を受け取る。なければ null)。
    /// 右クリックの「リンクのアドレスをコピー」「ブラウザで開く」に使う (edamichi:xxx のままコピーされないように)。
    /// </summary>
    public Func<string, string?>? LinkUrlResolver { get; set; }

    /// <summary>
    /// ページ内で戻る/進むの操作を受け取り、edamichi:nav:back / edamichi:nav:forward として知らせるスクリプト
    /// (WebView2 の中の操作は WPF には届かないため)。WebView2 の既定の動作は止める。
    /// </summary>
    private const string HistoryScript = """
        (function () {
          function go(d) { location.href = 'edamichi:nav:' + d; }
          window.addEventListener('mouseup', function (e) {
            if (e.button === 3) { e.preventDefault(); go('back'); }
            else if (e.button === 4) { e.preventDefault(); go('forward'); }
          }, true);
          window.addEventListener('mousedown', function (e) { if (e.button === 3 || e.button === 4) e.preventDefault(); }, true);
          window.addEventListener('keydown', function (e) {
            var back = e.key === 'BrowserBack' || (e.altKey && !e.ctrlKey && !e.shiftKey && e.key === 'ArrowLeft');
            var fwd = e.key === 'BrowserForward' || (e.altKey && !e.ctrlKey && !e.shiftKey && e.key === 'ArrowRight');
            if (back || fwd) { e.preventDefault(); go(back ? 'back' : 'forward'); }
          }, true);
        })();
        """;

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
        core.ContextMenuRequested += OnContextMenuRequested;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(HistoryScript);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        var uri = e.Uri ?? "";
        // WebView2 自身の履歴での移動 (戻る/進む) は止める: 前に表示した HTML だけが戻り、
        // 一覧の選択などアプリ側の状態と食い違うため。戻る/進むはスクリプトから HistoryRequested で知らせる
        if (e.NavigationKind == CoreWebView2NavigationKind.BackOrForward) { e.Cancel = true; return; }
        if (uri.StartsWith("data:", StringComparison.Ordinal) || uri.StartsWith("about:", StringComparison.Ordinal)) return; // 自分で表示したページ
        e.Cancel = true;
        if (uri == "edamichi:nav:back") HistoryRequested?.Invoke(-1);
        else if (uri == "edamichi:nav:forward") HistoryRequested?.Invoke(1);
        else if (uri.StartsWith("edamichi:", StringComparison.Ordinal)) CommandRequested?.Invoke(uri["edamichi:".Length..]);
        else OpenExternal(uri);
    }

    /// <summary>リンクのアドレス (edamichi:xxx は GitHub のページのアドレスにする)。GitHub のページがないリンクは null。</summary>
    public string? WebUrlOf(string uri) =>
        uri.StartsWith("https://", StringComparison.Ordinal) || uri.StartsWith("http://", StringComparison.Ordinal) ? uri
        : uri.StartsWith("edamichi:", StringComparison.Ordinal) ? LinkUrlResolver?.Invoke(uri["edamichi:".Length..])
        : null;

    /// <summary>
    /// リンクの右クリックのメニュー: WebView2 の既定のリンクの項目 (新しいウィンドウで開く・アドレスのコピーなど) を、
    /// 「ブラウザで開く」「リンクのアドレスをコピー」(GitHub のページのアドレス) に置き換える。
    /// </summary>
    private void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var target = e.ContextMenuTarget;
        if (!target.HasLinkUri) return;
        var items = e.MenuItems;
        var linkItems = new[] { "openLinkInNewWindow", "copyLinkLocation", "saveLinkAs", "copyLinkToHighlight" };
        for (int i = items.Count - 1; i >= 0; i--)
            if (linkItems.Contains(items[i].Name)) items.RemoveAt(i);
        // 区切り線が先頭・連続にならないようにする
        for (int i = items.Count - 1; i >= 0; i--)
            if (items[i].Kind == CoreWebView2ContextMenuItemKind.Separator &&
                (i == 0 || i == items.Count - 1 || items[i - 1].Kind == CoreWebView2ContextMenuItemKind.Separator))
                items.RemoveAt(i);
        if (WebUrlOf(target.LinkUri) is not { } url) return;
        var env = _web.CoreWebView2.Environment;
        var open = env.CreateContextMenuItem(L("ブラウザで開く"), null, CoreWebView2ContextMenuItemKind.Command);
        open.CustomItemSelected += (_, _) => Dispatcher.BeginInvoke(() => OpenExternal(url));
        var copy = env.CreateContextMenuItem(L("リンクのアドレスをコピー"), null, CoreWebView2ContextMenuItemKind.Command);
        copy.CustomItemSelected += (_, _) => Dispatcher.BeginInvoke(() => CopyMenu.Copy(url));
        int at = 0;
        items.Insert(at++, open);
        items.Insert(at++, copy);
        if (items.Count > at) items.Insert(at, env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
    }

    private static void OpenExternal(string uri)
    {
        if (!uri.StartsWith("https://", StringComparison.Ordinal) && !uri.StartsWith("http://", StringComparison.Ordinal)) return;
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
