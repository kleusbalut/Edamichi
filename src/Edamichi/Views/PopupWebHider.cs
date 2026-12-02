namespace Edamichi.Views;

/// <summary>
/// WebView2 は WPF の上に重なって描かれるため、ポップアップ (クイック起動・通知・更新) を出している間は画面の WebView2 を隠す。
/// 隠した画面を覚えておき、閉じたときはその画面を元に戻す。
/// (閉じたときの「今のタブ」を戻すと、ポップアップからほかのタブへ切り替えたときに、元のタブの Issue / プルリクエストの本文などが
///  隠れたまま残り、アプリを起動し直すまで表示されなくなっていた)
/// 画面に依存しないので Core からも使える (T = 画面)。
/// </summary>
public sealed class PopupWebHider<T> where T : class
{
    private readonly HashSet<T> _hidden = new(ReferenceEqualityComparer.Instance);
    private readonly Action<T, bool> _setHidden;

    public PopupWebHider(Action<T, bool> setHidden) => _setHidden = setHidden;

    /// <summary>いま隠している画面の数 (テスト用)。</summary>
    public int HiddenCount => _hidden.Count;

    /// <summary>ポップアップを出す: いまの画面の WebView2 を隠す。</summary>
    public void Hide(T? view)
    {
        if (view != null && _hidden.Add(view)) _setHidden(view, true);
    }

    /// <summary>ポップアップを閉じた: 隠したすべての画面を戻す (閉じた時点で別のタブが選ばれていても)。</summary>
    public void RestoreAll()
    {
        if (_hidden.Count == 0) return;
        var views = _hidden.ToList();
        _hidden.Clear();
        foreach (var v in views) _setHidden(v, false);
    }
}
