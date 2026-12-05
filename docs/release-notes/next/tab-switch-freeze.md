<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### タブを切り替えたときに数秒固まる
タブを切り替えたときなどに、画面が 1 秒以上固まることがありました。git を起動するたびに画面の処理を止めていたためで、環境によっては 1 回に 0.1〜0.3 秒かかり、続けて何回も起動すると長く固まっていました (0.10.2 からタブを切り替えたときにフェッチするようになり、起動する回数が増えて目立つようになっていました)。
- git と GitHub CLI (gh) の起動を、画面の処理とは別に行うようにしました。タブの切り替えに限らず、読み直しやフェッチのときも固まりにくくなります

<details><summary>English</summary>

### Switching tabs froze the app for seconds
Switching tabs could freeze the app for a second or more. The app paused its window every time it started git, which takes 0.1–0.3 seconds on some machines, so several starts in a row added up (since 0.10.2, switching tabs also fetches, which made it more noticeable).
- git and the GitHub CLI (gh) are now started without pausing the window. Reloading and fetching also no longer make the app stutter, not just tab switching

</details>
