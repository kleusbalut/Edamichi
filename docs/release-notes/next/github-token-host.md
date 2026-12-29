<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### セキュリティ: GitHub のトークンが、ほかのサーバーに送られることがある
リモートの URL が細工されたリポジトリを開くと、GitHub のトークンが GitHub ではないサーバーに送られることがありました。
- URL のホスト名を正しく確かめ、使えない文字を含むものは GitHub として扱わないようにしました
- 環境変数のトークン (`EDAMICHI_GITHUB_TOKEN`・`GH_TOKEN`・`GITHUB_TOKEN`・`GH_ENTERPRISE_TOKEN`・`GITHUB_ENTERPRISE_TOKEN`) は、github.com と、環境変数 `GH_HOST` で指定したホストだけに使います
- **GitHub Enterprise を環境変数のトークンだけで使っている場合は、設定が必要です**。`GH_HOST` にホスト名を設定するか、`gh auth login --hostname <ホスト名>` でログインしてください

<details><summary>English</summary>

### Security: your GitHub token could be sent to another server
Opening a repository with a crafted remote URL could send your GitHub token to a server that is not GitHub.
- Host names in URLs are now checked properly, and a URL whose host name has invalid characters is not treated as GitHub
- Tokens in environment variables (`EDAMICHI_GITHUB_TOKEN`, `GH_TOKEN`, `GITHUB_TOKEN`, `GH_ENTERPRISE_TOKEN` and `GITHUB_ENTERPRISE_TOKEN`) are used only for github.com and the host set in the `GH_HOST` environment variable
- **If you use GitHub Enterprise with only a token in an environment variable, you need to change your setup**: set `GH_HOST` to the host name, or sign in with `gh auth login --hostname <host>`

</details>
