<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### 更新とタブの切り替えで、読み直し・フェッチが抜けることがあった
- 上部の「更新」を押しても、裏の自動更新の途中だと、プルリクエスト / Issue の一覧と表示中の画面が読み直されないことがありました。いまの読み直しが終わってから、必ず読み直すようにしました
- しばらく見ていなかったタブに切り替えたとき (前回のフェッチから自動フェッチの間隔を過ぎていたとき)、フェッチされないことがありました。手元の読み直しのあとにフェッチするようにしました。手でフェッチした直後は、切り替えても自動ではフェッチしません

<details><summary>English</summary>

### Refresh and tab switching sometimes skipped reloading or fetching
- Pressing Refresh at the top sometimes did not reload the pull request / issue list and the open item when a background auto-refresh was in progress. It now always reloads after the current one finishes
- Switching to a tab you had not looked at for a while (longer than the auto-fetch interval since the last fetch) sometimes did not fetch. It now fetches after reloading the local state. Right after a manual fetch, switching tabs does not fetch again

</details>
