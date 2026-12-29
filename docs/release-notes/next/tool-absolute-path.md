<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### セキュリティ: リポジトリの中の git などが実行されることがある
リポジトリのフォルダをカレントフォルダにして Edamichi を起動すると (ターミナルからの起動など)、リポジトリに置かれた `git` や `gh` という名前のファイルが、本物の代わりに実行されることがありました。
- `git` と `gh` は、環境変数 PATH のフォルダなどから場所を調べ、絶対パスで起動するようにしました。PATH に相対パスで書かれたフォルダは使いません
- エクスプローラー・PowerShell・WSL は、Windows のフォルダにあるものを起動します

<details><summary>English</summary>

### Security: a git or other program inside the repository could be run
When Edamichi was started with a repository as the current folder (for example from a terminal), files named `git` or `gh` in that repository could be run instead of the real ones.
- `git` and `gh` are now located first, for example in the PATH folders, and started by absolute path. Folders written as relative paths in PATH are not used
- File Explorer, PowerShell and WSL are started from the Windows folder

</details>
