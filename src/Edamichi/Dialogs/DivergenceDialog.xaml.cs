using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Edamichi.Git;

namespace Edamichi.Dialogs;

/// <summary>分岐の解決方法。</summary>
public enum DivergenceAction
{
    /// <summary>1. マージで取り込む。</summary>
    Merge,
    /// <summary>2. リベースで取り込む (同じ変更のコミットは git が自動で除く)。</summary>
    Rebase,
    /// <summary>3. リモートに合わせてから、選んだ手元のコミットだけを載せ直す。</summary>
    Replant,
    /// <summary>4. リモートに合わせる (手元だけのコミットはスタッシュの「Edamichi 退避」に残る)。</summary>
    MatchRemote,
    /// <summary>5. 手元の内容でリモートを上書き。</summary>
    ForcePush,
    /// <summary>6. リモートの新しいコミットを手元に取り込んでから上書き。</summary>
    TakeRemoteThenForce,
}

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

    public DivergenceDialog(Window? owner, DivergenceInfo info, int dirtyFiles, bool preferRebase)
    {
        InitializeComponent();
        Owner = owner;
        _info = info;
        _dirtyFiles = dirtyFiles;
        NativeMethods.UseDarkTitleBar(this);
        Title = Terms.T(L("分岐の解決"));

        _recommended = Recommend(info, preferRebase);

        TitleText.Text = Terms.T(L($"{info.LocalBranch} と {info.Upstream} が分岐しています (↑{info.LocalCommits.Count} ↓{info.RemoteCommits.Count})"));
        DiagnosisText.Text = Terms.T(Diagnose(info));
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

    public DivergenceAction Action { get; private set; }
    public bool Backup => BackupCheck.IsChecked == true;
    public bool Stash => _dirtyFiles > 0 && StashCheck.IsChecked == true;

    // ------------------------------------------------------------------ 診断とおすすめ

    private static string Diagnose(DivergenceInfo i) => i.Kind switch
    {
        DivergenceKind.Normal =>
            L($"普通の分岐です。手元に {i.LocalCommits.Count} 件、リモートに {i.RemoteCommits.Count} 件、それぞれ別の新しいコミットがあります (歴史の書き換えではありません)。") +
            L("両方を残して取り込めば大丈夫です。"),
        DivergenceKind.RemoteRewritten =>
            L("リモート側で歴史が書き換えられています。誰かがリベースやアメンドをして強制プッシュしたと考えられます。") +
            L($"手元の {i.Matched} 件のコミットは、リモートでは作り直された別のコミットになっています。") +
            (i.LocalUnique > 0 ? L($"手元だけの新しいコミットが {i.LocalUnique} 件あるので、それを残すのがポイントです。")
                               : L("手元だけの新しいコミットはないので、リモートに合わせれば失うものはありません。")),
        _ =>
            L("手元で歴史を書き換えています (アメンドやリベースをして、まだプッシュしていない状態です)。") +
            L($"リモートには書き換え前のコミットが {i.Matched} 件あります。") +
            (i.RemoteUnique > 0 ? L($"ただし、リモートには他の人が追加した新しいコミットが {i.RemoteUnique} 件あるので、上書きする前に取り込む必要があります。")
                                : L("リモートだけの新しいコミットはないので、手元の内容で上書きできます (このブランチを自分しか使っていない場合)。")),
    };

    private static DivergenceAction Recommend(DivergenceInfo i, bool preferRebase) => i.Kind switch
    {
        DivergenceKind.Normal => preferRebase ? DivergenceAction.Rebase : DivergenceAction.Merge,
        DivergenceKind.RemoteRewritten => i.LocalUnique == 0 ? DivergenceAction.MatchRemote : DivergenceAction.Replant,
        _ => i.RemoteUnique == 0 ? DivergenceAction.ForcePush : DivergenceAction.TakeRemoteThenForce,
    };

    // ------------------------------------------------------------------ 選択肢

    private void BuildOptions()
    {
        var i = _info;
        bool rewritten = i.Kind != DivergenceKind.Normal;
        int sameMsg = i.LocalCommits.Count(c => c.Relation == CommitRelation.SameMessage);
        var defs = new (DivergenceAction A, string Title, string Desc)[]
        {
            (DivergenceAction.Merge, L("1. マージで取り込む"),
                L("両方のコミットをそのまま残して統合します。何も消えないので一番安全です。")),
            (DivergenceAction.Rebase, L("2. リベースで取り込む"),
                L("手元のコミットをリモートの先頭に付け替えて、履歴を一直線にします。リモートと同じ変更のコミットは自動で取り除かれます。")),
            (DivergenceAction.Replant, L("3. 選んだコミットだけをリモートの上に載せ直す"),
                L("ブランチをリモートと同じ状態にしてから、左で選んだ手元のコミットだけをチェリーピックします。")),
            (DivergenceAction.MatchRemote, L("4. リモートに合わせる"),
                L("手元のブランチをリモートと同じ状態にします (git reset --hard)。手元だけのコミットはスタッシュの「Edamichi 退避」に残ります。")),
            (DivergenceAction.ForcePush, L("5. 手元の内容でリモートを上書き"),
                L("リモートのブランチを手元と同じ状態にします (強制プッシュ)。確認した後に誰かがプッシュしていた場合は止まります。")),
            (DivergenceAction.TakeRemoteThenForce, L("6. リモートの新しいコミットを取り込んでから上書き"),
                L("右で選んだリモートのコミットを手元にチェリーピックしてから、手元の内容でリモートを上書きします。")),
        };

        foreach (var (a, title, desc) in defs)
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
        if (rewritten) SetWarn(DivergenceAction.Merge, L("⚠ 歴史の書き換えが原因なので、同じ内容のコミットが新旧 2 つずつ履歴に残ってしまいます。"));
        if (sameMsg > 0) SetWarn(DivergenceAction.Rebase, L($"⚠ 内容が一部違う同名のコミットが {sameMsg} 件あり、コンフリクトになる可能性があります。"));
        if (i.LocalUnique > 0) SetWarn(DivergenceAction.MatchRemote, L($"⚠ 手元だけの新しいコミット {i.LocalUnique} 件はブランチから外れます (スタッシュの「Edamichi 退避」からあとで戻せます)。"));
        if (i.RemoteUnique > 0) SetWarn(DivergenceAction.ForcePush, L($"⚠ リモートだけの新しいコミット {i.RemoteUnique} 件が消えます。共有ブランチでは使わないでください。"));
        SetWarn(DivergenceAction.TakeRemoteThenForce, L("⚠ リモートの履歴を書き換えます。同じブランチを使っている人には、取り込み直してもらう必要があります。"));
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
        Action = (DivergenceAction)(_radios.FirstOrDefault(r => r.IsChecked == true)?.Tag ?? _recommended);
        LocalList.Tag = Action == DivergenceAction.Replant;
        RemoteList.Tag = Action == DivergenceAction.TakeRemoteThenForce;
        var lines = BuildCommands().Select(c => "$ " + GitRunner.Display(c)).ToList();
        if (Backup)
            lines.Insert(0, L($"# 今の状態 ({_info.LocalSha[..8]}) をスタッシュに退避 (git commit-tree で記録用のコミットを作り、git stash store で登録)"));
        CommandText.Text = string.Join("\n", lines);
        RunButton.Content = Terms.T(Action switch
        {
            DivergenceAction.Merge => L("マージする"),
            DivergenceAction.Rebase => L("リベースする"),
            DivergenceAction.Replant => L("載せ直す"),
            DivergenceAction.MatchRemote => L("リモートに合わせる"),
            _ => L("上書きプッシュする"),
        });
        FooterNote.Text = Terms.T(Backup
            ? L("失敗しても、スタッシュの「Edamichi 退避」から今の状態に戻せます。")
            : L("⚠ 退避せずに実行します。"));
    }

    public IReadOnlyList<string> SelectedLocalOldestFirst =>
        _info.LocalCommits.Where(c => c.Selected && !c.IsMerge).Reverse().Select(c => c.Sha).ToList();

    public IReadOnlyList<string> SelectedRemoteOldestFirst =>
        _info.RemoteCommits.Where(c => c.Selected && !c.IsMerge).Reverse().Select(c => c.Sha).ToList();

    /// <summary>実行するコマンドの並び (表示と実行で同じものを使う)。</summary>
    public List<string[]> BuildCommands()
    {
        var i = _info;
        var list = new List<string[]>();
        if (Stash) list.Add(new[] { "stash", "push", "-u", "-m", L("分岐の解決の前に一時退避") });
        switch (Action)
        {
            case DivergenceAction.Merge:
                list.Add(new[] { "merge", "--no-edit", i.Upstream });
                break;
            case DivergenceAction.Rebase:
                list.Add(new[] { "rebase", i.Upstream });
                break;
            case DivergenceAction.Replant:
                list.Add(new[] { "reset", "--hard", i.Upstream });
                var sel = SelectedLocalOldestFirst;
                if (sel.Count > 0) list.Add(new[] { "cherry-pick" }.Concat(sel).ToArray());
                break;
            case DivergenceAction.MatchRemote:
                list.Add(new[] { "reset", "--hard", i.Upstream });
                break;
            case DivergenceAction.ForcePush:
                list.Add(GitRepo.ForcePushArgs(i.Remote, i.LocalBranch, i.RemoteBranch, i.UpstreamSha));
                break;
            case DivergenceAction.TakeRemoteThenForce:
                var rsel = SelectedRemoteOldestFirst;
                if (rsel.Count > 0) list.Add(new[] { "cherry-pick" }.Concat(rsel).ToArray());
                list.Add(GitRepo.ForcePushArgs(i.Remote, i.LocalBranch, i.RemoteBranch, i.UpstreamSha));
                break;
        }
        if (Stash) list.Add(new[] { "stash", "pop" });
        return list;
    }

    private void OnRun(object sender, RoutedEventArgs e)
    {
        bool destructive = Action is DivergenceAction.MatchRemote or DivergenceAction.Replant or DivergenceAction.ForcePush or DivergenceAction.TakeRemoteThenForce;
        if (destructive && !Backup &&
            !PromptDialog.Confirm(this, L("退避なしで実行"), L("今の状態を退避せずに、コミットを外したり上書きしたりします。元に戻せなくなる可能性があります。続けますか？"), L("続ける"), danger: true))
            return;
        if (Action is DivergenceAction.ForcePush or DivergenceAction.TakeRemoteThenForce &&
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
