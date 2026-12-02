namespace Edamichi.Views;

/// <summary>
/// リポジトリの画面の「戻る」「進む」の履歴 (ブラウザと同じ)。画面に依存しないので Core からも使える。
/// 1 件 = どの画面 (View: changes / history / files / pulls / issues) の、何を見ていたか (Key: コミットの SHA・ファイルのパス・番号)。
/// </summary>
public sealed class ViewNavHistory
{
    public readonly record struct Entry(string View, string? Key);

    private readonly List<Entry> _items = new();
    private int _pos = -1;

    /// <summary>覚えておく件数 (古いものから捨てる)。</summary>
    public int Limit { get; init; } = 200;

    public bool CanGoBack => _pos > 0;
    public bool CanGoForward => _pos >= 0 && _pos < _items.Count - 1;
    public Entry? Current => _pos >= 0 ? _items[_pos] : null;
    public IReadOnlyList<Entry> Items => _items;

    /// <summary>
    /// 新しい場所を開いた。今の位置と同じなら何もしない。違えば、今の位置より先 (進む側) を捨てて末尾に足す。
    /// replace = true なら、同じ画面の中での選択の変更として今の位置を書き換える (一覧を矢印キーで動いたときなどに、履歴が増えすぎないように)。
    /// 今の位置が同じ画面で、まだ何も選んでいない (Key = null) ときも書き換える。
    /// </summary>
    public void Visit(string view, string? key, bool replace = false)
    {
        var e = new Entry(view, key);
        if (Current == e) return;
        if (Current is { } cur && cur.View == view && (replace || cur.Key == null))
        {
            _items[_pos] = e;
            return;
        }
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

    public void Clear()
    {
        _items.Clear();
        _pos = -1;
    }
}
