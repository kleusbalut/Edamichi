<p align="center"><img src="src/Edamichi/Assets/Edamichi.png" width="96" alt=""></p>

<h1 align="center">Edamichi</h1>

<p align="center">マージ・リベースの結果を、操作する前に確かめられる軽量な Git クライアント。<br>軽くて素早く、迷わず使えるようにしました。Windows・Mac・Linux で動きます (Mac 版と Linux 版は試験的)。</p>

<p align="center">
  <a href="https://github.com/kleusbalut/Edamichi/releases"><img src="https://img.shields.io/github/v/release/kleusbalut/Edamichi?label=release" alt="release"></a>
  <a href="https://github.com/kleusbalut/Edamichi/actions/workflows/ci.yml"><img src="https://github.com/kleusbalut/Edamichi/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <img src="https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-blue" alt="Windows | macOS | Linux">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"></a>
  <a href="https://ko-fi.com/kleusbalut"><img src="https://img.shields.io/badge/Ko--fi-support-FF5E5B?logo=ko-fi&logoColor=white" alt="Ko-fi"></a>
</p>

<p align="center"><b>日本語</b> | <a href="README.en.md">English</a></p>

![すべてのコミット (ダークテーマ)](docs/screenshots/history.png)

> スクリーンショットのリポジトリ・人物・プルリクエストはすべて架空のものです。

名前の「枝道 (えだみち)」は、本道から分かれる道のこと。ブランチをどちらの道に進めるか、迷わず選べるようにという意味を込めています。

## 特色

### マージ / リベースを確かめてから実行

「main に追従するとき、どっち側からマージ (リベース) すればいいんだっけ？」をなくすためのダイアログです。
最初に **目的** (相手の最新を取り込む / いまのブランチを相手に入れる) を選び、**やり方** (マージ / リベース) を選ぶと、実際のコミットを使って「押すとどうなるか」をアニメーションで再生します。

- 動くのは **いまのブランチだけ**。
- リベースは自分のコミットが付け替わって **SHA が変わる** 様子と、プッシュ済みなら **強制プッシュが必要** になることを表示
- コミットの増減・SHA の変化・コンフリクトの予測 (git merge-tree) を、結果の要点として並べて表示
- 共有のブランチ (main) をリベースしてしまう組み合わせは実行できない

| 追従 × リベース | 追従 × マージ |
|---|---|
| ![リベースのプレビュー](docs/screenshots/rebase-preview.gif) | ![マージのプレビュー](docs/screenshots/merge-preview.gif) |

**プル** も同じプレビューで、マージ / リベース・fast-forward の扱いを選ぶと結果が分かります。

![プルのプレビュー](docs/screenshots/pull.png)

### コミットの取り消し方を比べて選ぶ

コミットの右クリック →「このコミットを取り消す」で、**リバート** (打ち消すコミットを追加。元のコミットは残る) と **リセット** (ブランチを前に戻す。コミットが履歴から外れる) を並べて、どちらで取り消すと履歴がどうなるかをアニメーションで表示します。プッシュ済みのコミットならリバート、手元だけのコミットならリセットを「おすすめ」として選んでおき、プッシュ済みをリセットするときは強制プッシュが必要なことを警告します。

![コミットの取り消し](docs/screenshots/undo.png)

### ローカル変更を見やすく

変更ファイルはフォルダごとに並べ (フォルダが先)、表示方法を **ファイル名を先に / パスで表示 / フォルダのツリー** から選べます。選択肢にはアイコンと実際の並び方のプレビューが付くので、選ぶ前に違いが分かります。ツリーではフォルダごとにまとめてステージできます。
差分は **ハンクごとに枠で囲んで** 表示し、ハンク単位・行単位でステージ / 解除 / 破棄できます。

![ローカル変更 (ツリー表示とハンクの枠)](docs/screenshots/changes.png)

<p><img src="docs/screenshots/file-modes.png" width="520" alt="変更ファイルの表示方法の選択 (アイコンとプレビュー)"></p>

### GitHub のプルリクエスト / Issue をアプリの中で

一覧・検索・本文 (GitHub と同じ見た目)・コメント・レビュー (行コメントをためてまとめて送信)・CI のチェック・PR のマージまで。ログインは GitHub CLI (gh) のブラウザ認証を使い、**Edamichi はトークンを保存しません**。複数のアカウントをリポジトリごとに使い分けられます。

![プルリクエスト](docs/screenshots/pull-request.png)

### そのほか

