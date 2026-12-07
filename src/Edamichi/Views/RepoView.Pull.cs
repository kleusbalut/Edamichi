using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Dialogs;
using Edamichi.Git;
using Edamichi.GitHub;

namespace Edamichi.Views;

/// <summary>コミットしていない変更でプルが止まるときに、プルの前にすること。</summary>
public enum PullLocalAction
{
    /// <summary>何もしないでプルする。</summary>
    None,
    /// <summary>スタッシュしてプルし、終わったらスタッシュを取り出す (git stash pop)。</summary>
    StashAndRestore,
    /// <summary>スタッシュしてからプルする (変更はスタッシュに残す)。</summary>
    Stash,
    /// <summary>すべての変更をコミットしてからプルする。</summary>
    Commit,
}

/// <summary>
/// プル: 上流 (origin/main など) の最新をいまのブランチに取り込む。
/// マージ / リベースと同じく、実際のコミットで「押すとどうなるか」をアニメーションで見せる (最後のフェッチ時点の状態)。
/// コミットしていない変更でプルが止まる見込みのときは、プルの前にどうするか (スタッシュ / スタッシュして戻す / コミット) を選んでもらう。
/// 見込みが外れて (フェッチで新しいコミットが入ったなど) 止まったときも、エラーにせずに同じ選択肢を出す。
/// </summary>
public partial class RepoView
{
    private static readonly (PullFastForward Ff, string Label, string Tip)[] PullFfOptions =
    {
        (PullFastForward.Allow, L("fast-forward を許可 (既定)"), L("自分のコミットがなければ、マージコミットを作らずに位置を進めるだけ。あればマージコミットを作ります")),
        (PullFastForward.Never, L("常にマージコミットを作る (--no-ff)"), L("fast-forward できるときもマージコミットを作ります")),
        (PullFastForward.Only, L("fast-forward だけ (--ff-only)"), L("自分のコミットがあって fast-forward できないときは、プルを中止します")),
    };

    /// <summary>コミットしていない変更があるときの選択肢 (並びは PullLocalAction の StashAndRestore から)。</summary>
    private static readonly (PullLocalAction Action, string Label, string Desc)[] PullLocalOptions =
    {
        (PullLocalAction.StashAndRestore, L("スタッシュしてプルし、終わったら戻す"), L("変更をスタッシュに退避してプルし、終わったらスタッシュを取り出します (git stash pop)。重なる部分はコンフリクトになることがあります (おすすめ)")),
        (PullLocalAction.Stash, L("スタッシュしてからプルする"), L("変更をスタッシュに退避してからプルします。変更はスタッシュに残るので、あとで「スタッシュ適用」で戻せます")),
        (PullLocalAction.Commit, L("コミットしてからプルする"), L("すべての変更 (未追跡のファイルを含む) をコミットしてからプルします。そのコミットも一緒にマージ (リベース) されます")),
    };

    public async Task PullAsync()
    {
        var cur = _refs.Current;
        if (cur == null) { MessageDialog.Show(Owner, L("プル"), L("ブランチがチェックアウトされていません (HEAD が切り離されています)。")); return; }
        if (cur.Upstream == null)
        {
            MessageDialog.Show(Owner, L("プル"), L($"'{cur.Name}' には追跡するリモートブランチ (上流) が設定されていません。\n先にプッシュして上流を設定してください。"));
            return;
        }
        // 取り込み元 (上流) が複数あると、git pull は止まる: 先に 1 つにしてもらう (直したらそのままプルし直す)
        if ((await Repo.GetPullSourcesAsync(cur.Name)).MergeRefs.Count > 1) { await ResolveMultipleUpstreamAsync(); return; }
        var d = CreatePullDialog(cur, out var load, out var result);
        if (!await ShowDialogAsync(d, () => _ = load())) return;
        var (rebase, ff, local, message) = result();
        AppSettings.PullRebase = rebase;
        AppSettings.PullFastForward = ff;
        AppSettings.Save();
        await PullWithLocalActionAsync(rebase, ff, local, message);
    }

