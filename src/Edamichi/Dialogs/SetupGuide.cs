using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Edamichi.Dialogs;

/// <summary>Edamichi が使う外部ツール 1 つ分の確認結果。</summary>
public sealed record ToolCheck(string Id, string Name, bool Required, string Purpose, string Winget, string Url, string? FoundPath)
{
    public bool Found => FoundPath != null;
}

/// <summary>
/// 動作に必要なもの (git・GitHub CLI・WebView2 ランタイム) がインストールされているかを確認する。
/// PATH にないが既定のインストール先にあるときは、そのパスを使うように設定する (インストール直後で PATH が古いときなど)。
/// </summary>
public static class Dependencies
{
    public static List<ToolCheck> Check()
    {
        var git = FindExe("git", @"Git\cmd\git.exe", @"Git\bin\git.exe");
        if (git != null && !OnPath("git")) Git.GitRunner.GitExe = git;
        var gh = FindExe("gh", @"GitHub CLI\gh.exe");
        if (gh != null && !OnPath("gh")) Git.GhCli.Exe = gh;
        return new List<ToolCheck>
        {
            new("git", "Git", true,
                L("履歴の表示・コミット・プッシュなど、Edamichi のすべての Git 操作に使います。"),
                "winget install --id Git.Git -e", "https://git-scm.com/download/win", git),
            new("gh", "GitHub CLI (gh)", false,
                L("GitHub へのログイン・アカウントの管理・GitHub にリポジトリを作成するときに使います。なくても Git の操作はできます。"),
                "winget install --id GitHub.cli -e", "https://cli.github.com/", gh),
            new("webview2", L("Microsoft Edge WebView2 ランタイム"), false,
                L("プルリクエスト / Issue の本文・コメントを GitHub と同じ見た目で表示するのに使います (Windows 11 には標準で入っています)。"),
                "winget install --id Microsoft.EdgeWebView2Runtime -e", "https://developer.microsoft.com/microsoft-edge/webview2/", WebView2Version()),
        };
    }

    private static bool OnPath(string name) => SearchPath(name) != null;

    private static string? FindExe(string name, params string[] programFilesRelative)
    {
        var p = SearchPath(name);
        if (p != null) return p;
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        };
        foreach (var r in roots.Where(r => !string.IsNullOrEmpty(r)))
            foreach (var rel in programFilesRelative)
            {
                var full = Path.Combine(r, rel);
                if (File.Exists(full)) return full;
            }
        return null;
    }

    /// <summary>PATH (プロセスとユーザー・マシンの環境変数) から実行ファイルを探す。</summary>
    private static string? SearchPath(string name)
    {
        var dirs = new[]
        {
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
        }.Where(s => !string.IsNullOrEmpty(s)).SelectMany(s => s!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        foreach (var d in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var full = Path.Combine(Environment.ExpandEnvironmentVariables(d), name + ".exe");
                if (File.Exists(full)) return full;
            }
            catch { }
        }
        return null;
    }

    private static string? WebView2Version()
    {
        try
        {
            var v = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
            return string.IsNullOrEmpty(v) ? null : "WebView2 " + v;
        }
        catch { return null; }
    }
}

/// <summary>
/// 必要なツールが見つからないときのガイド。足りないものごとに用途・インストールのコマンド (winget)・ダウンロードページを表示し、
/// インストール後に「もう一度確認」できる。
/// </summary>
public static class SetupGuide
{
    /// <summary>
    /// 起動時の確認: Git がないとき、または任意のツールがなく「今後表示しない」にしていないときに表示する。
    /// </summary>
    public static void ShowIfNeeded(Window owner, Settings settings)
    {
        var checks = Dependencies.Check();
        var missing = checks.Where(c => !c.Found).ToList();
        if (missing.Count == 0) return;
        bool requiredMissing = missing.Any(c => c.Required);
        var key = string.Join(",", missing.Select(c => c.Id).OrderBy(s => s));
        if (!requiredMissing && settings.DismissedToolGuide == key) return;
        Show(owner, checks, settings, key);
    }

    /// <summary>テスト用: ダイアログを表示せずに渡す。</summary>
    public static Action<Window>? TestHook { get; set; }

    /// <summary>テスト用: 指定したツールが見つからないことにしてガイドを組み立てる。</summary>
    public static void ShowForTest(Window owner, IEnumerable<string> missing)
    {
        var set = missing.ToHashSet();
        Show(owner, Dependencies.Check().Select(c => set.Contains(c.Id) ? c with { FoundPath = null } : c).ToList(), new Settings(), "test");
    }

    /// <summary>ガイドを開く (設定画面や「gh が見つかりません」から)。</summary>
    public static void Show(Window? owner, Settings? settings = null) => Show(owner, Dependencies.Check(), settings, null);

