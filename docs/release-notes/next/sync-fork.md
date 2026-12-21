<!-- 種類: feat -->
<!-- 書き方は docs/release-notes/README.md -->
### フォークの同期 (Sync fork)
GitHub でフォークしたリポジトリで、フォーク元の更新をアプリから取り込めるようにしました。GitHub のページの「Sync fork」と同じく、GitHub 上でフォークのブランチを更新します。
- ツールバーのリポジトリ名の下に、フォーク元のリポジトリ (クリックでブラウザで開く) と同期ボタンが出ます。フォーク元より遅れているときは「同期 ↓3」のようにコミット数を表示します
- 同期の前に、取り込むコミット数と、fast-forward になるかマージコミットを作るかを表示します。手元のブランチは変わらず、同期したあとでフェッチして、プルを案内します
- リモートやリモートブランチの右クリック、クイック起動 (Ctrl+P) の「フォークを同期」からも使えます
- コンフリクトして GitHub 上で同期できないときは、フォーク元をリモート (upstream) に追加してフェッチし、手元でマージできるようにします

![フォークの同期](shot:ja-dlg-syncfork)

<details><summary>English</summary>

### Sync fork
For repositories forked on GitHub, you can now bring in upstream changes from the app. Like Sync fork on the GitHub page, it updates the fork's branch on GitHub.
- The toolbar shows the upstream repository under the repository name (click to open it in the browser) and a Sync button. When the fork is behind, the button shows how many commits, such as "Sync ↓3"
- Before syncing, the dialog shows how many commits come in and whether it is a fast-forward or a merge commit. Your local branches do not change; the app fetches after the sync and offers to pull
- It is also available from the right-click menu of the remote and its remote branches, and from Sync fork in Quick Launch (Ctrl+P)
- When a conflict prevents syncing on GitHub, the app can add the upstream repository as a remote (upstream) and fetch it so you can merge locally

![Sync fork](shot:en-dlg-syncfork)

</details>