    /// <summary>
    /// プルする。local でプルの前にスタッシュ / コミットする。
    /// local = None で、コミットしていない変更のせいで止まったときは、どうするかを聞いてから続ける。
    /// </summary>
    private async Task<bool> PullWithLocalActionAsync(bool rebase, PullFastForward ff, PullLocalAction local, string commitMessage)
    {
        switch (local)
        {
            case PullLocalAction.Commit:
            {
                var author = await CommitAuthorForPullAsync();
                if (author == null && _commitAccount != null) return false;
                if (!await RunOp(L("コミット"), async () =>
                    {
                        await Repo.StageAllAsync();
                        await Repo.CommitAsync(commitMessage, false, author);
                    }, full: false)) return false;
                return await RunOp(L("プル"), () => Repo.PullAsync(rebase, ff));
            }
            case PullLocalAction.Stash:
            case PullLocalAction.StashAndRestore:
            {
                var branch = _refs.CurrentBranch ?? "HEAD";
                // 退避するのは追跡中のファイルの変更と、取り込むファイルと同じ名前の未追跡のファイルだけ (ビルドの出力などは巻き込まない)
                var stashed = await StashBeforeAsync(L($"Edamichi: {branch} のプル前の変更"), await Repo.UntrackedIncomingAsync());
                if (stashed == null) return false;
                if (stashed == false) return await RunOp(L("プル"), () => Repo.PullAsync(rebase, ff));
                if (!await RunOp(L("プル"), () => Repo.PullAsync(rebase, ff)))
                {
                    // プルが止まった (コンフリクトなど): 退避した変更はスタッシュに残っている
                    AddStatusAction(L("退避した変更を戻す"), async () => { ClearError(); await PopLatestStashAsync(); }, primary: true,
                        tip: L("プルの前に退避 (スタッシュ) した、コミットしていない変更を戻します"));
                    return false;
                }
                if (local == PullLocalAction.Stash)
                {
                    ShowNotice(L("✓ 変更をスタッシュしてプルしました。戻すときはサイドバーのスタッシュから「適用」"),
                        new() { (L("変更を戻す"), PopLatestStashAsync) });
                    return true;
                }
                // 戻す: 重なる部分がコンフリクトしたら、git はスタッシュを残したまま止まる (コンフリクトの解決の画面を開く)
                if (!await RunOp(L("スタッシュをポップ"), () => Repo.StashPopAsync("stash@{0}"))) return false;
                ShowNotice(L("✓ 変更を退避してプルし、退避した変更を戻しました"), new());
                return true;
            }
            default:
            {
                string? blocked = null;
                bool ok = await RunOp(L("プル"), async () =>
                {
                    try { await Repo.PullAsync(rebase, ff); }
                    catch (GitException ex) when (PullBlock.IsBlockedOutput(ex.Result.Message))
                    {
                        blocked = ex.Result.Message;   // エラーにはしない (下で確認する)
                    }
                });
                if (blocked == null) return ok;
                ClearError();
                SetTool("pull", ToolPhase.Fail, Terms.T(L("✗ コミットしていない変更があるため、プルできませんでした")));
                SetStatus(L("コミットしていない変更があるため、プルできませんでした"), busy: false);
                return await ResolveBlockedPullAsync(rebase, ff, blocked);
            }
        }
    }

    /// <summary>「コミットしてからプル」のコミットの作成者 (このコミットだけ別のアカウントを選んでいればその名前とメール。いつもの設定なら null)。</summary>
    private async Task<CommitIdentity?> CommitAuthorForPullAsync()
    {
        if (_commitAccount == null) return null;
        var author = await AccountIdentities.ResolveAsync(AppSettings, RepoAccountHost, _commitAccount);
        if (author is { IsComplete: true }) return author;
        MessageDialog.Show(Owner, L("コミット"), L($"{_commitAccount} のコミットの名前とメールアドレスを決められませんでした。\nコミット欄の「作成者」から「名前とメールを変更…」で入力してください。"));
        return null;
    }

