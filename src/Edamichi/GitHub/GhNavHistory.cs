namespace Edamichi.GitHub;

/// <summary>
/// プルリクエスト / Issue 画面で開いた項目の履歴 (ブラウザの「戻る」「進む」に相当)。
/// 画面に依存しないので、表示側は「開いた」ことを <see cref="Visit"/> で知らせ、
/// 戻る・進むでは <see cref="Move"/> が返した項目を開く (開いたときの <see cref="Visit"/> は何もしない)。
/// </summary>
public sealed class GhNavHistory
{
    /// <summary>履歴の 1 件 (番号と、プルリクエストか Issue か)。</summary>
    public readonly record struct Entry(int Number, bool IsPull);

    private readonly List<Entry> _items = new();
    private int _pos = -1;

    /// <summary>覚えておく件数 (古いものから捨てる)。</summary>
    public int Limit { get; init; } = 100;

    public bool CanGoBack => _pos > 0;
    public bool CanGoForward => _pos >= 0 && _pos < _items.Count - 1;
    public Entry? Current => _pos >= 0 ? _items[_pos] : null;
    public IReadOnlyList<Entry> Items => _items;

    /// <summary>
    /// 項目を開いた。今の位置と同じ項目 (読み直し・戻る/進むで開いたもの) なら何もしない。
    /// 違う項目なら、今の位置より先 (進む側) を捨てて末尾に足す (ブラウザと同じ)。
    /// </summary>
    public void Visit(int number, bool isPull)
    {
        var e = new Entry(number, isPull);
        if (Current == e) return;
        if (_pos < _items.Count - 1) _items.RemoveRange(_pos + 1, _items.Count - _pos - 1);
        _items.Add(e);
        if (_items.Count > Math.Max(Limit, 1)) _items.RemoveAt(0);
        _pos = _items.Count - 1;
    }

    /// <summary>delta = -1 で戻る、+1 で進む。移動できれば位置を動かして移動先を返す (できなければ null)。</summary>
    public Entry? Move(int delta)
    {
        int to = _pos + delta;
        if (delta == 0 || _pos < 0 || to < 0 || to >= _items.Count) return null;
        _pos = to;
        return _items[_pos];
    }

    /// <summary>履歴を消す (リポジトリやアカウントが変わったときなど)。</summary>
    public void Clear()
    {
        _items.Clear();
        _pos = -1;
    }
}
