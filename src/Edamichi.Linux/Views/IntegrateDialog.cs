using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Edamichi.Git;
using Edamichi.Views;

namespace Edamichi.Linux.Views;

/// <summary>取り込みのダイアログで選んだ内容。</summary>
public sealed record IntegrateChoice(string Target, IntegrateGoal Goal, bool Rebase, MergeMode Mode, string? DeliverLocal);

/// <summary>
/// ブランチの取り込み (マージ / リベース) とプルのダイアログ (Windows 版の RepoView.Integrate / RepoView.Pull に相当)。
/// 目的 (相手の最新を取り込む / いまのブランチを相手に入れる) とやり方 (マージ / リベース) を選ぶと、
/// 実際のコミットで「押すとこうなる」の結果の図・要点 (チップ)・コンフリクトの予測を表示する。
/// コミットの読み込み・図の組み立ては Edamichi.Core (IntegrateData / IntegrateScenario) で、Windows 版と同じもの。
/// Windows 版はアニメーションで見せるが、Linux 版は結果の図だけ。
/// </summary>
public sealed class IntegrateDialog
{
    private readonly GitRepo _repo;
    private readonly RefsSnapshot _refs;
    private readonly BranchInfo _cur;
    private readonly bool _pull;
    private readonly Dialog _d;
    private readonly ComboBox? _combo;
    private readonly string? _target;
    private readonly ToggleButton _mergeBtn, _rebaseBtn;
    private readonly ComboBox _modeBox;
    private readonly PreviewBox _preview = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBlock _info;
    private readonly Border? _followCard, _deliverCard;
    private readonly TextBlock _followTitle = new(), _followDesc = new(), _deliverTitle = new(), _deliverDesc = new();

    private IntegrateGoal _goal;
    private bool _rebase;
    private IntegrateData? _data;
    private string? _deliverLocal, _deliverReason;
    private List<string> _conflicts = new();
    private bool _conflictSupported = true;
    private int _changedFiles;
    private int _analyzeReq;
    private readonly TaskCompletionSource _ready = new();

    /// <summary>最初の読み込みと表示が終わったとき (撮影用)。</summary>
    public Task Ready => _ready.Task;
    public Window Window => _d;

    private static readonly string[] MainlineNames = { "main", "master", "develop", "trunk" };

    /// <param name="target">相手のブランチ (null なら選べるようにする)。</param>
    /// <param name="pull">プル: 相手は上流に決まっていて、目的は「取り込む」だけ。</param>
    public IntegrateDialog(GitRepo repo, RefsSnapshot refs, BranchInfo cur, string? target, bool rebase, bool deliver, bool pull = false)
    {
        _repo = repo;
        _refs = refs;
        _cur = cur;
        _pull = pull;
        _target = pull ? cur.Upstream : target;
        _goal = deliver && !pull ? IntegrateGoal.Deliver : IntegrateGoal.Follow;
        _rebase = rebase;
        _d = pull ? new Dialog(Terms.T(L("プル")), Terms.T(L("プル")), 780) : new Dialog(L("ブランチを取り込む"), L("実行"), 780);

        if (pull)
        {
            _d.AddText(L($"{cur.Upstream} の最新を {cur.Name} に取り込みます。先にフェッチしてから取り込むので、下の図 (最後のフェッチ時点) より新しいコミットが入ることもあります。"), dim: true);
        }
        else
        {
            if (_target == null)
            {
                var candidates = refs.Locals.Where(b => !b.IsCurrent).Select(b => b.Name).Concat(refs.Remotes.Select(b => b.Name)).ToList();
                _d.Add(new TextBlock { Text = Terms.T(L("相手のブランチ")), Foreground = Palette.TextDim, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 4) });
                _combo = _d.Add(new ComboBox { ItemsSource = candidates, SelectedItem = DefaultTarget(candidates), MinWidth = 320, Margin = new Thickness(0, 0, 0, 10) });
                _combo.SelectionChanged += (_, _) => _ = AnalyzeAsync();
            }

            // ---- やりたいこと (目的)
            var goals = new Grid { ColumnDefinitions = new ColumnDefinitions("*,10,*"), Margin = new Thickness(0, 0, 0, 10) };
            _followCard = GoalCard(follow: true, _followTitle, _followDesc);
            _deliverCard = GoalCard(follow: false, _deliverTitle, _deliverDesc);
            Grid.SetColumn(_deliverCard, 2);
            goals.Children.Add(_followCard);
            goals.Children.Add(_deliverCard);
            _followCard.PointerPressed += (_, _) => { if (_goal == IntegrateGoal.Follow) return; _goal = IntegrateGoal.Follow; _ = AnalyzeAsync(); };
            _deliverCard.PointerPressed += (_, _) => { if (_goal == IntegrateGoal.Deliver || _deliverReason != null) return; _goal = IntegrateGoal.Deliver; _ = AnalyzeAsync(); };
            _d.Add(goals);
        }