    /// <summary>プルを実行したら、コミットしていない変更のせいで止まった: どうするかを聞いて続ける。</summary>
    private async Task<bool> ResolveBlockedPullAsync(bool rebase, PullFastForward ff, string output)
    {
        var files = PullBlock.BlockingFiles(output);
        var d = new PromptDialog(Owner, L("プル"), L("プルする"), width: 600);
        d.AddText(L("コミットしていない変更があるため、プルは何もせずに中止されました。どうするかを選んでください。"));
        var ui = AddPullLocalOptions(d);
        ui.Show(files, null);
        ui.SetCommitAllowed(!(ff == PullFastForward.Only && !rebase));
        if (!await ShowDialogAsync(d)) return false;
        return await PullWithLocalActionAsync(rebase, ff, ui.Action, ui.Message.Text.Trim());
    }

    /// <summary>コミットしていない変更があるときの選択肢の部分 (プルの画面と、止まったあとの確認で使う)。</summary>
    private sealed class PullLocalUi
    {
        public required StackPanel Panel { get; init; }
        public required TextBlock Reason { get; init; }
        public required TextBlock Files { get; init; }
        public required Func<int> Choice { get; init; }
        public required List<RadioButton> Radios { get; init; }
        public required TextBox Message { get; init; }
        public required List<UIElement> MessageGroup { get; init; }

        public PullLocalAction Action => Panel.Visibility == Visibility.Visible ? PullLocalOptions[Math.Max(0, Choice())].Action : PullLocalAction.None;

        /// <summary>止めるファイルと理由を表示する (reason が null なら理由の行は出さない)。</summary>
        public void Show(IReadOnlyList<string> files, string? reason)
        {
            Reason.Text = Terms.T(reason ?? "");
            Reason.Visibility = reason != null ? Visibility.Visible : Visibility.Collapsed;
            Files.Text = string.Join("\n", files.Take(8)) + (files.Count > 8 ? L($"\n… ほか {files.Count - 8} ファイル") : "");
            Files.Visibility = files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>「コミットしてからプル」を選べるか (--ff-only では、コミットすると分岐してプルが中止されるので選べない)。</summary>
        public void SetCommitAllowed(bool allowed)
        {
            var rb = Radios[Array.FindIndex(PullLocalOptions, o => o.Action == PullLocalAction.Commit)];
            rb.IsEnabled = allowed;
            rb.ToolTip = allowed ? null : Terms.T(L("「fast-forward だけ」でプルするときは、コミットすると分岐してプルが中止されるため選べません"));
            ToolTipService.SetShowOnDisabled(rb, true);
            if (!allowed && rb.IsChecked == true) Radios[0].IsChecked = true;
            UpdateMessage();
        }

        public void UpdateMessage() =>
            PromptDialog.ShowGroup(MessageGroup, PullLocalOptions[Math.Max(0, Choice())].Action == PullLocalAction.Commit);
    }

    private PullLocalUi AddPullLocalOptions(PromptDialog d)
    {
        var panel = new StackPanel();
        d.SetTarget(panel);
        var reason = d.AddText("");
        reason.Foreground = (Brush)FindResource("St.Modified");
        var files = d.AddText("", dim: true, mono: true);
        CopyMenu.AttachText(files);
        var choice = d.AddRadios(PullLocalOptions.Select(o => (o.Label, o.Desc)).ToList(), 0);
        var radios = d.LastRadios;
        // コミットメッセージ (AddTextBox は最初のフォーカス先になるので使わない。プルの画面では OK にフォーカスを置く)
        var label = new TextBlock { Text = Terms.T(L("コミットメッセージ")), Margin = new Thickness(24, 0, 0, 4), Foreground = (Brush)FindResource("TextDim"), FontSize = 11.5 };
        var message = new TextBox { Tag = Terms.T(L("例: 作業途中の変更")), Margin = new Thickness(24, 0, 0, 12) };
        d.AddElement(label);
        d.AddElement(message);
        var group = new List<UIElement> { label, message };
        d.SetTarget(null);
        d.AddElement(panel);
        var ui = new PullLocalUi { Panel = panel, Reason = reason, Files = files, Choice = choice, Radios = radios, Message = message, MessageGroup = group };
        foreach (var r in radios)
            r.Checked += (_, _) =>
            {
                ui.UpdateMessage();
                if (ui.Action == PullLocalAction.Commit) ui.Message.Focus();
            };
        ui.UpdateMessage();
        d.AddValidator(() => ui.Action == PullLocalAction.Commit && ui.Message.Text.Trim().Length == 0 ? L("コミットメッセージを入力してください。") : null);
        return ui;
    }

