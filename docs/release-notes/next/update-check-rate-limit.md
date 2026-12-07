<!-- 種類: fix -->
<!-- 書き方は docs/release-notes/README.md -->
### 新しい版を確認できないことがある (403 rate limit exceeded)
会社の回線や VPN など、多くの人が同じ回線を使う環境で、新しい版の確認が「403 rate limit exceeded」で失敗することがありました。確認に使っていた GitHub の API は、サインインなしでは同じ回線から 1 時間に 60 回までしか使えず、ほかの人やほかのツールの分で使い切られていたためです。
- 新しい版の確認とダウンロードは、最新の Release の添付ファイルを直接読むようにしました (回数の制限を受けません)
- GitHub へのアクセスが制限されたときは、英語の応答のままではなく、しばらく待てば確認できることを表示します

<details><summary>English</summary>

### Checking for a new version could fail (403 rate limit exceeded)
On networks shared by many people, such as an office network or a VPN, checking for a new version could fail with "403 rate limit exceeded". The GitHub API used for the check allows only 60 requests per hour from one network without signing in, and other people or tools had used them up.
- Checking for and downloading a new version now reads the files attached to the latest release directly (no request limit)
- When access to GitHub is limited, the app now says that you can check again after a while, instead of showing the raw response

</details>
