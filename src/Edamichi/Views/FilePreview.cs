using System.Diagnostics;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markdig;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Edamichi.Views;

/// <summary>
/// ファイルの見た目のプレビュー (差分ではなく、そのファイルそのものを表示する)。
/// Markdown は GitHub に近い見た目に変換し (変換は手元で行い、内容をどこにも送らない)、HTML・SVG はブラウザ (WebView2) で、画像はそのまま表示する。
/// 相対パスの画像・CSS などは、同じ時点 (作業フォルダ / コミット) のファイルから読み込む。
/// 安全のため、HTML の中のスクリプトは実行しない。
/// </summary>
public sealed class FilePreview : UserControl
{
    public enum Kind { None, Markdown, Html, Svg, Image }

    /// <summary>プレビューできる種類 (できなければ None)。</summary>
    public static Kind KindOf(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".md" or ".markdown" or ".mdown" or ".mkd" => Kind.Markdown,
        ".html" or ".htm" or ".xhtml" => Kind.Html,
        ".svg" => Kind.Svg,
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico" or ".webp" or ".tif" or ".tiff" => Kind.Image,
        _ => Kind.None,
    };

    public static bool CanPreview(string path) => KindOf(path) != Kind.None;

    /// <summary>プレビュー用の仮のホスト名 (リポジトリのファイルをこの名前で WebView2 に渡す。外には出ない)。</summary>
    private const string Host = "edamichi.preview";
    private const string Origin = "https://" + Host + "/";
    private const string PagePath = "__edamichi_page__";

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().UseEmojiAndSmiley().Build();

