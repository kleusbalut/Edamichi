using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Edamichi.Git;

namespace Edamichi.Linux.Views;

/// <summary>
/// 分岐の解決 (Windows 版の Dialogs/DivergenceDialog に相当): 両側のコミットを並べ、原因 (普通の分岐 / リモートで書き換え / 手元で書き換え) と、
/// おすすめの対応・実行するコマンドを示す。診断と実行は Edamichi.Core (DivergencePlan)。
/// </summary>
internal sealed class DivergenceDialog
{
    private readonly DivergencePlan _plan;
    private readonly List<(DivergenceCommit Commit, CheckBox Box, bool Local)> _picks = new();
    private readonly CheckBox _backup;
    private readonly CheckBox? _stash;
    private readonly TextBlock _commands, _note;
    public Dialog Window { get; }

    public DivergenceDialog(DivergencePlan plan, int dirtyFiles)
    {
        _plan = plan;
        var info = plan.Info;
        var d = Window = new Dialog(Terms.T(L($"{info.LocalBranch} と {info.Upstream} が分岐しています (↑{info.LocalCommits.Count} ↓{info.RemoteCommits.Count})")), "", 960);
        d.AddText(Terms.T(plan.Diagnosis));
        d.AddText(Terms.T(info.MergeBase != null
            ? L($"分岐点: {info.MergeBase[..8]} 「{info.MergeBaseSubject}」 — ここから先が両側で別々になっています")
            : L("共通の分岐点がありません (まったく別の履歴です)")), dim: true);
        var lists = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), Margin = new Thickness(0, 0, 0, 10) };
        var remote = CommitList(L($"リモートだけにあるコミット ({info.Upstream} ↓{info.RemoteCommits.Count})"), info.RemoteCommits, local: false);
        Grid.SetColumn(remote, 2);
        lists.Children.Add(CommitList(L($"手元だけにあるコミット ({info.LocalBranch} ↑{info.LocalCommits.Count})"), info.LocalCommits, local: true));
        lists.Children.Add(remote);
        d.Add(lists);

        // ---- 選択肢
        d.AddRadios(plan.Options.Select(o => (o.Title + (o.Action == plan.Recommended ? "  ★ " + L("おすすめ") : ""), o.Desc + (plan.Warning(o.Action) is { } w ? "\n" + w : ""))).ToList(),
            plan.Options.ToList().FindIndex(o => o.Action == plan.Action), i => { plan.Action = plan.Options[i].Action; Update(); });
        for (int i = 0; i < d.LastRadios.Count; i++)
            if (plan.Options[i].Action == plan.Recommended) ((TextBlock)((StackPanel)d.LastRadios[i].Content!).Children[0]).FontWeight = FontWeight.SemiBold;

        _backup = d.AddCheckBox(L($"実行前に、今の状態 ({info.LocalSha[..8]}) をスタッシュに退避する (スタッシュ一覧に「{GitRepo.BackupPrefix} {info.LocalBranch} …」として残り、いつでも戻せます)"), true);
        _backup.IsCheckedChanged += (_, _) => Update();
        if (dirtyFiles > 0)
        {
            _stash = d.AddCheckBox(L($"コミットしていない変更 ({dirtyFiles} ファイル) を一時的にスタッシュし、終わったら戻す"), true);
            _stash.IsCheckedChanged += (_, _) => Update();
        }
        _commands = new TextBlock { FontFamily = Palette.MonoFont, FontSize = 11.5, Foreground = Palette.TextDim, TextWrapping = TextWrapping.Wrap };
        d.AddBox(_commands);
        _note = d.AddText("", dim: true);
        d.Confirming = ConfirmAsync;
        Update();
    }

    public Task<bool> ShowAsync(Window owner) => Window.ShowAsync(owner);

    private Control CommitList(string title, List<DivergenceCommit> commits, bool local)
    {
        var rows = new StackPanel();
        foreach (var c in commits)
        {
            var box = new CheckBox { IsChecked = c.Selected, IsEnabled = !c.IsMerge, MinWidth = 0, MinHeight = 0, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            box.IsCheckedChanged += (_, _) => { c.Selected = box.IsChecked == true; Update(); };
            _picks.Add((c, box, local));
            DockPanel.SetDock(box, Dock.Left);
            var sha = Palette.Label(c.ShortSha, 11.5, Palette.TextDim);
            sha.FontFamily = Palette.MonoFont;
            sha.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(sha, Dock.Left);
            rows.Children.Add(new DockPanel
            {
                Margin = new Thickness(10, 4),
                Children =
                {
                    box,
                    new StackPanel
                    {
                        Children =
                        {
                            new DockPanel { Children = { sha, Palette.Label(c.Subject, 12.5) } },
                            Palette.Label($"{c.Author} ・ {c.DateText} ・ {c.RelationText}", 11, c.IsUnique ? Palette.StAdded : Palette.TextDim),
                        },
                    },
                },
            });
        }
        return new Border
        {
            Background = Palette.Bg0, BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), ClipToBounds = true,
            Child = new StackPanel
            {
                Children =
                {
                    new Border { Background = Palette.Bg2, Padding = new Thickness(10, 4), Child = Palette.Label(Terms.T(title), 11.5, Palette.TextDim) },
                    new ScrollViewer { Height = 150, Content = rows },
                },
            },
        };
    }

    private void Update()
    {
        if (_note == null) return;   // 組み立ての途中
        _plan.Backup = _backup.IsChecked == true;
        _plan.Stash = _stash?.IsChecked == true;
        // 選べるのは、その方法で載せ直す側だけ
        foreach (var (_, box, local) in _picks) box.IsVisible = _plan.Action == (local ? DivergenceAction.Replant : DivergenceAction.TakeRemoteThenForce);
        var lines = _plan.BuildCommands().Select(c => "$ " + GitRunner.Display(c)).ToList();
        if (_plan.Backup) lines.Insert(0, L($"# 今の状態 ({_plan.Info.LocalSha[..8]}) をスタッシュに退避 (git commit-tree で記録用のコミットを作り、git stash store で登録)"));
        _commands.Text = string.Join("\n", lines);
        _note.Text = Terms.T(_plan.Backup ? L("失敗しても、スタッシュの「Edamichi 退避」から今の状態に戻せます。") : L("⚠ 退避せずに実行します。"));
        Window.OkButton.Content = Terms.T(_plan.RunText);
    }

    private async Task<bool> ConfirmAsync()
    {
        if (_plan.Destructive && !_plan.Backup && !await Dialog.ConfirmAsync(Window, L("退避なしで実行"),
                L("今の状態を退避せずに、コミットを外したり上書きしたりします。元に戻せなくなる可能性があります。続けますか？"), L("続ける"), danger: true)) return false;
        return !_plan.Overwrites || await Dialog.ConfirmAsync(Window, L("上書きプッシュ"),
            L($"リモートの {_plan.Info.Upstream} を手元の内容で上書きします。\nこのブランチを他の人も使っている場合は、事前に伝えてください。"), L("上書きする"), danger: true);
    }
}