- **タブのグループ** — タブを名前と色の付いたグループにまとめ、ラベルのクリックで折りたたむ
- **リポジトリのフォルダ** — リポジトリをまとめて置いているフォルダ (複数可) を登録すると、その中の Git リポジトリを新しいタブのツリーとクイック起動から開ける
- **ファイルブラウザ** — リポジトリのファイルをフォルダのツリーで見て、中身を表示 (作業フォルダ / コミットの時点)
- **ブランチのピン留め** — よく使うブランチをサイドバーの一番上に
- **クイック起動 (Ctrl+P)** — ブランチの切り替え・マージ・コマンド・コミット・最近のリポジトリを 1 つの入力欄から
- **ワークツリー** — 別のブランチを別のフォルダに同時にチェックアウトし、タブで開く
- **分岐の解決** — 「fast-forward できない」「プッシュが拒否された」の原因 (歴史の書き換えか) を判定して、おすすめの対応を提示
- **コンフリクトの解決** — ブロックごとに自分 / 相手 / 両方を選ぶ。「自分」「相手」が何を指すかを日本語で表示
- **画面は日本語 / 英語**。日本語の画面では Git 用語を英語 / カタカナで切り替え、用語にマウスを合わせると簡単な説明
- **ダーク / ライト** のテーマ、レイアウト (上下分割 / 3 カラム。3 カラムは Windows 版だけ)
- 必要なツール (git・gh・WebView2) を起動時に確認し、なければインストールの方法を案内 (Windows 版)

![タブのグループ](docs/screenshots/tab-groups.png)

| リポジトリのフォルダ (新しいタブ) | ファイルブラウザ |
|---|---|
| ![リポジトリのフォルダ](docs/screenshots/repo-folders.png) | ![ファイルブラウザ](docs/screenshots/files.png) |

| クイック起動 | ライトテーマ |
|---|---|
| ![クイック起動](docs/screenshots/quick-launch.png) | ![ライトテーマ](docs/screenshots/history-light.png) |

## 動作環境

