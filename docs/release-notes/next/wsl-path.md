<!-- 種類: feat -->
<!-- 書き方は docs/release-notes/README.md -->
### WSL の中のリポジトリを開ける
`\\wsl.localhost\Ubuntu\home\...` や `\\wsl$\Ubuntu\...` のような WSL の中のフォルダを、リポジトリとして開けるようにしました。これまでは git の所有者の確認 (detected dubious ownership) で止まり、Git リポジトリではないと表示されていました。
- git の設定ファイルは書き換えません。WSL の中のフォルダで git を動かすときだけ、所有者の確認を外します
- WSL の中のファイルの変更は自動で反映されないことがあります。そのときは、Edamichi のウィンドウに戻ったときか、「更新」で反映されます

<details><summary>English</summary>

### Open repositories inside WSL
Folders inside WSL, such as `\\wsl.localhost\Ubuntu\home\...` and `\\wsl$\Ubuntu\...`, can now be opened as repositories. Previously git stopped at its ownership check (detected dubious ownership) and the app said the folder was not a Git repository.
- Your git configuration files are not changed. The ownership check is skipped only when git runs in a folder inside WSL
- Changes to files inside WSL may not show up automatically. In that case they appear when you return to the Edamichi window or press Refresh

</details>
