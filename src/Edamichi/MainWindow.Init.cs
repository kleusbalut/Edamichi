using System.Text;
using System.Windows;
using System.Windows.Controls;
using Edamichi.Dialogs;
using Edamichi.Git;

namespace Edamichi;

/// <summary>
/// Git リポジトリではないフォルダを開いたとき: その場で git init できるようにする。
/// .gitignore はフォルダの中身 (*.csproj, package.json など) から GitHub 公式のテンプレート (github/gitignore) を選んで作る。
/// </summary>
public partial class MainWindow
{
    /// <summary>テスト用: ダイアログを表示せずにこのフックに渡す (前面に出さない)。</summary>
    private Action<Window>? _dialogHook;

    private bool ShowDialogTestable(Window d)
    {
        if (_dialogHook is { } hook)
        {
            _dialogHook = null;
            hook(d);
            return App.TestRunDialog;
        }
        return d.ShowDialog() == true;
    }

    /// <summary>git init を提案する。初期化して開いたら true。</summary>
    private async Task<bool> OfferInitAsync(string path)
    {
        path = WslPath.ResolveDrive(Path.GetFullPath(path)).TrimEnd('\\');
        var suggestions = await Task.Run(() => GitignoreTemplates.Detect(path));
        var existingIgnore = Path.Combine(path, ".gitignore");
        bool hasIgnore = File.Exists(existingIgnore);
        var defaultBranch = (await GitRunner.RunAsync(path, new[] { "config", "--get", "init.defaultBranch" })).Stdout.Trim();
        if (defaultBranch.Length == 0) defaultBranch = "main";
        var allNames = await GitignoreTemplates.ListAsync();

        var d = new PromptDialog(this, L("Git リポジトリとして初期化"), L("初期化"), width: 620);
        d.AddText(L($"このフォルダは Git リポジトリではありません:\n{path}"));
        d.AddText(L("Git リポジトリとして初期化 (git init) すると、Edamichi で変更の記録 (コミット) を始められます。フォルダの中のファイルは変更しません。"), dim: true);
        var branch = d.AddTextBox(L("最初のブランチ名"), defaultBranch, null,
            s => string.IsNullOrWhiteSpace(s) || s.Any(c => char.IsWhiteSpace(c) || "~^:?*[\\".Contains(c)) || s.StartsWith('-') || s.EndsWith('/') || s.Contains("..")
                ? L("ブランチ名に使えない文字が含まれています。") : null);

        d.AddText(L(".gitignore (Git で管理しないファイル)")).FontWeight = FontWeights.SemiBold;
        d.AddText(hasIgnore
            ? L("このフォルダにはすでに .gitignore があります。テンプレートを選ぶと、今の内容の後ろに追加します。")
            : L("フォルダの中身から合いそうなテンプレートを選びました。GitHub 公式のテンプレート集 (github/gitignore) から取得します。"), dim: true);
        var checks = new List<(CheckBox Box, string Path)>();
        foreach (var s in suggestions)
        {
            var cb = d.AddCheckBox($"{s.Name}   —   {s.Reason}", s.Checked && !hasIgnore);
            cb.Margin = new Thickness(0, 0, 0, 4);
            checks.Add((cb, s.Path));
        }
        if (suggestions.Count <= 1)
            d.AddText(L("言語やツールに合うテンプレートは見つかりませんでした。必要なら下から選んでください。"), dim: true).Margin = new Thickness(0, 4, 0, 6);
        var others = new List<string> { L("(追加しない)") };
        others.AddRange(allNames.Where(n => !suggestions.Any(s => s.Path == n)));
        others.AddRange(GitignoreTemplates.Globals.Where(g => !suggestions.Any(s => s.Path == g.Path)).Select(g => g.Path));
        var extra = d.AddCombo(L("ほかのテンプレートを追加"), others, others[0]);
        extra.Margin = new Thickness(0, 0, 0, 10);
        var commit = d.AddCheckBox(L("初期化したら .gitignore だけを最初のコミットにする (ほかのファイルはローカル変更で確認してからコミット)"), false);
        var cmd = d.AddText("", dim: true, mono: true);
        if (!PromptDialog.ShowCommandPreview) cmd.Visibility = Visibility.Collapsed;   // 実行するコマンドは表示しない
        void Update() => cmd.Text = "$ " + GitRunner.Display(new[] { "init", "-b", branch.Text.Trim() });
        branch.TextChanged += (_, _) => Update();
        Update();
        if (!ShowDialogTestable(d)) return false;

        // テンプレートを取得して .gitignore を作る
        var paths = checks.Where(c => c.Box.IsChecked == true).Select(c => c.Path).ToList();
        if (extra.SelectedIndex > 0 && extra.SelectedItem is string x) paths.Add(x);
        string? ignoreText = null;
        if (paths.Count > 0)
        {
            try
            {
                var texts = await Task.WhenAll(paths.Select(GitignoreTemplates.FetchAsync));
                ignoreText = GitignoreTemplates.Compose(paths.Zip(texts));
            }
            catch (InvalidOperationException ex)
            {
                if (!PromptDialog.Confirm(this, L("Git リポジトリとして初期化"), ex.Message + L("\n\n.gitignore を作らずに初期化しますか？"), L("初期化する"))) return false;
            }
        }

        var b = branch.Text.Trim();
        var r = await GitRunner.RunAsync(path, new[] { "init", "-b", b });
        if (!r.Ok)
        {
            // 古い git (2.28 より前) は -b がない
            r = await GitRunner.RunAsync(path, new[] { "init" });
            if (r.Ok) await GitRunner.RunAsync(path, new[] { "symbolic-ref", "HEAD", "refs/heads/" + b });
        }
        if (!r.Ok)
        {
            MessageDialog.Show(this, L("Git リポジトリとして初期化"), L("初期化できませんでした: ") + r.Message);
            return false;
        }
        if (ignoreText != null)
        {
            var utf8 = new UTF8Encoding(false);
            if (hasIgnore)
            {
                var old = File.ReadAllText(existingIgnore);
                File.WriteAllText(existingIgnore, old.TrimEnd('\r', '\n') + "\n\n" + ignoreText, utf8);
            }
            else File.WriteAllText(existingIgnore, ignoreText, utf8);
        }
        if (commit.IsChecked == true && File.Exists(existingIgnore))
        {
            await GitRunner.RunAsync(path, new[] { "add", "--", ".gitignore" });
            var c = await GitRunner.RunAsync(path, new[] { "commit", "-m", "Add .gitignore", "--", ".gitignore" });
            if (!c.Ok) MessageDialog.Show(this, L("最初のコミット"), L("初期化はできましたが、.gitignore をコミットできませんでした (名前とメールアドレスの設定 user.name / user.email が必要な場合があります)。"), c.Message);
        }

        if (!await OpenRepoAsync(path, showErrors: false))
        {
            MessageDialog.Show(this, L("Git リポジトリとして初期化"), L($"初期化しましたが、開けませんでした:\n{path}"));
            return false;
        }
        _active?.View?.NotifyInitialized(paths.Count);
        return true;
    }
}
