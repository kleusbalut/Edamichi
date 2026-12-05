<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### タブを切り替えたときに重くなることがある
0.10.2 から、しばらく見ていなかったタブに切り替えたときにフェッチするようになりましたが、切り替えた直後にフェッチと読み直しが重なり、動きが重くなることがありました。
- フェッチは、切り替えてから少し (2 秒) 待って、まだそのタブを見ているときだけ行います。タブを次々に切り替えている途中のタブではフェッチしません
- フェッチで取得したものがあったとき、コミットの一覧などを 2 回続けて読み直していたのを 1 回にしました

<details><summary>English</summary>

### Switching tabs could feel slow
Since 0.10.2, switching to a tab you had not looked at for a while fetches it, but the fetch and the reload right after the switch could overlap and make the app feel slow.
- The fetch now waits a moment (2 seconds) after the switch and runs only if you are still on that tab. Tabs you pass through while switching quickly are not fetched
- When a fetch brings new commits, the commit list and the rest are reloaded once instead of twice in a row

</details>
