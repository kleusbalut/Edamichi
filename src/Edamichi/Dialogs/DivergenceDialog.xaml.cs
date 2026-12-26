using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Git;

namespace Edamichi.Dialogs;

/// <summary>
/// 「Branch が分岐しているため fast-forward できません」のときの解決画面。
/// 両側のコミットを並べ、原因 (普通の分岐 / リモートで書き換え / 手元で書き換え) と、おすすめの対応を示す。
/// </summary>
public partial class DivergenceDialog : Window
{
    private readonly DivergenceInfo _info;
    private readonly int _dirtyFiles;
    private readonly List<RadioButton> _radios = new();
    private readonly Dictionary<DivergenceAction, TextBlock> _warnings = new();
    private readonly DivergenceAction _recommended;
    private readonly DivergencePlan _plan;

    public DivergenceDialog(Window? owner, DivergenceInfo info, int dirtyFiles, bool preferRebase)
    {
        InitializeComponent();
        Owner = owner;
        _info = info;
        _dirtyFiles = dirtyFiles;
        NativeMethods.UseDarkTitleBar(this);
        Title = Terms.T(L("分岐の解決"));

        _plan = new DivergencePlan(info, preferRebase, dirtyFiles);
        _recommended = _plan.Recommended;

        TitleText.Text = Terms.T(L($"{info.LocalBranch} と {info.Upstream} が分岐しています (↑{info.LocalCommits.Count} ↓{info.RemoteCommits.Count})"));
        DiagnosisText.Text = Terms.T(_plan.Diagnosis);
        BaseText.Text = info.MergeBase != null
            ? Terms.T(L($"分岐点: {info.MergeBase[..8]} 「{info.MergeBaseSubject}」 — ここから先が両側で別々になっています"))
            : Terms.T(L("共通の分岐点がありません (まったく別の履歴です)"));
        LocalHeader.Text = Terms.T(L($"手元だけにあるコミット ({info.LocalBranch} ↑{info.LocalCommits.Count})"));
        RemoteHeader.Text = Terms.T(L($"リモートだけにあるコミット ({info.Upstream} ↓{info.RemoteCommits.Count})"));
        LocalList.ItemsSource = info.LocalCommits;
        RemoteList.ItemsSource = info.RemoteCommits;
        foreach (var c in info.LocalCommits.Concat(info.RemoteCommits))
            c.PropertyChanged += (_, _) => UpdateAll();

        BackupCheck.Content = Terms.T(L($"実行前に、今の状態 ({info.LocalSha[..8]}) をスタッシュに退避する (スタッシュ一覧に「{GitRepo.BackupPrefix} {info.LocalBranch} …」として残り、いつでも戻せます)"));
        if (dirtyFiles > 0)
        {
            StashCheck.Visibility = Visibility.Visible;
            StashCheck.Content = Terms.T(L($"コミットしていない変更 ({dirtyFiles} ファイル) を一時的にスタッシュし、終わったら戻す"));
        }

        BuildOptions();
        UpdateAll();
    }

    /// <summary>選んだ解決方法と、その実行。</summary>
    public DivergencePlan Plan => _plan;
    private DivergenceAction Action => _plan.Action;
    private bool Backup => _plan.Backup;

    // ------------------------------------------------------------------ 診断とおすすめ

    // ------------------------------------------------------------------ 選択肢

    private void BuildOptions()
    {
        foreach (var (a, title, desc) in _plan.Options)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = Terms.T(title), FontWeight = FontWeights.SemiBold });
            if (a == _recommended)
            {
                head.Children.Add(new Border
                {
                    Background = (Brush)FindResource("Accent"),
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(6, 0, 6, 1),
                    Margin = new Thickness(8, 0, 0, 0),
                    Child = new TextBlock { Text = L("おすすめ"), FontSize = 11, Foreground = Brushes.White },
                });
            }
            var body = new StackPanel();
            body.Children.Add(head);
            body.Children.Add(new TextBlock
            {
                Text = Terms.T(desc), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
                Foreground = (Brush)FindResource("TextDim"), FontSize = 11.5,
            });
            var warn = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, FontSize = 11.5,
                Foreground = (Brush)FindResource("St.Modified"), Visibility = Visibility.Collapsed,
            };
            body.Children.Add(warn);
            _warnings[a] = warn;

            var rb = new RadioButton { Content = body, Tag = a, IsChecked = a == _recommended, Margin = new Thickness(0, 4, 0, 4), ToolTip = Terms.Tip(title + desc) };
            rb.Checked += OnOptionChanged;
            _radios.Add(rb);
            Options.Children.Add(rb);
        }

        // 状況に応じた注意
        foreach (var a in _warnings.Keys) if (_plan.Warning(a) is { } warning) SetWarn(a, warning);
    }

    private void SetWarn(DivergenceAction a, string text)
    {
        _warnings[a].Text = Terms.T(text);
        _warnings[a].Visibility = Visibility.Visible;
    }

    private void OnOptionChanged(object sender, RoutedEventArgs e) => UpdateAll();

    private void UpdateAll()
    {
        if (_radios.Count == 0) return;
        _plan.Action = (DivergenceAction)(_radios.FirstOrDefault(r => r.IsChecked == true)?.Tag ?? _recommended);
        _plan.Backup = BackupCheck.IsChecked == true;
        _plan.Stash = _dirtyFiles > 0 && StashCheck.IsChecked == true;
        LocalList.Tag = Action == DivergenceAction.Replant;
        RemoteList.Tag = Action == DivergenceAction.TakeRemoteThenForce;
        var lines = _plan.BuildCommands().Select(c => "$ " + GitRunner.Display(c)).ToList();
        if (Backup)
            lines.Insert(0, L($"# 今の状態 ({_info.LocalSha[..8]}) をスタッシュに退避 (git commit-tree で記録用のコミットを作り、git stash store で登録)"));
        CommandText.Text = string.Join("\n", lines);
        RunButton.Content = Terms.T(_plan.RunText);
        FooterNote.Text = Terms.T(Backup
            ? L("失敗しても、スタッシュの「Edamichi 退避」から今の状態に戻せます。")
            : L("⚠ 退避せずに実行します。"));
    }

    private void OnRun(object sender, RoutedEventArgs e)
    {
        if (_plan.Destructive && !Backup &&
            !PromptDialog.Confirm(this, L("退避なしで実行"), L("今の状態を退避せずに、コミットを外したり上書きしたりします。元に戻せなくなる可能性があります。続けますか？"), L("続ける"), danger: true))
            return;
        if (_plan.Overwrites &&
            !PromptDialog.Confirm(this, L("上書きプッシュ"), L($"リモートの {_info.Upstream} を手元の内容で上書きします。\nこのブランチを他の人も使っている場合は、事前に伝えてください。"), L("上書きする"), danger: true))
            return;
        DialogResult = true;
    }

    // ---- テスト用: 指定の選択肢を選ぶ
    public void SelectForTest(DivergenceAction a)
    {
        foreach (var r in _radios) r.IsChecked = (DivergenceAction)r.Tag == a;
    }
}