    private readonly Grid _root = new();
    private readonly Border _imageHost = new() { Padding = new Thickness(16) };
    // 大きい画像は枠に収まるように縮める (小さい画像は拡大しない)
    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _message = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24), TextAlignment = TextAlignment.Center };
    private WebView2? _web;
    private Task? _init;
    private bool _webFailed;

    /// <summary>相対パスのファイルを読む (リポジトリのルートからのパス → 中身。なければ null)。</summary>
    private Func<string, Task<byte[]?>>? _load;
    private string? _page;
    private bool _hidden;

    public FilePreview()
    {
        Content = _root;
        _imageHost.Child = _image;
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _imageHost.Visibility = Visibility.Collapsed;
        _root.Children.Add(_imageHost);
        _message.SetResourceReference(TextBlock.ForegroundProperty, "TextDim");
        _message.Visibility = Visibility.Collapsed;
        _root.Children.Add(_message);
        SetResourceReference(BackgroundProperty, "Bg0");
    }

    /// <summary>画像の大きさなど (画面の上に出す短い説明)。</summary>
    public string Info { get; private set; } = "";

    /// <summary>
    /// ファイルを表示する。path はリポジトリのルートからのパス ("/" 区切り)、bytes はその中身、
    /// load は同じ時点のほかのファイル (相対パスの画像など) を読む関数。
    /// </summary>
    public async Task ShowAsync(string path, byte[] bytes, Func<string, Task<byte[]?>> load)
    {
        _load = load;
        Info = "";
        var kind = KindOf(path);
        if (kind == Kind.Image)
        {
            HideWeb();
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(bytes);
                bmp.EndInit();
                bmp.Freeze();
                _image.Source = bmp;
                Info = $"{bmp.PixelWidth} × {bmp.PixelHeight}";
                _message.Visibility = Visibility.Collapsed;
                _imageHost.Visibility = Visibility.Visible;
            }
            catch { ShowMessage(L("画像を読み込めませんでした")); }
            return;
        }

        _imageHost.Visibility = Visibility.Collapsed;
        var dir = path.Contains('/') ? path[..(path.LastIndexOf('/') + 1)] : "";
        var baseHref = Origin + Escape(dir);
        bool dark = App.IsDark;
        string? target = null;   // 表示するページの URL
        switch (kind)
        {
            case Kind.Markdown:
            {
                var (text, _) = FileBrowser.Decode(bytes);
                var body = Markdown.ToHtml(text, Pipeline);
                _page = InsertBase(MarkdownHtml.Page("<div class=\"markdown-body solo\">" + body + "</div>", dark), baseHref);
                target = Origin + PagePath;
                break;
            }
            case Kind.Svg:
                _page = "<!doctype html><html><head><meta charset=\"utf-8\"><base href=\"" + baseHref + "\"><style>"
                        + "html,body{margin:0;height:100%}body{display:flex;align-items:center;justify-content:center;"
                        + "background:" + (dark ? "#1e1f22" : "#ffffff") + "}"
                        + "img{max-width:calc(100% - 32px);max-height:calc(100% - 32px)}</style></head><body>"
                        + "<img src=\"" + WebUtility.HtmlEncode(Escape(path[dir.Length..])) + "\"></body></html>";
                target = Origin + PagePath;
                break;
            case Kind.Html:
                _page = null;
                target = Origin + Escape(path);   // ファイルそのものを開く (相対パスのリンク・CSS がそのまま使える)
                break;
            default:
                ShowMessage(L("この種類のファイルはプレビューできません"));
                return;
        }

        if (!await EnsureWebAsync())
        {
            ShowMessage(L("プレビューに必要な Microsoft Edge WebView2 ランタイムが見つかりません。\n(Windows 11 には標準で入っています)"));
            return;
        }
        _message.Visibility = Visibility.Collapsed;
        _web!.Visibility = _hidden ? Visibility.Hidden : Visibility.Visible;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnDone(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(true);
        _web.CoreWebView2.NavigationCompleted += OnDone;
        try
        {
            _web.CoreWebView2.Navigate(target);
            await Task.WhenAny(done.Task, Task.Delay(5000));
        }
        finally { _web.CoreWebView2.NavigationCompleted -= OnDone; }
    }

    public void Clear()
    {
        _load = null;
        _page = null;
        _image.Source = null;
        _imageHost.Visibility = Visibility.Collapsed;
        _message.Visibility = Visibility.Collapsed;
        HideWeb();
    }

    /// <summary>ポップアップを開いている間は隠す (WebView2 はほかの要素より手前に描かれるため)。</summary>
    public void SetWebHidden(bool hidden)
    {
        _hidden = hidden;
        if (_web != null && _web.Visibility != Visibility.Collapsed) _web.Visibility = hidden ? Visibility.Hidden : Visibility.Visible;
    }

    private void HideWeb()
    {
        if (_web == null) return;
        _web.Visibility = Visibility.Collapsed;
        try { _web.CoreWebView2?.Navigate("about:blank"); } catch { }
    }

    private void ShowMessage(string text)
    {
        HideWeb();
        _imageHost.Visibility = Visibility.Collapsed;
        _message.Text = text;
        _message.Visibility = Visibility.Visible;
    }

    private static string Escape(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private static string InsertBase(string html, string baseHref) =>
        html.Replace("<head>", "<head><base href=\"" + WebUtility.HtmlEncode(baseHref) + "\">"
            + "<style>.markdown-body img{max-width:100%;height:auto;box-sizing:content-box}</style>");

    private Task<bool> EnsureWebAsync()
    {
        if (_webFailed) return Task.FromResult(false);
        if (_web?.CoreWebView2 != null) return Task.FromResult(true);
        return InitWebAsync();
    }

    private async Task<bool> InitWebAsync()
    {
        try
        {
            if (_web == null)
            {
                _web = new WebView2();
                var bg = (Application.Current.TryFindResource("C.Bg0") as Color?) ?? Colors.Black;
                _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.A, bg.R, bg.G, bg.B);
                _root.Children.Insert(0, _web);
            }
            _init ??= _web.EnsureCoreWebView2Async(await MarkdownView.SharedEnvironmentAsync());
            await _init;
            var core = _web.CoreWebView2;
            core.Settings.IsScriptEnabled = false;            // リポジトリの HTML のスクリプトは実行しない
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnResourceRequested;
            core.NavigationStarting += OnNavigationStarting;
            core.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
            return true;
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _webFailed = true;
            return false;
        }
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        var uri = e.Uri ?? "";
        if (uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase) || uri.StartsWith("about:", StringComparison.Ordinal) || uri.StartsWith("data:", StringComparison.Ordinal)) return;
        // ほかのサイトへのリンクは既定のブラウザで開く
        e.Cancel = true;
        OpenExternal(uri);
    }

    private static void OpenExternal(string uri)
    {
        if (!uri.StartsWith("https://", StringComparison.Ordinal) && !uri.StartsWith("http://", StringComparison.Ordinal)) return;
        if (uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    private async void OnResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var core = _web?.CoreWebView2;
        if (core == null) return;
        var deferral = e.GetDeferral();
        try
        {
            var path = Uri.UnescapeDataString(new Uri(e.Request.Uri).AbsolutePath.TrimStart('/'));
            byte[]? bytes;
            string mime;
            if (path == "favicon.ico") { e.Response = (await MarkdownView.SharedEnvironmentAsync()).CreateWebResourceResponse(null, 404, "Not Found", ""); return; }
            if (path == PagePath && _page != null) { bytes = Encoding.UTF8.GetBytes(_page); mime = "text/html; charset=utf-8"; }
            else
            {
                bytes = _load != null && !path.Contains("..") ? await _load(path) : null;
                mime = MimeOf(path);
            }
            var env = await MarkdownView.SharedEnvironmentAsync();
            e.Response = bytes == null
                ? env.CreateWebResourceResponse(null, 404, "Not Found", "")
                : env.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK", "Content-Type: " + mime);
        }
        catch { }
        finally { deferral.Complete(); }
    }

    public static string MimeOf(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html",
        ".xhtml" => "application/xhtml+xml",
        ".css" => "text/css",
        ".js" or ".mjs" => "text/javascript",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".json" => "application/json",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".md" or ".markdown" or ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };
}
