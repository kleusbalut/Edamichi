# 開発者向けの説明

**日本語** | [English](DEVELOPMENT.en.md)

Edamichi のビルド・テスト・スクリーンショットの作り方・フォルダ構成をまとめています。使い方は [README](../README.md) を見てください。

## 必要なもの

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Git for Windows](https://git-scm.com/download/win)
- (アイコンを作り直すときだけ) Python 3 と Pillow (`pip install pillow`)

## フォルダ構成

```
Edamichi.sln              ソリューション (アプリとテスト)
src/Edamichi/             アプリ本体 (WPF / .NET 8)
  Git/                    git CLI ラッパー、ログ・ステータス・差分のパース
  GitHub/                 GitHub API・通知・アカウント
  Graph/                  コミットグラフのレーン割り当て (GraphBuilder) と描画 (GraphCell)
  Views/                  RepoView (メイン画面)、DiffView、サイドバー、プレビューの描画
  Dialogs/                コードで組み立てる汎用ダイアログ (PromptDialog) など
  Themes/                 Colors.Dark.xaml / Colors.Light.xaml (配色。キーをそろえる) と Controls.xaml (共通スタイル)
  Assets/                 アプリのアイコン
  Terms.cs                Git 用語の英語/日本語表示と説明 (UI の文言は日本語で書き、T() で用語だけ置換)
tests/Edamichi.SelfTest/  GUI なしで git 操作層・プレビューの計算・GitHub 連携 (偽の API) を検証
tools/
  build.ps1               配布用の exe を作る
  make-sample-repo.ps1    スクリーンショット用の架空のリポジトリを作る
  protect-repo.ps1        main の保護ルールなどを GitHub に設定する (公開後に一度)
  icon/make-icon.py       アイコン (.ico / .png) を作る
docs/                     スクリーンショット・この説明
.github/                  CI (ビルドとセルフテスト)・リリース・Issue テンプレート・CODEOWNERS・main の保護ルール (rulesets/)
```

## ビルドと起動

```powershell
dotnet build Edamichi.sln                      # アプリとテストをビルド
dotnet run --project src\Edamichi             # 起動 (引数にリポジトリのフォルダを渡すとそれを開く)
```

配布用の exe は `tools\build.ps1` で作ります。

```powershell
.\tools\build.ps1                    # dist\Edamichi.exe を作成 (軽量版。WebView2Loader.dll も同じフォルダに置いて配布)
.\tools\build.ps1 -SelfContained     # ランタイム同梱版
.\tools\build.ps1 -Out dist2         # 起動中の dist\Edamichi.exe は上書きできないので、そのときは別の出力先に
```

## リリース

`v0.2.0` のようなタグをプッシュすると、GitHub Actions (`.github/workflows/release.yml`) が 2 種類の zip を作って Release に添付します。

- `Edamichi-<版>-win-x64.zip` — 軽量版
- `Edamichi-<版>-win-x64-self-contained.zip` — ランタイム同梱版

版は `src/Edamichi/Edamichi.csproj` の `Version`、またはタグから決まります。

## リポジトリの保護

リポジトリを公開 (public) にしたら、一度だけ次を実行します (GitHub の無料プランでは、非公開のリポジトリには設定できません)。

```powershell
.\tools\protect-repo.ps1
```

- `main` へ直接のプッシュ・強制プッシュ・削除を禁止。マージにはプルリクエスト、コードオーナー (`.github/CODEOWNERS`) の承認、CI (`build`) の成功が必要
- 管理者は、プルリクエストからなら承認なしでマージできる (自分のプルリクエストは自分で承認できないため)
- 外部の人のプルリクエストでは、GitHub Actions を動かす前に毎回承認が必要

ルールは `.github/rulesets/main.json` にあります。変えたらもう一度実行すると上書きされます。

## テスト

### セルフテスト

```powershell
dotnet run --project tests\Edamichi.SelfTest
```

ハンクのステージ、日本語・Shift-JIS、ブランチ、スタッシュ、分岐の判定、マージ / リベース / プル / 取り消しのプレビュー、GitHub 連携 (偽の API) などを検証します。プッシュとプルリクエストのたびに CI でも実行されます。

### 画面の確認 (スクリーンショットモード)

`--screenshot` を付けて起動すると、画面外・非アクティブで起動して画面を PNG に保存して終了します。テストモードでは本物の gh を呼びません。

```powershell
$E = ".\src\Edamichi\bin\Debug\net8.0-windows\Edamichi.exe"
& $E --screenshot out.png <repo>
& $E --screenshot out.png --view changes <repo>                     # ローカル変更
& $E --screenshot out.png --view changes --path-mode tree <repo>    # 変更ファイルをツリー表示で (full でルートからのパス)
& $E --screenshot out.png --layout b <repo>                         # 3カラムで撮影
& $E --screenshot out.png --layout a --toggle-layout <repo>         # 起動後に切替えてから撮影
& $E --screenshot out.png --theme light <repo>                      # ライトテーマ
& $E --screenshot out.png --switch-theme <repo>                     # 起動後にテーマ切替 (ウィンドウ作り直し)
& $E --screenshot out.png --terms ja <repo>                         # Git 用語を日本語で
& $E --screenshot out.png --new-tab <repo>                          # 新しいタブ (スタートページ)
& $E --screenshot out.png --auto-fetch <repo>                       # 自動フェッチを実行してから撮影
& $E --screenshot out.png --view changes --diff-side --select-lines 2 <repo>  # 左右差分 + 行選択
& $E --screenshot out.png --quick login <repo>                      # クイック起動を開いた状態
& $E --screenshot out.png --search Hanako <repo>                    # コミットの検索欄に入力した状態
& $E --screenshot out.png --sidebar-collapsed <repo>                # サイドバー折りたたみ
& $E --screenshot out.png --try-push <repo>                         # プッシュしてみてエラー表示を確認
& $E --screenshot out.png --try-merge <branch> <repo>               # マージしてみてコンフリクト画面を確認
& $E --screenshot out.png --tab-group "仕事:blue:0,1" --tab-group "調査:orange:2:collapsed" <repo1> <repo2> <repo3>  # タブのグループ
& $E --screenshot out.png --pin main --pin remote:origin/main <repo>  # ブランチのピン留め
& $E --screenshot out.png --repo-folder <folder>                   # 新しいタブのリポジトリのフォルダ (複数指定可。リポジトリを渡さなければ新しいタブで起動)
& $E --screenshot out.png --view files --browse-file src/App.cs <repo>  # ファイルブラウザでファイルを選んだ状態
& $E --screenshot out.png --prefer-preview --commit-file docs/guide.md <repo>  # コミットの変更ファイルを選んでプレビューで表示
& $E --screenshot out.png --hide-quick-bar <repo>                  # タイトルバーのクイック起動の入力欄を隠す
& $E --screenshot out.png --recent <repo> --repo-folder <folder>     # 最近使ったリポジトリ (複数指定可)
```

`--dialog` でダイアログの中身だけを描画して保存します (表示はしません)。

```powershell
& $E --screenshot out.png --dialog settings --settings-page 1 <repo>  # 設定画面 (ページは 0 始まり)
& $E --screenshot out.png --dialog pathmenu --path-mode tree <repo>   # 変更ファイルの表示方法のメニュー
& $E --screenshot out.png --dialog pathmenu --highlight-item 0 --theme light <repo>  # n 番目の項目を選択中 (マウスが乗った状態) で
& $E --screenshot out.png --dialog branchmenu:main <repo>           # サイドバーのブランチの右クリックメニュー (アイコン付き)
& $E --screenshot out.png --dialog merge:<branch> <repo>              # マージ / リベース (rebase:<branch> も可)
& $E --screenshot out.png --dialog deliver:main <repo>                # 取り込み: 「いまのブランチを main に入れる」で開く
& $E --screenshot out.png --animate --dialog merge:main <repo>        # プレビューのアニメーションの途中を撮る
& $E --screenshot "f-{0:000}.png" --frames 1 --dialog rebase:origin/main <repo>  # プレビューを連番画像で (GIF 用)
& $E --screenshot out.png --dialog pull <repo>                        # プル
& $E --screenshot out.png --dialog push <repo>                        # プッシュ
& $E --screenshot out.png --dialog undo:5 <repo>                      # コミットを取り消す (5 = 一覧の 6 番目。:revert でリバートを選んで開く)
& $E --screenshot out.png --dialog diverge <repo>                     # 分岐の解決 (--run-dialog でおすすめのまま実行して結果を撮る)
& $E --screenshot out.png --dialog checkout:<branch> <repo>           # ローカルの変更があるときの確認 (--run-dialog でスタッシュして切り替え)
& $E --screenshot out.png --dialog setup <repo>                       # 必要なツールのガイド
& $E --screenshot out.png --dialog remotes <repo>                     # リモートの管理
& $E --screenshot out.png --dialog init <Git ではないフォルダ>         # 初期化 (--run-dialog で初期化まで)
```

### GitHub 連携の確認 (偽の API)

本物の GitHub ではなく、テスト用の偽 API (架空のリポジトリ sample-org/sample-app) で確認できます。

```powershell
dotnet run --project tests\Edamichi.SelfTest -- --serve-mock 18765     # 偽 GitHub API を起動 (Ctrl+C で終了)
& $E --github-api http://localhost:18765 --github-repo sample-org/sample-app <repo>
& $E --screenshot out.png --github-api http://localhost:18765 --github-repo sample-org/sample-app --github-view pulls:12 <repo>
```

| 引数 | 内容 |
|---|---|
| `--github-view history` | 履歴 (PR のバッジ) |
| `--github-view pulls:12` / `pulls:12:checks` / `pulls:12:files` / `pulls:12:scroll330` | PR の詳細・チェック・変更ファイル・本文を 330px スクロール |
| `--github-view pulls:12:switch` / `pulls:12:refresh` / `pulls:12:pending` | PR を開いたまま Issue へ / 変更ファイルで F5 / 未送信の行コメントを 1 件追加 |
| `--github-view issues:10` / `issues::listend` / `issues::search=ロケール` / `issues:10:author=hanako` | Issue の詳細・一覧の最後まで・検索・作成者で検索 |
| `--github-view history::tools` | ツールバーの状態表示 |
| `--github-mine review\|author\|assignee` | 「自分の作業」の絞り込み |
| `--github-sort created-asc\|number-desc …` | 一覧の並び順 |
| `--dialog newpr` / `newissue` / `newissue --issue-template 0` | PR / Issue の作成、テンプレートの選択・入力画面 |
| `--dialog prmerge:12` / `review:12` | PR のマージ / レビューの送信 (`--run-dialog` で実行まで) |
| `--dialog remote` | リモートの設定 (テストでは gh は偽物で、本物の GitHub には触らない) |
| `--dialog accounts` / `accountmenu` / `defaultmenu` / `login` | アカウントの管理・メニュー・ブラウザでのログイン (偽の gh) |
| `--repo-account you-work` / `--default-account you-dev` | リポジトリ用 / 既定のアカウント |
| `--dialog notifications` (`notifications:mention` など) / `notifbanner` / `opennotif` | 通知センター・新着のお知らせ・通知を開いた画面 |
| `--dialog commitauthor` / `commitas:you-work` / `identity:you-work` | コミットの作成者のメニュー・このコミットだけ別のアカウント・名前とメールの変更 |
| `--dialog webmenu` | ブラウザで開くリモートの選択 |

PR バッジは、PR のブランチ名 (例: feature/login-validation) と同じ名前のローカルブランチに付きます。テスト時の未送信のレビューコメントは `%TEMP%\Edamichi-test` に保存します。

## README のスクリーンショットを作り直す

```powershell
.\tools\make-sample-repo.ps1 -Path $env:TEMP\sample-app
dotnet run --project tests\Edamichi.SelfTest -- --serve-mock 18765     # 別のターミナルで
$G = "--github-api", "http://localhost:18765", "--github-repo", "sample-org/sample-app"
& $E --screenshot docs\screenshots\history.png @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\history-light.png --theme light @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\changes.png --view changes --path-mode tree @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\pull-request.png --github-view pulls:12 @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\quick-launch.png --quick login @G $env:TEMP\sample-app
& $E --screenshot docs\screenshots\undo.png --dialog undo:5 $env:TEMP\sample-app
& $E --screenshot docs\screenshots\file-modes.png --dialog pathmenu --path-mode tree $env:TEMP\sample-app
& $E --screenshot docs\screenshots\files.png --view files --browse-file src/Views/LoginForm.cs $env:TEMP\sample-app
& $E --screenshot docs\screenshots\repo-folders.png --repo-folder $env:TEMP\Repos   # 中に git init したフォルダをいくつか置いたもの
```

スクリーンショットのリポジトリ・人物・日時はすべて架空のものです。

## アイコン

`tools/icon/make-icon.py` で、アプリのアイコン (複数サイズの .ico と .png) を作ります。

```powershell
python tools\icon\make-icon.py src\Edamichi\Assets\Edamichi
```

## データの保存先

| 場所 | 内容 |
|---|---|
| `%APPDATA%\Edamichi\settings.json` | 開いているタブ・最近のリポジトリ・リポジトリのフォルダ (と前回見つけたリポジトリ)・ウィンドウの位置・表示の設定 |
| `%APPDATA%\Edamichi\pending-reviews.json` | 未送信のレビューコメント |
| `%APPDATA%\Edamichi\error.log` | 予期しないエラーの記録 |
| `%LOCALAPPDATA%\Edamichi\WebView2` / `avatars` | WebView2 の作業用フォルダ / アバター画像のキャッシュ |

旧名 (Sprig) の `%APPDATA%\Sprig` があり、`%APPDATA%\Edamichi` がまだないときは、起動時に中身をコピーして引き継ぎます。

## 環境変数

| 名前 | 内容 |
|---|---|
| `EDAMICHI_GITHUB_TOKEN` | GitHub のトークンを直接渡す (gh・Git Credential Manager より優先) |
| `EDAMICHI_TEST=1` | テストモード (本物の gh を呼ばない) |
