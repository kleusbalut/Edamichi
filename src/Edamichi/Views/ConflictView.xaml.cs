using System.Windows;
using System.Windows.Controls;
using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>コンフリクト画面の 1 行。</summary>
public sealed class ConflictRow
{
    public required string Kind { get; init; }   // Common / Block / OursHead / Ours / BaseHead / Base / TheirsHead / Theirs
    public string Text { get; init; } = "";
    public int Block { get; init; } = -1;
    public string OursTip { get; init; } = "";
    public string TheirsTip { get; init; } = "";
    public string SideMark => Kind switch { "Ours" => L("自"), "Theirs" => L("相"), "Base" => L("元"), _ => "" };
}

/// <summary>どちらが「自分」「相手」か (操作の種類によって git の ours/theirs の意味が変わるので文章で示す)。</summary>
public sealed record ConflictSides(string Ours, string Theirs, string? Note);

/// <summary>
/// コンフリクトしたファイルの解決画面。ブロックごとに 自分 / 相手 / 両方 を選ぶか、ファイル全体をどちらかにする。
/// 変更/削除のコンフリクトは「残す / 削除」を選ぶ。
/// </summary>
public partial class ConflictView : UserControl
{
    private int _remaining;

    public ConflictView()
    {
        InitializeComponent();
    }

    public event Action<int, ConflictChoice>? BlockResolved;
    public event Action<bool>? WholeFileRequested;      // true = 自分
    public event Action? KeepFileRequested;
    public event Action? DeleteFileRequested;
    public event Action<int>? MarkResolvedRequested;     // 残りのマーカー数
    public event Action? OpenEditorRequested;

