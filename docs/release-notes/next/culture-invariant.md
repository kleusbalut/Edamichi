<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### Windows の地域の設定によって、日付の表示が崩れ、通知を既読にできない
Windows の地域の設定が日本以外 (ドイツ・フィンランドなど) のとき、日付や時刻の区切りの文字が変わっていました。
- コミットの日時などが「2026.12.07」「14.30」のように表示されていました。どの地域の設定でも「2026/12/07 14:30」で表示します
- GitHub の通知を既読にするとき、GitHub に送る日時の書式が崩れて、既読にできないことがありました
- 文字列の比較や数値の変換も、地域の設定に左右されないようにしました

<details><summary>English</summary>

### Dates were shown differently and notifications could not be marked as read under some Windows regional settings
With Windows regional settings other than Japan (for example Germany or Finland), the date and time separators changed.
- Commit dates and similar were shown like "2026.12.07" or "14.30". They are now always shown as "2026/12/07 14:30"
- When marking GitHub notifications as read, the time sent to GitHub was malformed, so they could stay unread
- String comparisons and number conversions no longer depend on the regional settings either

</details>
