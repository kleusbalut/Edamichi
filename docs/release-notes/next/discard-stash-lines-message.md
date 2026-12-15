<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### 変更を失うことがある 4 つの不具合
コミットしていない変更やスタッシュが、気づかないうちに消えたり壊れたりすることがありました。
- **名前に `[ ]` `*` `?` のあるファイルの破棄**: 「pages/[id].tsx」の変更を破棄すると、「pages/i.tsx」の変更まで破棄されていました (未追跡のファイルなら削除されていました)。ステージ・ステージ解除・コンフリクトの「こちらを採用」も、選んだファイルだけを対象にします
- **分岐の解決**: コミットしていない変更の退避を選んでも、退避するものがなかったとき (サブモジュールの中だけの変更など)、前からあった別のスタッシュを取り出して消していました
- **末尾に改行のないファイルの行単位のステージ・破棄**: 最後の行を書き換えて片方の行だけを選ぶと、2 つの行が「old lastnew last」のように 1 行につながっていました
- **`#` で始まるコミットメッセージ**: 「#42 を修正」のように `#` で始まる行が、コミットから消えていました (概要がそれだけのときはコミットできませんでした)。アメンドで前のメッセージを入れるときも消しません

<details><summary>English</summary>

### Four bugs that could lose changes
Uncommitted changes and stashes could be lost or corrupted without notice.
- **Discarding files with `[ ]` `*` `?` in the name**: discarding changes in "pages/[id].tsx" also discarded changes in "pages/i.tsx" (and deleted it if it was untracked). Staging, unstaging and taking one side of a conflict now also act on the selected files only
- **Resolve divergence**: when stashing uncommitted changes was selected but there was nothing to stash (for example changes only inside a submodule), an unrelated older stash was popped and dropped
- **Staging or discarding lines in a file with no newline at the end**: after editing the last line and selecting only one of the two lines, they were joined into one line such as "old lastnew last"
- **Commit messages starting with `#`**: lines starting with `#`, such as "#42 fix", were removed from the commit (and the commit failed when the summary was the only line). They are also kept when Amend fills in the previous message

</details>
