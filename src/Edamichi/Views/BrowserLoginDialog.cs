using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// ブラウザでのログイン (ターミナルなし)。ワンタイムコードを大きく表示してクリップボードにコピーし、
/// ブラウザで認証ページ (…/login/device) を開く。ブラウザで承認されると自動で閉じる。
/// </summary>
public static class BrowserLoginDialog
{
    /// <summary>テスト用: コードが出たところでダイアログを表示せずに渡す。</summary>
    public static Action<Window>? TestHook { get; set; }

    /// <summary>ログインしたアカウント名を返す (キャンセル・失敗は null)。</summary>
    public static async Task<string?> ShowAsync(Window? owner, string workDir, string host)
    {
        var d = new PromptDialog(owner, L("GitHub にログイン"), L("閉じる"), width: 520);
        d.OkButton.Visibility = Visibility.Collapsed;   // 終わると自動で閉じる。途中でやめるときは「キャンセル」
        d.AddText(L($"{host} にブラウザでログインします。ターミナルは使いません。"), dim: true);

        var steps = d.AddText("", dim: true);
        steps.Text = L("1. 下のコードをコピーしました (ブラウザが開きます)\n2. ブラウザのページにコードを貼り付けて「Continue」\n3. 「Authorize」を押すと、ここに戻ってログインが終わります");
        steps.LineHeight = 20;

        var code = new TextBlock
        {
            Text = L("・・・・-・・・・"),
            FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            FontSize = 30,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = (Brush)Application.Current.FindResource("Text"),
        };
        var codeBox = new Border
        {
            Background = (Brush)Application.Current.FindResource("Bg0"),
            BorderBrush = (Brush)Application.Current.FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 4, 0, 10),
            Child = code,
        };
        d.AddElement(codeBox);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) };
        var copy = new Button { Content = L("コードをコピー"), Style = (Style)Application.Current.FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
        var open = new Button { Content = L("ブラウザを開く"), Style = (Style)Application.Current.FindResource("AccentButton"), Padding = new Thickness(14, 4, 14, 4), IsEnabled = false };
        buttons.Children.Add(copy);
        buttons.Children.Add(open);
        d.AddElement(buttons);

        var status = d.AddText(L("GitHub CLI (gh) を準備しています…"), dim: true);
        status.HorizontalAlignment = HorizontalAlignment.Center;
        CopyMenu.AttachText(status);

        string? codeText = null, url = null;
        void OpenBrowser()
        {
            if (url == null || App.TestMode) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
        }
        copy.Click += (_, _) => { if (codeText != null) { CopyMenu.Copy(codeText); copy.Content = L("✓ コピーしました"); } };
        open.Click += (_, _) => OpenBrowser();

        using var cts = new CancellationTokenSource();
        var codeShown = new TaskCompletionSource();
        var login = new GhLogin();
        login.CodeReady += (c, u) => d.Dispatcher.BeginInvoke(() =>
        {
            codeText = c;
            url = u;
            code.Text = c;
            copy.IsEnabled = open.IsEnabled = true;
            if (!App.TestMode) CopyMenu.Copy(c);
            status.Text = L("ブラウザでの認証を待っています…  (") + u + ")";
            OpenBrowser();
            codeShown.TrySetResult();
        });
        string? user = null;
        var run = login.RunAsync(workDir, host, cts.Token);
        _ = run.ContinueWith(t => d.Dispatcher.BeginInvoke(async () =>
        {
            var (ok, u, output) = t.Result;
            if (ok)
            {
                user = u ?? "";
                status.Text = u != null ? L($"✓ {u} でログインしました") : L("✓ ログインしました");
                status.Foreground = (Brush)Application.Current.FindResource("St.Added");
                await Task.Delay(900);
                if (d.IsVisible) d.DialogResult = true;
            }
            else if (!cts.IsCancellationRequested)
            {
                status.Text = L("✗ ログインできませんでした: ") + FirstLine(output);
                status.Foreground = (Brush)Application.Current.FindResource("St.Deleted");
                d.OkButton.Visibility = Visibility.Visible;
            }
        }), TaskScheduler.Default);

        if (TestHook is { } hook)
        {
            TestHook = null;
            await Task.WhenAny(codeShown.Task, Task.Delay(5000));
            hook(d);
            if (App.TestRunDialog) { await run; await Task.Delay(100); return user; }
            cts.Cancel();
            return null;
        }
        d.ShowDialog();
        if (!run.IsCompleted) cts.Cancel();   // キャンセル・閉じた: gh を止める
        try { await run; } catch { }
        return user is { Length: > 0 } ? user : null;
    }

    private static string FirstLine(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => !l.StartsWith('!')) ?? s;
}
