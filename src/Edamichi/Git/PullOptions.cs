namespace Edamichi.Git;

/// <summary>コミットしていない変更でプルが止まるときに、プルの前にすること。</summary>
public enum PullLocalAction
{
    /// <summary>何もしないでプルする。</summary>
    None,
    /// <summary>スタッシュしてプルし、終わったらスタッシュを取り出す (git stash pop)。</summary>
    StashAndRestore,
    /// <summary>スタッシュしてからプルする (変更はスタッシュに残す)。</summary>
    Stash,
    /// <summary>すべての変更をコミットしてからプルする。</summary>
    Commit,
}

/// <summary>プルの画面の選択肢 (文言)。</summary>
public static class PullOptions
{
    public static (PullFastForward Ff, string Label, string Tip)[] FastForward => new[]
    {
        (PullFastForward.Allow, L("fast-forward を許可 (既定)"), L("自分のコミットがなければ、マージコミットを作らずに位置を進めるだけ。あればマージコミットを作ります")),
        (PullFastForward.Never, L("常にマージコミットを作る (--no-ff)"), L("fast-forward できるときもマージコミットを作ります")),
        (PullFastForward.Only, L("fast-forward だけ (--ff-only)"), L("自分のコミットがあって fast-forward できないときは、プルを中止します")),
    };

    /// <summary>コミットしていない変更があるときの選択肢 (並びは PullLocalAction の StashAndRestore から)。</summary>
    public static (PullLocalAction Action, string Label, string Desc)[] Local => new[]
    {
        (PullLocalAction.StashAndRestore, L("スタッシュしてプルし、終わったら戻す"), L("変更をスタッシュに退避してプルし、終わったらスタッシュを取り出します (git stash pop)。重なる部分はコンフリクトになることがあります (おすすめ)")),
        (PullLocalAction.Stash, L("スタッシュしてからプルする"), L("変更をスタッシュに退避してからプルします。変更はスタッシュに残るので、あとで「スタッシュ適用」で戻せます")),
        (PullLocalAction.Commit, L("コミットしてからプルする"), L("すべての変更 (未追跡のファイルを含む) をコミットしてからプルします。そのコミットも一緒にマージ (リベース) されます")),
    };
}