    public void Show(FileItem file, ConflictFile? cf, ConflictSides sides)
    {
        TitleText.Text = Terms.T(L("⚠ コンフリクト: ")) + file.Path;
        OursLegend.Text = L("自分 = ") + Terms.T(sides.Ours);
        TheirsLegend.Text = L("相手 = ") + Terms.T(sides.Theirs);
        SideNote.Text = Terms.T(sides.Note ?? "");
        SideNote.Visibility = string.IsNullOrEmpty(sides.Note) ? Visibility.Collapsed : Visibility.Visible;
        AllOursBtn.ToolTip = Terms.T(L($"このファイルを {sides.Ours} の内容にして解決します (git checkout --ours)"));
        AllTheirsBtn.ToolTip = Terms.T(L($"このファイルを {sides.Theirs} の内容にして解決します (git checkout --theirs)"));

        var code = file.ConflictCode ?? "UU";
        bool deleteConflict = code is "UD" or "DU" or "DD" || (cf == null && code is "AU" or "UA");
        WholeButtons.Visibility = deleteConflict ? Visibility.Collapsed : Visibility.Visible;
        DeleteButtons.Visibility = deleteConflict ? Visibility.Visible : Visibility.Collapsed;

        if (deleteConflict)
        {
            _remaining = 0;
            RemainText.Text = "";
            ResolvedBtn.Visibility = Visibility.Collapsed;
            ExplainText.Text = Terms.T(code switch
            {
                "UD" => L($"相手 ({sides.Theirs}) ではこのファイルが削除され、自分 ({sides.Ours}) では変更されています。ファイルを残すか削除するかを選んでください。"),
                "DU" => L($"自分 ({sides.Ours}) ではこのファイルが削除され、相手 ({sides.Theirs}) では変更されています。ファイルを残すか削除するかを選んでください。"),
                "DD" => L("両方でファイルが削除 (または名前変更) されています。「ファイルを削除」で解決できます。"),
                _ => L("片方だけで追加されたファイルです。残すか削除するかを選んでください。"),
            });
            Rows.ItemsSource = null;
            Placeholder.Text = Terms.T(L("このコンフリクトは行の内容ではなく、ファイルを残すか消すかの違いです。"));
            Placeholder.Visibility = Visibility.Visible;
            return;
        }

        ResolvedBtn.Visibility = Visibility.Visible;
        _remaining = cf?.ConflictCount ?? 0;
        int total = _remaining;
        RemainText.Text = _remaining > 0 ? L($"残り {_remaining} か所") : L("✓ すべて解決済み");
        ExplainText.Text = Terms.T(_remaining > 0
            ? L("自分と相手の両方で同じ箇所が変更されています。下のブロックごとに使う内容を選ぶか、エディタで直接編集してから「解決済みにする」を押してください。")
            : L("コンフリクトの印 (<<<<<<< / >>>>>>>) はもう残っていません。内容を確認して「解決済みにする」を押してください。"));

        var rows = new List<ConflictRow>();
        if (cf != null)
        {
            foreach (var s in cf.Segments)
            {
                if (!s.IsConflict)
                {
                    foreach (var l in s.Lines) rows.Add(new ConflictRow { Kind = "Common", Text = Clean(l) });
                    continue;
                }
                rows.Add(new ConflictRow
                {
                    Kind = "Block", Block = s.ConflictIndex,
                    Text = Terms.T(L($"コンフリクト {s.ConflictIndex + 1} / {total}")),
                    OursTip = Terms.T(L($"このブロックを {sides.Ours} の内容にします")),
                    TheirsTip = Terms.T(L($"このブロックを {sides.Theirs} の内容にします")),
                });
                rows.Add(new ConflictRow { Kind = "OursHead", Text = L("▼ 自分: ") + Terms.T(sides.Ours) + Suffix(s.OursLabel) });
                foreach (var l in s.Ours) rows.Add(new ConflictRow { Kind = "Ours", Text = Clean(l) });
                if (s.Ours.Count == 0) rows.Add(new ConflictRow { Kind = "Ours", Text = L("(この部分は空です — 削除されています)") });
                if (s.Base.Count > 0)
                {
                    rows.Add(new ConflictRow { Kind = "BaseHead", Text = L("▼ 変更前 (共通の元)") });
                    foreach (var l in s.Base) rows.Add(new ConflictRow { Kind = "Base", Text = Clean(l) });
                }
                rows.Add(new ConflictRow { Kind = "TheirsHead", Text = L("▼ 相手: ") + Terms.T(sides.Theirs) + Suffix(s.TheirsLabel) });
                foreach (var l in s.Theirs) rows.Add(new ConflictRow { Kind = "Theirs", Text = Clean(l) });
                if (s.Theirs.Count == 0) rows.Add(new ConflictRow { Kind = "Theirs", Text = L("(この部分は空です — 削除されています)") });
                rows.Add(new ConflictRow { Kind = "Common", Text = "" });
            }
        }
        Rows.ItemsSource = rows;
        Placeholder.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Text = L("ファイルを読み込めませんでした");
        // 最初の未解決ブロックへ
        var first = rows.FirstOrDefault(r => r.Kind == "Block");
        if (first != null) Rows.ScrollIntoView(first);
    }

    private static string Suffix(string markerLabel) =>
        string.IsNullOrWhiteSpace(markerLabel) ? "" : $"   ({markerLabel})";

    private static string Clean(string line) => line.TrimEnd('\r', '\n').Replace("\t", "    ");

    private void OnBlockButton(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ConflictRow row } b) return;
        var choice = (string)b.Tag switch
        {
            "ours" => ConflictChoice.Ours,
            "theirs" => ConflictChoice.Theirs,
            "both1" => ConflictChoice.OursThenTheirs,
            _ => ConflictChoice.TheirsThenOurs,
        };
        BlockResolved?.Invoke(row.Block, choice);
    }

    private void OnAllOurs(object sender, RoutedEventArgs e) => WholeFileRequested?.Invoke(true);
    private void OnAllTheirs(object sender, RoutedEventArgs e) => WholeFileRequested?.Invoke(false);
    private void OnKeepFile(object sender, RoutedEventArgs e) => KeepFileRequested?.Invoke();
    private void OnDeleteFile(object sender, RoutedEventArgs e) => DeleteFileRequested?.Invoke();
    private void OnMarkResolved(object sender, RoutedEventArgs e) => MarkResolvedRequested?.Invoke(_remaining);
    private void OnOpenEditor(object sender, RoutedEventArgs e) => OpenEditorRequested?.Invoke();
}
