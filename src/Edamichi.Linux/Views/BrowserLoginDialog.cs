using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.Git;

namespace Edamichi.Linux.Views;

/// <summary>
/// ブラウザでのログイン (ターミナルなし)。ワンタイムコードを大きく表示してクリップボードにコピーし、
/// ブラウザで認証ページ (…/login/device) を開く。ブラウザで承認されると自動で閉じる。
/// </summary>
public static class BrowserLoginDialog
{
    public static async Task ShowAsync(Window owner, string workDir, string host)
    {
        var d = new Dialog(L("GitHub にログイン"), L("閉じる"), 520);
        d.OkButton.IsVisible = false;   // 終わると自動で閉じる。途中でやめるときは「キャンセル」
        d.AddText(L($"{host} にブラウザでログインします。ターミナルは使いません。"), dim: true);
        d.AddText(L("1. 下のコードをコピーしました (ブラウザが開きます)\n2. ブラウザのページにコードを貼り付けて「Continue」\n3. 「Authorize」を押すと、ここに戻ってログインが終わります"), dim: true).LineHeight = 20;
        var code = new SelectableTextBlock { Text = L("・・・・-・・・・"), FontFamily = Palette.MonoFont, FontSize = 30, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Palette.Text };
        d.AddBox(code);

        string? address = null;
        Button copy = new() { Content = L("コードをコピー"), IsEnabled = false }, open = new() { Content = L("ブラウザを開く"), IsEnabled = false, Classes = { "accent" } };
        async Task CopyAsync() { if (address != null && d.Clipboard is { } cb) await cb.SetTextAsync(code.Text); }
        copy.Click += async (_, _) => { await CopyAsync(); copy.Content = L("✓ コピーしました"); };
        open.Click += async (_, _) => { if (address != null) await MainWindow.OpenUrlAsync(d, address); };
        d.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12), Children = { copy, open } });
        var status = d.Add(new SelectableTextBlock { Text = L("GitHub CLI (gh) を準備しています…"), TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Palette.TextDim, Margin = new Thickness(0, 0, 0, 8) });

        using var cts = new CancellationTokenSource();
        var login = new GhLogin();
        // gh の出力を読むスレッドから呼ばれる
        login.CodeReady += (c, url) => Dispatcher.UIThread.Post(async () =>
        {
            (code.Text, address) = (c, url);
            copy.IsEnabled = open.IsEnabled = true;
            status.Text = L("ブラウザでの認証を待っています…  (") + url + ")";
            await CopyAsync();
            await MainWindow.OpenUrlAsync(d, url);
        });
        var run = login.RunAsync(workDir, host, cts.Token);
        d.Opened += async (_, _) =>
        {
            var (ok, user, output) = await run;
            if (ok)
            {
                (status.Text, status.Foreground) = (user != null ? L($"✓ {user} でログインしました") : L("✓ ログインしました"), Palette.StAdded);
                await Task.Delay(900);
                if (d.IsVisible) d.Close(true);
            }
            else if (!cts.IsCancellationRequested)
            {
                var reason = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => !l.StartsWith('!')) ?? output;
                (status.Text, status.Foreground) = (L("✗ ログインできませんでした: ") + reason, Palette.StDeleted);
            }
        };
        await d.ShowAsync(owner);
        if (!run.IsCompleted) cts.Cancel();   // 途中で閉じた: gh を止める
        await run;
    }
}