    private static void Show(Window? owner, List<ToolCheck> checks, Settings? settings, string? dismissKey)
    {
        var d = new PromptDialog(owner, L("セットアップ — 必要なツール"), L("閉じる"), width: 600);
        if (d.OkButton.Parent is StackPanel sp && sp.Children.Count > 1) sp.Children.RemoveAt(1);   // キャンセルは不要
        var lead = d.AddText("");
        var list = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        d.AddElement(list);
        var recheck = new Button
        {
            Content = L("インストールしたので、もう一度確認"),
            Style = (Style)Application.Current.FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 10),
        };
        d.AddElement(recheck);
        d.AddText(L("winget はターミナル (PowerShell) で実行します。インストール後は Edamichi を再起動すると確実に反映されます。"), dim: true);
        CheckBox? dismiss = null;
        if (settings != null && dismissKey != null)
            dismiss = d.AddCheckBox(L("任意のツールだけが足りないときは、次回から表示しない"));

        void Render(List<ToolCheck> cs)
        {
            var missing = cs.Where(c => !c.Found).ToList();
            lead.Text = missing.Count == 0 ? L("✓ 必要なツールはすべて揃っています。")
                : missing.Any(c => c.Required) ? L("Edamichi を使うには Git が必要です。下の方法でインストールしてください。")
                : L("一部の機能に使うツールが見つかりません。使う機能に合わせてインストールしてください。");
            list.Children.Clear();
            foreach (var c in cs) list.Children.Add(Card(c));
            if (dismiss != null) dismiss.Visibility = missing.Count > 0 && !missing.Any(c => c.Required) ? Visibility.Visible : Visibility.Collapsed;
        }
        recheck.Click += (_, _) => Render(Dependencies.Check());
        Render(checks);

        if (TestHook is { } hook) { TestHook = null; hook(d); return; }
        d.ShowDialog();
        if (dismiss?.IsChecked == true && settings != null)
        {
            settings.DismissedToolGuide = dismissKey;
            settings.Save();
        }
    }

    private static Brush R(string key) => (Brush)Application.Current.FindResource(key);

    private static FrameworkElement Card(ToolCheck c)
    {
        var body = new StackPanel();
        var head = new DockPanel();
        var badge = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 1, 8, 1),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = c.Found ? R("St.Added") : c.Required ? R("St.Deleted") : R("Bg3"),
            Child = new TextBlock
            {
                Text = c.Found ? L("✓ インストール済み") : c.Required ? L("必須 ・ 見つかりません") : L("任意 ・ 見つかりません"),
                FontSize = 11,
                Foreground = c.Found || c.Required ? Brushes.White : R("Text"),
            },
        };
        DockPanel.SetDock(badge, Dock.Right);
        head.Children.Add(badge);
        head.Children.Add(new TextBlock { Text = c.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(head);
        body.Children.Add(new TextBlock
        {
            Text = c.Purpose, TextWrapping = TextWrapping.Wrap, Foreground = R("TextDim"), FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0),
        });
        if (c.Found)
        {
            body.Children.Add(new TextBlock
            {
                Text = c.FoundPath, Foreground = R("TextDim"), FontSize = 11, Margin = new Thickness(0, 3, 0, 0),
                FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"),
            });
        }
        else
        {
            // インストールのコマンド (コピー) とダウンロードページ
            var cmdRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var copy = new Button { Content = L("コピー"), Style = (Style)Application.Current.FindResource("FlatButton"), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 2, 10, 2) };
            copy.Click += (_, _) => { Views.CopyMenu.Copy(c.Winget); copy.Content = L("✓ コピーしました"); };
            DockPanel.SetDock(copy, Dock.Right);
            cmdRow.Children.Add(copy);
            cmdRow.Children.Add(new Border
            {
                Background = R("Bg0"), BorderBrush = R("BorderBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
                Padding = new Thickness(8, 4, 8, 4),
                Child = new TextBox
                {
                    Text = c.Winget, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
                    FontFamily = (FontFamily)Application.Current.FindResource("MonoFont"), FontSize = 11.5, Foreground = R("Text"),
                },
            });
            body.Children.Add(cmdRow);
            var open = new Button
            {
                Content = L("またはダウンロードページを開く ↗"),
                Style = (Style)Application.Current.FindResource("LinkButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-4, 4, 0, 0),
                ToolTip = c.Url,
            };
            open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(c.Url) { UseShellExecute = true }); } catch { } };
            body.Children.Add(open);
            if (c.Id == "gh")
                body.Children.Add(new TextBlock
                {
                    Text = L("インストール後、Edamichi のアカウントのアイコン →「アカウントを追加」からブラウザでログインできます。"),
                    TextWrapping = TextWrapping.Wrap, Foreground = R("TextDim"), FontSize = 11, Margin = new Thickness(0, 4, 0, 0),
                });
        }
        return new Border
        {
            Background = R("Bg2"),
            BorderBrush = c.Found ? R("BorderBrush") : c.Required ? R("St.Deleted") : R("BorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 9, 12, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = body,
        };
    }
}
