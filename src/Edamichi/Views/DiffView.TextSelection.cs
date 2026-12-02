using Edamichi.Git;

namespace Edamichi.Views;

/// <summary>
/// 差分の文字列の選択 (ListTextSelection): ドラッグで文字単位に選んでコピーできる。
/// クリック (ドラッグしない) はこれまでどおり行の選択 (行単位のステージ)。
/// 左右表示では、ドラッグを始めた側 (変更前 / 変更後) だけを選ぶ。
/// </summary>
public partial class DiffView
{
    private ListTextSelection _textSel = null!;

    private void InitTextSelection() =>
        _textSel = new ListTextSelection(Lines, RowText, side => !_sideBySide ? "text" : side == 0 ? "lText" : "rText");

    /// <summary>表示する行が変わった (Render / Clear のあと): 選択を消す。</summary>
    private void ResetTextSelection()
    {
        _textSel.HorizontalAutoScroll = !_sideBySide;   // 左右表示は折り返すので横にはスクロールしない
        _textSel.Reset();
    }

    /// <summary>ドラッグで選んだ文字列 (選んでいなければ null)。</summary>
    public string? SelectedText => _textSel.SelectedText;

    /// <summary>行の文字列 (選べる行だけ。ハンクの見出し・注記・左右表示で空の側は null)。side: 0 = 統合 / 左、1 = 右。</summary>
    private static string? RowText(object item, int side) => item switch
    {
        DiffLine l when l.Kind is DiffLineKind.Add or DiffLineKind.Delete or DiffLineKind.Context => l.Text,
        SideRow r when !r.IsHunk && !r.IsInfo => side == 0 ? r.Left?.Text : r.Right?.Text,
        _ => null,
    };

    // ---- テスト用: 行 fromRow の fromOffset から、行 toRow の toOffset までを選ぶ (side: 0 = 統合 / 左、1 = 右)
    public string? SelectTextForTest(int fromRow, int fromOffset, int toRow, int toOffset, int side = 0) =>
        _textSel.SelectForTest(fromRow, fromOffset, toRow, toOffset, side);
}
