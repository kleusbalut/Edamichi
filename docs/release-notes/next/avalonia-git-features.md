<!-- 種類: feat -->
<!-- 書き方は docs/release-notes/README.md -->
### Linux・Mac 版で使える git の機能を Windows 版にそろえる (試験的)
Linux・Mac 版に、次の機能を追加しました。
- ワークツリーの追加・削除・タブで開く、サブモジュールの中の変更のステージとコミット、ブランチのピン留め
- 手元とリモートが分岐したときの、原因の説明とおすすめの対応。プルの前に、コミットしていない変更をどうするかも選べます
- 直前のコミットの修正 (アメンド)、左右の差分、変更ファイルのツリー表示、コミットの検索、戻る / 進む
- コミットの時点のファイルも見られるファイルの画面、.gitignore のエディタ、大きなファイルの確認、リモートの設定と管理
- マージ・リベース・プルの結果のプレビューは、アニメーションで見られます

<details><summary>English</summary>

### Git features on Linux and Mac now match Windows (experimental)
The Linux and Mac versions gain the following.
- Add, remove and open worktrees; stage and commit changes inside submodules; pin branches
- When your branch and the remote have diverged, an explanation of the cause and a recommended fix. Before a pull, you can also choose what to do with uncommitted changes
- Amend the last commit, side-by-side diffs, a tree view of changed files, commit search, and back / forward
- A file view that can also show the files at any commit, a .gitignore editor, a check for large files, and remote setup and management
- Merge, rebase and pull previews are now animated

</details>
