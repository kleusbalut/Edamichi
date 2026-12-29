<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### セキュリティ: .gitignore を開くと、リポジトリに仕込まれたコマンドが実行されることがある
細工されたリポジトリで、特定のフォルダの `.gitignore` を編集画面で開くと、リポジトリの中に置かれた git の設定が使われ、そこに書かれたコマンドが実行されることがありました (0.3.0 から)。
- 開いているリポジトリやサブモジュールの設定だけを使い、中のフォルダに置かれた設定は使わないようにしました

<details><summary>English</summary>

### Security: opening a .gitignore could run commands planted in the repository
In a crafted repository, opening the `.gitignore` of certain folders in the editor could use a git configuration placed inside the repository and run the commands written in it (since 0.3.0).
- Edamichi now uses only the configuration of the open repository or its submodules, not one placed in a folder inside it

</details>