| | Windows | Mac (試験的) | Linux (試験的) |
|---|---|---|---|
| OS | Windows 10 / 11 (x64) | macOS 12 以降 (Apple Silicon) | x64 |
| 必須 | [Git for Windows](https://git-scm.com/download/win) (`winget install --id Git.Git -e`) | git (`xcode-select --install` か `brew install git`) | git・libicu・fontconfig (libicu と fontconfig は、多くのデスクトップ環境に入っています) |
| 任意 | [GitHub CLI](https://cli.github.com/) (`winget install --id GitHub.cli -e`)<br>Microsoft Edge WebView2 ランタイム (Windows 11 には標準で入っています) | [GitHub CLI](https://cli.github.com/) (`brew install gh`) | [GitHub CLI](https://cli.github.com/) |

- GitHub CLI は、GitHub へのログイン・プルリクエスト / Issue・リポジトリの作成に使います
- WebView2 は、Windows 版でプルリクエスト / Issue の本文を表示するのに使います
- .NET のランタイムは不要です (.NET 10 のランタイムを同梱)

Windows 版では、足りないものがあると、起動時にインストールの方法を表示します (設定 →「ツール・その他」→「必要なツールを確認…」からも開けます)。

## インストール

[Releases](https://github.com/kleusbalut/Edamichi/releases) から、使う OS のものをダウンロードします。

新しい版が出ると、どの OS でもタイトルバーに「更新があります」と表示されます。押すと変更内容を確認でき、「更新して再起動」で更新します (自動では更新しません。設定 →「更新」で、確認をやめることや今すぐ確認することもできます)。

### Windows

次のどちらかを使います。

- `Edamichi-<版>-Setup.exe` — インストーラー。インストール先を選べます (既定は `%LOCALAPPDATA%\Programs\Edamichi`。管理者の権限は不要)。アンインストールは Windows の「アプリ」→「インストールされているアプリ」の Edamichi から
- `Edamichi-<版>-win-x64-portable.zip` — ポータブル版。好きな場所に展開して `Edamichi.exe` を起動します

> [!NOTE]
> コード署名のないリリースでは、初めて起動するときに Windows の SmartScreen が「Windows によって PC が保護されました」と表示することがあります。「詳細情報」→「実行」で起動できます。心配なときは、ダウンロードしたページ (このリポジトリの Releases) と、ソースからのビルドで確かめてください。

引数にリポジトリのフォルダを渡すと、それを開きます (`Edamichi.exe C:\src\my-app`)。

### Linux (x64) — 試験的

リリースのページの `Edamichi-<版>-linux-x64.AppImage` をダウンロードし、`chmod +x` で実行の権限を付けて起動します。使える機能は Mac 版と同じです。

### Mac (Apple Silicon) — 試験的

Apple Silicon の Mac で動く版があります。リリースのページの `Edamichi-<版>-macos-arm64.zip` を展開し、`Edamichi.app` を「アプリケーション」フォルダに移してから開きます。Apple の公証を受けていないので、初回だけ「システム設定」→「プライバシーとセキュリティ」→「このまま開く」で許可してください。

履歴・差分・行単位のステージ・コンフリクトの解決・スタッシュ・マージ / リベースのプレビュー・コミットの取り消し・ワークツリー・サブモジュール・分岐の解決など、Windows 版の git の機能のほとんどを使え、GitHub のプルリクエスト / Issue・通知・アカウントの切り替え、リポジトリごとのタブ・クイック起動・設定画面もあります。作り方と制限は [開発者向けの説明の「macOS 版」](docs/DEVELOPMENT.md#macos-版-試験的apple-silicon) を見てください。

ソースからのビルド・テストの方法は [開発者向けの説明](docs/DEVELOPMENT.md) を見てください。

## データとプライバシー

- 設定 (開いているタブ・最近のリポジトリ・ウィンドウの位置・表示の設定) は `settings.json`、未送信のレビューコメントは `pending-reviews.json` として、次のフォルダに保存します
  - Windows: `%APPDATA%\Edamichi`
  - Mac: `~/Library/Application Support/Edamichi`
  - Linux: `~/.config/Edamichi`
- Windows 版は、WebView2 の作業用フォルダを `%LOCALAPPDATA%\Edamichi\WebView2` に作ります
- GitHub のトークンは保存しません (使うたびに gh から受け取り、メモリにだけ置きます)。git の認証は、git に設定してある資格情報ヘルパー (Git for Windows なら Git Credential Manager) がそのまま使われます
- 通信先は、操作したリモート (git) と GitHub (API・アバター画像・gitignore のテンプレート) です。プルリクエスト / Issue の本文に外部の画像が含まれていれば、Windows 版はその表示のために取得します (Linux 版・Mac 版はリンクで表示)。Edamichi 自体は利用状況を送信しません (テレメトリなし)
- リモートの URL にパスワードやトークンが含まれていても、画面には伏せて表示します

## 機能一覧

画面ごとの機能の一覧は [機能一覧 (docs/FEATURES.md)](docs/FEATURES.md) にまとめています。

## ショートカット

| キー | 動作 |
|---|---|
| Ctrl+O / Ctrl+T / Ctrl+W / Ctrl+Tab | リポジトリを開く / 新しいタブ / タブを閉じる / タブ切替 |
| Ctrl+1 / Ctrl+2 | ローカル変更 / すべてのコミット |
| Ctrl+3 / Ctrl+4 | Pull Request / Issue (GitHub のリポジトリのとき) |
| Ctrl+5 | ファイル (ファイルブラウザ) |
| F5 (Ctrl+R) | 更新 (PR / Issue 画面では一覧と表示中の内容も) |
| Ctrl+F | コミット検索 (入力で一覧を絞り込み。Enter で次、Shift+Enter で前、Esc でクリア) |
| Ctrl+L | レイアウト切替 (上下分割 ⇔ 3カラム) |
| Ctrl+P | クイック起動 |
| Ctrl+B | サイドバーの折りたたみ |
| J / K | コミット一覧で下 / 上へ |
| Alt+↓ / Alt+↑ | 差分で次 / 前のハンクへ |
| Ctrl+Shift+F / L / P | フェッチ / プル / プッシュ |
| Ctrl+Shift+S / B | スタッシュ / ブランチ作成 |
| Ctrl+Enter | コミット・コメントの送信 (設定で Enter に変更可、改行は Shift+Enter)。ダイアログではどの欄でも OK |
| F1 | ショートカット一覧 |

表は Windows 版のキーです。Linux 版・Mac 版では次のところが違います (F1 の一覧には、その OS のキーが出ます)。

- Mac では Ctrl の代わりに ⌘ を使います (タブ切替は Ctrl+Tab のまま、更新は ⌘R)
- 差分のハンクの移動は F7 / Shift+F7 です
- レイアウト切替 (Ctrl+L) とサイドバーの折りたたみ (Ctrl+B) はありません
- コミット検索の入力欄の Enter は、次 / 前への移動ではなく、コミットの一覧に移ります
- ダイアログの Ctrl+Enter が使えるのは、本文やコメントなど Markdown の入力欄だけです

## 開発に参加する

ビルド・テスト・スクリーンショットの作り方・フォルダ構成は [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)、画面づくりの決まりは [docs/DESIGN.md](docs/DESIGN.md) にまとめています。不具合の報告や要望は [Issues](https://github.com/kleusbalut/Edamichi/issues) へどうぞ。

## ライセンス

[MIT](LICENSE)

Git は Software Freedom Conservancy の、GitHub は GitHub, Inc. の商標です。Edamichi はそれらと提携・承認の関係にはありません。