        // ---- やり方 (マージ / リベース) と、マージの方法
        var methodRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        methodRow.Children.Add(new TextBlock { Text = L("やり方"), Foreground = Palette.TextDim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        _mergeBtn = SegButton(Terms.T(L("マージ")), Terms.Tip(L("マージ")));
        _rebaseBtn = SegButton(Terms.T(L("リベース")), Terms.Tip(L("リベース")));
        _mergeBtn.Click += (_, _) => { _rebase = false; Render(); };
        _rebaseBtn.Click += (_, _) => { _rebase = true; Render(); };
        methodRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5), BorderBrush = Palette.BorderBrush, BorderThickness = new Thickness(1), Background = Palette.Bg0,
            Padding = new Thickness(2), VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _mergeBtn, _rebaseBtn } },
        });
        _modeBox = new ComboBox
        {
            Width = 290, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = new[]
            {
                Terms.T(L("標準 (できれば fast-forward)")),
                Terms.T(L("常にマージコミットを作る (--no-ff)")),
                Terms.T(L("スカッシュ (1 つにまとめてステージ)")),
            },
            SelectedIndex = 0,
            IsVisible = !pull,
        };
        ToolTip.SetTip(_modeBox, Terms.T(L("マージの方法")));
        _modeBox.SelectionChanged += (_, _) => Render();
        methodRow.Children.Add(_modeBox);
        _d.Add(methodRow);

        // ---- プレビュー・結果の要点・詳細
        _d.Add(_preview);
        _d.Add(_chips);
        _info = _d.AddText(L("確認しています…"), dim: true);
        _info.FontSize = 11.5;

        _d.Opened += (_, _) => _ = AnalyzeAsync();
        UpdateCards();
    }

    private string Other() => (_combo?.SelectedItem as string ?? _target ?? "").Trim();
    private MergeMode Mode() => _pull ? MergeMode.Default : (MergeMode)Math.Max(0, _modeBox.SelectedIndex);

    private string DefaultTarget(List<string> candidates)
    {
        foreach (var n in MainlineNames)
        {
            var remote = _refs.RemoteNames.Select(r => $"{r}/{n}").FirstOrDefault(candidates.Contains);
            if (remote != null) return remote;
            if (candidates.Contains(n)) return n;
        }
        return candidates.FirstOrDefault() ?? "";
    }

    /// <summary>ダイアログを開いて、OK なら選んだ内容を返す。</summary>
    public async Task<IntegrateChoice?> ShowAsync(Window owner)
    {
        if (!await _d.ShowAsync(owner)) return null;
        var tgt = Other();
        if (tgt.Length == 0) return null;
        return new IntegrateChoice(tgt, _goal, _rebase, Mode(), _deliverLocal);
    }

    /// <summary>テスト用 (--run-dialog): OK を押したことにする。</summary>
    public void Accept()
    {
        if (_d.OkButton.IsEnabled) _d.Close(true);
    }

    internal static ToggleButton SegButton(string text, string? tip)
    {
        var b = new ToggleButton
        {
            Content = new TextBlock { Text = text, FontSize = 12 }, Padding = new Thickness(14, 3), MinHeight = 0,
            CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(0),
        };
        if (tip != null) ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>目的のカード (小さな図・見出し・説明)。</summary>
    private static Border GoalCard(bool follow, TextBlock title, TextBlock desc)
    {
        var icon = new Canvas { Width = 52, Height = 34, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        IBrush blue = GraphCell.BrushFor(0), green = GraphCell.BrushFor(2);
        icon.Children.Add(new Path { Data = Geometry.Parse("M6,26 H44"), Stroke = blue, StrokeThickness = 2 });
        icon.Children.Add(new Path { Data = Geometry.Parse("M6,26 C18,26 18,10 30,10 H44"), Stroke = green, StrokeThickness = 2 });
        icon.Children.Add(new Ellipse { Width = 6.4, Height = 6.4, Fill = blue, [Canvas.LeftProperty] = 40.8, [Canvas.TopProperty] = 22.8 });
        icon.Children.Add(new Ellipse { Width = 6.4, Height = 6.4, Fill = green, [Canvas.LeftProperty] = 40.8, [Canvas.TopProperty] = 6.8 });
        // 追従: 青 (相手) → 緑 (自分) へ上向きの矢印 / 入れる: 緑 → 青へ下向き
        icon.Children.Add(new Path
        {
            Data = Geometry.Parse(follow ? "M36,23 L36,14 M33,17 L36,14 L39,17" : "M36,13 L36,22 M33,19 L36,22 L39,19"),
            Stroke = Palette.Text, StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round,
        });
        title.FontWeight = FontWeight.SemiBold;
        title.FontSize = 12.5;
        title.Foreground = Palette.Text;
        title.TextWrapping = TextWrapping.Wrap;
        desc.FontSize = 11.5;
        desc.Foreground = Palette.TextDim;
        desc.TextWrapping = TextWrapping.Wrap;
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, desc } });
        var card = new Border
        {
            BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(7), Padding = new Thickness(10, 8, 12, 8),
            Background = Palette.Bg0, BorderBrush = Palette.BorderBrush, Child = row, MinHeight = 58, Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(card, follow ? L("いまのブランチに相手の変更を取り込みます (master / main への追従)") : L("相手のブランチに切り替えて、いまのブランチの変更を取り込みます"));
        return card;
    }

    internal static void SetCard(Border b, bool on, bool enabled)
    {
        b.BorderBrush = on ? Palette.Accent : Palette.BorderBrush;
        b.Background = on ? Palette.Select : Palette.Bg0;
        b.Opacity = enabled ? 1 : 0.45;
    }

    private void UpdateCards()
    {
        _mergeBtn.IsChecked = !_rebase;
        _rebaseBtn.IsChecked = _rebase;
        _modeBox.IsVisible = !_pull && !_rebase;
        if (_followCard == null || _deliverCard == null) return;
        var other = Other();
        var otherShort = other.Length == 0 ? L("相手") : other;
        _followTitle.Text = Terms.T(L($"{otherShort} の最新を取り込む"));
        _followDesc.Text = Terms.T(L($"{_cur.Name} を {otherShort} に追従させます。{otherShort} は変わりません"));
        _deliverTitle.Text = Terms.T(L($"{_cur.Name} を {_deliverLocal ?? otherShort} に入れる"));
        _deliverDesc.Text = _deliverReason != null ? Terms.T(_deliverReason)
            : Terms.T(L($"作業が終わったとき。{_deliverLocal} に切り替えてから取り込みます。{_cur.Name} は変わりません"));
        SetCard(_followCard, _goal == IntegrateGoal.Follow, true);
        SetCard(_deliverCard, _goal == IntegrateGoal.Deliver, _deliverReason == null);
    }

    private void AddChip(string text, string kind) => _chips.Children.Add(Chip(text, kind));

    /// <summary>結果の要点 1 つ (kind: ok / warn / bad / lock)。</summary>
    internal static Border Chip(string text, string kind)
    {
        IBrush bg = kind switch { "ok" => Palette.DiffAddBg, "warn" => Palette.BannerWarn, "bad" => Palette.DiffDelBg, _ => Palette.Bg3 };
        IBrush fg = kind switch { "ok" => Palette.DiffAddFg, "warn" => Palette.StModified, "bad" => Palette.DiffDelFg, "lock" => Palette.TextDim, _ => Palette.Text };
        return new Border
        {
            Background = bg, CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(0, 0, 6, 4),
            Child = new TextBlock { Text = (kind == "lock" ? "🔒 " : "") + Terms.T(text), FontSize = 11.5, Foreground = fg },
        };
    }

    /// <summary>データはそのまま、表示 (目的・やり方の組み合わせ) だけを作り直す。</summary>
    private void Render()
    {
        UpdateCards();
        if (_data == null) return;
        var data = _data;
        var sc = IntegrateScenario.Build(data, _goal, _rebase, Mode());
        _preview.Show(sc.Frames);
        _chips.Children.Clear();
        foreach (var (text, kind) in sc.Chips) AddChip(text, kind);
        if (_goal == IntegrateGoal.Deliver && _deliverLocal != null && _refs.Locals.FirstOrDefault(b => b.Name == _deliverLocal) is { Behind: > 0 } lb)
            AddChip(L($"{lb.Name} はリモートより {lb.Behind} 件古い (先にプルがおすすめ)"), "warn");
        if (_pull && data.IncomingCount == 0) AddChip(L("フェッチすると新しいコミットが見つかるかもしれません"), "");
        if (_conflictSupported && _conflicts.Count > 0) AddChip(L($"コンフリクト {_conflicts.Count} ファイル (予測)"), "bad");
        else if (_conflictSupported && !sc.Disabled) AddChip(L("コンフリクトなし (予測)"), "ok");
        _d.OkButton.Content = _pull ? Terms.T(_rebase ? L("プル (リベース)") : L("プル (マージ)")) : Terms.T(sc.OkText);
        _d.OkButton.IsEnabled = !sc.Disabled;

        var conflictText = !_conflictSupported ? L("コンフリクトの予測: この git では使えません (git 2.38 以降で対応)")
            : _conflicts.Count == 0 ? "" : L($"コンフリクトしそうなファイル: {string.Join(", ", _conflicts.Take(5))}{(_conflicts.Count > 5 ? " …" : "")}");
        _info.Text = Terms.T(L($"{data.Other} だけのコミット {data.IncomingCount} 件 ・ {data.Cur} だけのコミット {data.MineCount} 件 ・ 変更ファイル {_changedFiles} 件")
            + (conflictText.Length > 0 ? "\n" + conflictText : ""));
        _info.Foreground = _conflicts.Count > 0 ? Palette.StModified : Palette.TextDim;
    }

    /// <summary>相手や目的が変わったとき: コミットを読み直す。</summary>
    private async Task AnalyzeAsync()
    {
        var req = ++_analyzeReq;
        var other = Other();
        if (other.Length == 0) { _ready.TrySetResult(); return; }
        if (!_pull)
        {
            (_deliverLocal, _deliverReason) = IntegrateData.DeliverTarget(_refs, other, _cur);
            if (_goal == IntegrateGoal.Deliver && _deliverLocal == null) _goal = IntegrateGoal.Follow;
        }
        UpdateCards();
        _info.Text = L("確認しています…");
        var effective = _goal == IntegrateGoal.Deliver ? _deliverLocal! : other;
        var loaded = await IntegrateData.LoadAsync(_repo, _refs, _cur, effective);
        var (supported, files) = await _repo.PredictConflictsAsync("HEAD", effective);
        var changed = await _repo.CountChangedFilesAsync("HEAD", effective);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (req != _analyzeReq) return;
            _data = loaded;
            _conflictSupported = supported;
            _conflicts = files;
            _changedFiles = changed;
            Render();
            _ready.TrySetResult();
        });
    }
}
