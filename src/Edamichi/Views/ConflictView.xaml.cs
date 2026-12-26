using System.Windows;
using System.Windows.Controls;
using Edamichi.Git;

namespace Edamichi.Views;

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

        var deleteText = sides.DeleteConflictText(file, cf);
        bool deleteConflict = deleteText != null;
        WholeButtons.Visibility = deleteConflict ? Visibility.Collapsed : Visibility.Visible;
        DeleteButtons.Visibility = deleteConflict ? Visibility.Visible : Visibility.Collapsed;

        if (deleteConflict)
        {
            _remaining = 0;
            RemainText.Text = "";
            ResolvedBtn.Visibility = Visibility.Collapsed;
            ExplainText.Text = Terms.T(deleteText!);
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

        var rows = cf == null ? new List<ConflictRow>() : ConflictRow.Build(cf, sides);
        Rows.ItemsSource = rows;
        Placeholder.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Placeholder.Text = L("ファイルを読み込めませんでした");
        // 最初の未解決ブロックへ
        var first = rows.FirstOrDefault(r => r.Kind == "Block");
        if (first != null) Rows.ScrollIntoView(first);
    }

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