    private PromptDialog CreatePullDialog(BranchInfo cur, out Func<Task> load,
        out Func<(bool Rebase, PullFastForward Ff, PullLocalAction Local, string CommitMessage)> result)
    {
        var upstream = cur.Upstream!;
        var d = new PromptDialog(Owner, L("プル"), L("プル"), width: 780);
        d.AddText(L($"{upstream} の最新を {cur.Name} に取り込みます。先にフェッチしてから取り込むので、下の図 (最後のフェッチ時点) より新しいコミットが入ることもあります。"), dim: true);

        // やり方 (マージ / リベース) と fast-forward の扱い
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var replay = new Button { Content = L("↻ もう一度"), Style = (Style)FindResource("LinkButton"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, ToolTip = L("プレビューを最初から再生します") };
        DockPanel.SetDock(replay, Dock.Right);
        row.Children.Add(replay);
        row.Children.Add(new TextBlock { Text = L("やり方"), Foreground = (Brush)FindResource("TextDim"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        var group = "p" + Guid.NewGuid().ToString("N");
        var mergeRb = new RadioButton { Style = (Style)FindResource("SegItem"), GroupName = group, IsChecked = !AppSettings.PullRebase, Content = new TextBlock { Text = Terms.T(L("マージ")), FontSize = 12 }, ToolTip = Terms.Tip(L("マージ"), "git pull --no-rebase") };
        var rebaseRb = new RadioButton { Style = (Style)FindResource("SegItem"), GroupName = group, IsChecked = AppSettings.PullRebase, Content = new TextBlock { Text = Terms.T(L("リベース")), FontSize = 12 }, ToolTip = Terms.Tip(L("リベース"), "git pull --rebase") };
        row.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5), BorderBrush = (Brush)FindResource("BorderBrush"), BorderThickness = new Thickness(1),
            Background = (Brush)FindResource("Bg0"), Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { mergeRb, rebaseRb } },
        });
        var ffBox = new ComboBox { Width = 270, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var o in PullFfOptions) ffBox.Items.Add(new ComboBoxItem { Content = Terms.T(o.Label), ToolTip = Terms.T(o.Tip) });
        ffBox.SelectedIndex = Math.Max(0, Array.FindIndex(PullFfOptions, o => o.Ff == AppSettings.PullFastForward));
        ffBox.ToolTip = Terms.Tip("fast-forward");
        row.Children.Add(new Border { Child = ffBox, HorizontalAlignment = HorizontalAlignment.Left });
        d.AddElement(row);

        var preview = new IntegratePreview { Margin = new Thickness(0, 0, 0, 8) };
        d.AddElement(preview);
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        d.AddElement(chips);
        if (cur.Ahead > 0 && cur.Behind > 0)
        {
            var link = new Button
            {
                Content = Terms.T(L("迷ったら: 分岐を解決… (原因と対応を確認する)")),
                Style = (Style)FindResource("LinkButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-4, 0, 0, 6),
                ToolTip = Terms.T(L("手元とリモートのコミットを並べて、歴史の書き換えかどうかと、おすすめの対応を表示します")),
            };
            link.Click += (_, _) =>
            {
                d.DialogResult = false;
                Dispatcher.BeginInvoke(async () => await ResolveDivergenceAsync());
            };
            d.AddElement(link);
        }
        // コミットしていない変更でプルが止まる見込みのときだけ出す: プルの前にどうするか
        var localUi = AddPullLocalOptions(d);
        localUi.Panel.Visibility = Visibility.Collapsed;

        IntegrateData? data = null;
        PullBlockInputs? local = null;
        bool Rebase() => rebaseRb.IsChecked == true;
        PullFastForward Ff() => PullFfOptions[Math.Max(0, ffBox.SelectedIndex)].Ff;

        void Chip(string text, string kind)
        {
            Brush bg = kind switch { "ok" => (Brush)FindResource("Diff.AddBg"), "warn" => (Brush)FindResource("Banner.Warn"), "bad" => (Brush)FindResource("Diff.DelBg"), _ => (Brush)FindResource("Bg3") };
            Brush fg = kind switch { "ok" => (Brush)FindResource("Diff.AddFg"), "warn" => (Brush)FindResource("St.Modified"), "bad" => (Brush)FindResource("Diff.DelFg"), "lock" => (Brush)FindResource("TextDim"), _ => (Brush)FindResource("Text") };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (kind == "lock") sp.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) });
            sp.Children.Add(new TextBlock { Text = Terms.T(text), FontSize = 11.5, Foreground = fg });
            chips.Children.Add(new Border { Background = bg, CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(0, 0, 6, 4), Child = sp });
        }

