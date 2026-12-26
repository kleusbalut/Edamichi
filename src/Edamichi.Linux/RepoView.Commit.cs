using Avalonia;
using Avalonia.Controls;
using Edamichi.Git;
using Edamichi.GitHub;
using Edamichi.Linux.Views;

namespace Edamichi.Linux;

/// <summary>コミット欄: メッセージ・直前のコミットの修正 (アメンド)・コミット。</summary>
public sealed partial class RepoView
{
    private readonly TextBlock _summaryCount = Palette.Label("", 11, Palette.TextDim);
    /// <summary>マージのメッセージを入れた、マージの相手 (同じマージで、消したメッセージを入れ直さないように)。</summary>
    private string? _mergeMessageFor;

    private void BuildCommitBox()
    {
        _summary.TextChanged += (_, _) =>
        {
            // 概要は 72 文字までが目安 (git log や GitHub で 1 行に収まる長さ)
            int n = _summary.Text?.Length ?? 0;
            _summaryCount.Text = n == 0 ? "" : $"{n} / 72";
            _summaryCount.Foreground = n > 72 ? Palette.StModified : Palette.TextDim;
        };
        _amend.IsCheckedChanged += async (_, _) =>
        {
            UpdateCommitButton();
            // 書きかけのメッセージは残し、空なら直前のコミットのメッセージを入れる
            if (_amend.IsChecked == true && string.IsNullOrEmpty(_summary.Text) && _refs.HeadSha != null) FillMessage(await _repo.GetCommitMessageAsync("HEAD"));
        };
        _authorBtn.Click += (_, _) => ShowAuthorMenu();
        _summaryCount.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(_commitBtn, Dock.Right);
        DockPanel.SetDock(_summaryCount, Dock.Right);
        _commitBox.Child = new StackPanel
        {
            Children = { _authorBtn, _summary, _description, new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { _commitBtn, _summaryCount, _amend } } },
        };
    }

    private void UpdateCommitButton()
    {
        bool amend = _amend.IsChecked == true;
        _commitBtn.Content = Terms.T(amend ? L("アメンド") : _staged.Count > 0 ? L($"コミット ({_staged.Count})") : L("コミット"));
        _commitBtn.IsEnabled = _staged.Count > 0 || _unstaged.Count > 0 || amend || _state == RepoState.Merging;
    }

    /// <param name="stripComments">git が用意したメッセージ (MERGE_MSG) の「# Conflicts:」などの行を落とす。</param>
    private void FillMessage(string message, bool stripComments = false)
    {
        var lines = message.Replace("\r\n", "\n").Split('\n');
        _summary.Text = lines[0];
        _description.Text = string.Join(Environment.NewLine, lines.Skip(1).SkipWhile(string.IsNullOrWhiteSpace).Where(l => !stripComments || !l.StartsWith('#'))).TrimEnd();
    }

    /// <summary>マージの途中なら、git が用意したメッセージを入れておく。</summary>
    private async Task FillMergeMessageAsync()
    {
        if (_state != RepoState.Merging) { _mergeMessageFor = null; return; }
        var key = _repo.GetIncomingName() ?? "";
        var path = Path.Combine(_repo.GitDir, "MERGE_MSG");
        if (_mergeMessageFor == key || !string.IsNullOrEmpty(_summary.Text) || !File.Exists(path)) return;
        _mergeMessageFor = key;
        FillMessage(await File.ReadAllTextAsync(path), stripComments: true);
    }

    private async Task CommitAsync()
    {
        bool amend = _amend.IsChecked == true;
        var summary = _summary.Text?.Trim() ?? "";
        Task Say(string text) => Dialog.ShowMessageAsync(_window, Terms.T(L("コミット")), Terms.T(text));
        if (summary.Length == 0) { await Say(L("コミットメッセージ (概要) を入力してください。")); _summary.Focus(); return; }
        if (_staged.Count == 0 && !amend && _state != RepoState.Merging)
        {
            if (_unstaged.Count == 0) { await Say(L("コミットする変更がありません。")); return; }
            if (!await Dialog.ConfirmAsync(_window, L("コミット"), L($"ステージされた変更がありません。\nすべての変更 ({_unstaged.Count} ファイル) をステージしてコミットしますか？"), L("すべてステージしてコミット"))) return;
            if (!await StageAllAsync() || _staged.Count == 0) return;
        }
        var desc = _description.Text?.Trim() ?? "";
        var message = desc.Length > 0 ? summary + "\n\n" + desc : summary;
        // サブモジュールの中の変更は、サブモジュールのリポジトリにコミットする (同じメッセージ)。親の記録はそのあと自分でステージしてコミットする
        var modules = _staged.Select(f => f.Module).OfType<string>().Distinct().ToList();
        bool parent = _staged.Any(f => f.Module == null) || amend || _state == RepoState.Merging;
        if (amend && modules.Count > 0)
        {
            await Say(L("サブモジュールの中の変更はアメンドできません。\nサブモジュールの中の変更のステージを解除するか、アメンドをやめてください。"));
            return;
        }
        var author = _commitAccount is { } account ? await AccountIdentities.ResolveAsync(Program.AppSettings, RepoAccountHost, account) : null;
        bool merging = _state == RepoState.Merging;
        if (!await RunOp(amend ? L("アメンド") : L("コミット"), async () =>
            {
                foreach (var m in modules)
                    if (await _subs.InnerRepoAsync(m) is { } r) await r.CommitAsync(message, amend: false, author);
                if (parent) await _repo.CommitAsync(message, amend, author);
            })) return;
        _summary.Text = _description.Text = "";
        _amend.IsChecked = false;
        if (_commitAccount != null)
        {
            _commitAccount = null;   // 「このコミットだけ」なので戻す
            await UpdateCommitAuthorAsync();
        }
        if (merging) OfferPullConflictPush(L("コンフリクトを解決しました"));
        if (modules.Count == 0) return;
        var names = string.Join(", ", modules.Select(Path.GetFileName));
        ShowNotice(L($"サブモジュール {names} にコミットしました。親のリポジトリに記録するには、「サブモジュール」の行 ({names}) をステージしてコミットします"),
            (L("記録をステージ"), () => StagePointersAsync(modules)));
    }
}
