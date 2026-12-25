<!-- 種類: feat -->
<!-- 書き方は docs/release-notes/README.md -->
### WSL の中のリポジトリを開ける
`\\wsl.localhost\Ubuntu\home\...` や `\\wsl$\Ubuntu\...` のような WSL の中のフォルダを、リポジトリとして開けるようにしました。
- WSL の中のリポジトリは、WSL の中の git で扱います。実行権限・改行 (LF)・シンボリックリンクは、WSL で作業するときと同じように保たれます。WSL の中に git が必要です
- 名前とメールアドレス、SSH の鍵などは、WSL の中の git の設定を使います。WSL の git に資格情報の設定がなければ、Windows の Git Credential Manager を使います
- WSL の中のファイルの変更は自動で反映されないことがあります。そのときは、Edamichi のウィンドウに戻ったときか、「更新」で反映されます

<details><summary>English</summary>

### Open repositories inside WSL
Folders inside WSL, such as `\\wsl.localhost\Ubuntu\home\...` and `\\wsl$\Ubuntu\...`, can now be opened as repositories.
- Repositories inside WSL are handled by the git in WSL, so executable permissions, line endings (LF) and symbolic links are kept just as when you work in WSL. Git must be installed in WSL
- Your name, email address and SSH keys come from the git configuration in WSL. If the git in WSL has no credential helper, Git Credential Manager on Windows is used
- Changes to files inside WSL may not show up automatically. In that case they appear when you return to the Edamichi window or press Refresh

</details>