        void Render()
        {
            ffBox.IsEnabled = !Rebase();
            if (data == null) return;
            var ff = Ff();
            var mode = ff == PullFastForward.Never ? MergeMode.NoFf : MergeMode.Default;
            var sc = IntegrateScenario.Build(data, IntegrateGoal.Follow, Rebase(), mode);
            chips.Children.Clear();
            bool blocked = !Rebase() && ff == PullFastForward.Only && data.MineCount > 0 && data.IncomingCount > 0;
            // コミットしていない変更で止まるか (--ff-only で中止されるときは、変更に関係なく止まるので出さない)
            var check = !blocked && local != null ? local.Predict(Rebase(), ff, data.MineCount, data.IncomingCount) : null;
            if (blocked)
            {
                // --ff-only で分岐しているとき: 取り込まずに止まる
                var f = sc.Frames[0].Clone();
                f.Caption = L($"**{cur.Name}** に自分のコミットが {data.MineCount} 件あるため fast-forward できず、**プルは中止** されます");
                f.Danger = 1;
                preview.Play(new List<PFrame> { sc.Frames[0], f });
                Chip(L("fast-forward できないので中止される"), "bad");
                Chip(L("マージかリベースを選ぶと取り込めます"), "");
            }
            else if (check is { Blocked: true })
            {
                // コミットしていない変更で止まるとき: 「そのまま取り込める」ように見せず、止まることと、プルの前にどうするかを出す
                var f = sc.Frames[0].Clone();
                f.Caption = L("コミットしていない変更があるため、**このままではプルは中止** されます。下でプルの前にどうするかを選んでください");
                f.Danger = 1;
                preview.Play(new List<PFrame> { sc.Frames[0], f });
                Chip(L("このままではプルできない (コミットしていない変更)"), "bad");
                Chip(L("スタッシュかコミットをしてからプルします"), "");
            }
            else
            {
                preview.Play(sc.Frames);
                foreach (var (text, kind) in sc.Chips) Chip(text, kind);
                if (data.IncomingCount == 0) Chip(L("フェッチすると新しいコミットが見つかるかもしれません"), "");
                if (check is { ChangedFiles: > 0 })
                    Chip(check.AutoStash
                        ? L($"コミットしていない変更 ({check.ChangedFiles} ファイル) は git が自動でスタッシュして戻す")
                        : L($"コミットしていない変更 ({check.ChangedFiles} ファイル) はそのまま残る"), "");
            }
            if (check is { Blocked: true })
            {
                localUi.Panel.Visibility = Visibility.Visible;
                localUi.Show(check.Files, check.Message);
                localUi.SetCommitAllowed(!(ff == PullFastForward.Only && !Rebase()));
            }
            else localUi.Panel.Visibility = Visibility.Collapsed;
            d.OkButton.Content = Terms.T(Rebase() ? L("プル (リベース)") : L("プル (マージ)"));
        }

        load = async () =>
        {
            var dataTask = LoadIntegrateDataAsync(cur, upstream);
            var localTask = PullBlock.LoadAsync(Repo, upstream);
            await Task.WhenAll(dataTask, localTask);
            local = localTask.Result;
            data = dataTask.Result;
            Render();
        };
        mergeRb.Checked += (_, _) => Render();
        rebaseRb.Checked += (_, _) => Render();
        ffBox.SelectionChanged += (_, _) => Render();
        replay.Click += (_, _) => Render();
        d.Closed += (_, _) => preview.Stop();
        Render();

        result = () => (Rebase(), Ff(), localUi.Action, localUi.Message.Text.Trim());
        return d;
    }
}
