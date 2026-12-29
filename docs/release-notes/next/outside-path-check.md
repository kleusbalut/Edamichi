<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### セキュリティ: リポジトリを開くと、外部の共有フォルダに接続することがある (Windows)
細工されたリポジトリを開いたり、差分を見たりすると、リポジトリに書かれた共有フォルダ (`\\サーバー\共有`) に接続しようとすることがありました。
- プレビュー・サブモジュール・`.gitignore` の一覧などで、リポジトリの外を指すパスを読まないようにしました。シンボリックリンクの先も確かめます
- 差分などで動かす git にも、そのようなパスをできるだけ調べさせないようにしました。git 2.41 以降が必要なものがあるので、git も新しい版にしてください
- クローンやチェックアウトなど、git 自身が接続しようとする場合は残っています。信頼できないリポジトリを扱うときは注意してください

<details><summary>English</summary>

### Security: opening a repository could connect to an external shared folder (Windows)
Opening a crafted repository or viewing its diffs could try to connect to a shared folder (`\\server\share`) written in the repository.
- Previews, submodules, the `.gitignore` list and other places no longer read paths that point outside the repository. Symbolic link targets are checked too
- The git commands run for diffs and similar are also kept from looking up such paths where possible. Part of this needs git 2.41 or later, so please keep git up to date
- Git itself may still try to connect in some operations, such as clone and checkout. Take care with repositories you do not trust

</details>
