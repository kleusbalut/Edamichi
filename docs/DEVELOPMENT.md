# 開発者向けの説明

**日本語** | [English](DEVELOPMENT.en.md)

Edamichi のビルド・テスト・スクリーンショットの作り方・フォルダ構成をまとめています。使い方は [README](../README.md) を見てください。

画面やダイアログを追加・変更するときは、[画面づくりの決まり (DESIGN.md)](DESIGN.md) を先に読んでください。色・文言・部品の使い分けと、新しい画面のチェックリストがあります。

## 必要なもの

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- git (Windows は [Git for Windows](https://git-scm.com/download/win)、Mac は `xcode-select --install` か `brew install git`)
- (アイコンを作り直すときだけ) Python 3 と Pillow (`pip install pillow`)

Windows 版 (WPF) のビルドとテストには Windows が必要です。Linux 版・Mac 版のビルドと起動は、下の [Linux 版](#linux-版-試験的)・[macOS 版](#macos-版-試験的apple-silicon) を見てください。

## フォルダ構成

```
Edamichi.sln              ソリューション (アプリとテスト)
src/Edamichi/             アプリ本体 (Windows 版。WPF / .NET 10)
  Git/                    git CLI ラッパー、ログ・ステータス・差分のパース (Edamichi.Core へリンク)
  GitHub/                 GitHub API・通知・アカウント (Edamichi.Core へリンク)
  Graph/                  コミットグラフのレーン割り当て (GraphBuilder。Edamichi.Core へリンク) と描画 (GraphCell)
  Views/                  RepoView (メイン画面)、DiffView、サイドバー、プレビューの描画 (IntegratePreview)。IntegrateScenario と RelativeTime は Edamichi.Core へリンク
  Dialogs/                コードで組み立てる汎用ダイアログ (PromptDialog) など
  Themes/                 Colors.Dark.xaml / Colors.Light.xaml (配色。キーをそろえる) と Controls.xaml (共通スタイル)
  Assets/                 アプリのアイコン
  Localization/           英語の訳 (Strings.en.resx。Edamichi.Core へリンク)
  Loc.cs / Terms.cs       画面の言語と、Git 用語の英語/日本語表示と説明 (UI の文言は日本語で書き、T() で用語だけ置換。Edamichi.Core へリンク)
  Settings.cs             設定 (settings.json。Edamichi.Core へリンク)
  TermsMarkup.cs          XAML 用の {l:T …} / {l:Tip …}
src/Edamichi.Core/        画面に依存しない部分をまとめたプロジェクト (.NET 10、OS 非依存)。Windows 版と Linux 版・macOS 版の両方から使う。
                          ソースの大半は src/Edamichi に置いたままリンクで取り込む (Windows 版からは Compile Remove で外してある)
  Views/IntegrateFrames.cs  取り込みプレビューの図の中身 (PFrame など)
  AppEnv.cs               テストモードなど、起動のしかたのうち Core から参照するもの (値はアプリが設定する)
src/Edamichi.Linux/       Linux 版と macOS 版 (試験的。Avalonia / .NET 10)。下の「Linux 版」「macOS 版」を参照
tests/Edamichi.UiTests/   実際に起動して操作する UI テスト (FlaUI)
tests/Edamichi.Linux.Tests/  Linux・macOS 版の画面のテスト (Avalonia.Headless。本物の git のリポジトリで操作する)
tests/Edamichi.SelfTest/  GUI なしで git 操作層・プレビューの計算・GitHub 連携 (偽の API) を検証
tools/
  build.ps1               配布用の exe を作る
  make-sample-repo.ps1    スクリーンショット用の架空のリポジトリを作る
  ci/screenshots.ps1      主な画面とダイアログを撮影してデグレードを確かめる (CI でも使う)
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

### ビルドで確かめること

ビルドのときに、次のものを警告として出します。CI (環境変数 `CI=true`) では警告をエラーとして扱うので、残っているとマージできません。手元でも `$env:CI='true'; dotnet build Edamichi.sln` で同じ確認ができます。

- 使っていない `using`・private のメンバー・引数、使われない代入、到達しないコード (ルールは `.editorconfig`。書き方の好みは決めていない)
- OS の地域の設定で結果が変わる文字列の比較・数値や日付の変換 (CA1310・CA1305)。`StartsWith` / `EndsWith` には `StringComparison.Ordinal`、`Parse` / `ToString` / 補間文字列の `Append` には `CultureInfo.InvariantCulture` を付ける (日付の書式の `/` や `:` も、地域の設定によっては別の文字になるため)
- 依存パッケージの脆弱性 (NuGet Audit。間接的に使うものも)。重大度が高い・緊急のものだけエラーにする (低い・中程度は警告のまま)

設定は `Directory.Build.props` にあります。

## リリース

版の付け方・リリースの流れ (Release Please)・PR のタイトルとスクリーンショットの決まりは [RELEASING.md](RELEASING.md) にあります。

`v0.2.0` のようなタグをプッシュすると、GitHub Actions (`.github/workflows/release.yml`) が Windows 版・Linux 版・Mac 版の配布物を作って Release に添付します。Windows 版は `tools\pack.ps1` で作ります。

- `Edamichi-<版>-Setup.exe` — Windows 版のインストーラー (Inno Setup のウィザードでインストール先を選び、中の Velopack の Setup.exe で入れる)
- `Edamichi-<版>-win-x64-portable.zip` — Windows 版のポータブル版
- `Edamichi-<版>-full.nupkg`・`-delta.nupkg`・`releases.win.json` など — アプリ内の更新 (Velopack) が読むファイル。名前を変えたり消したりしないこと

- `Edamichi-<版>-linux-x64.AppImage`・`Edamichi-<版>-macos-arm64.zip` — Linux 版と Mac 版 (試験的)。更新用のファイルは `*-linux-*.nupkg`・`releases.linux.json` と `*-osx-*.nupkg`・`releases.osx.json` など

Linux 版と Mac 版は別のジョブ (`unix`) で `tools/pack-linux.sh`・`tools/pack-mac.sh` を使って作り、Windows 版の Release ができたあとに `attach` ジョブ (`tools/release-attach.ps1`) が添付して、本文のダウンロードの表に行を足します。どちらかを作れなくても、Windows 版のリリースは止まりません (一覧のない Release は、アプリが読み飛ばして前の版を見ます)。

### 配布物の仕組み

- **Velopack** (`vpk pack`): 更新用のパッケージ・前の版との差分・Velopack の Setup.exe・ポータブル版を作ります。アプリは起動時 (`Program.Main` の `VelopackApp`) と更新の確認・適用 (`src/Edamichi.Core/Updates/AppUpdater.cs`) で使います。ダウンロード済みの更新も起動時に勝手には適用しません
- **Inno Setup** (`installer/Edamichi.iss`): インストール先を選ぶウィザードだけを担当し、Velopack の Setup.exe を `--installto <フォルダ> --silent` で実行します。アンインストーラーは作らず、「アプリ」の項目とアンインストールは Velopack のものを使います。Velopack はアンインストールでフォルダごと消すので、中身のあるフォルダは選べません。`%LOCALAPPDATA%\Edamichi` はアプリのデータ (WebView2・アバター) の置き場所なので、既定のインストール先は `%LOCALAPPDATA%\Programs\Edamichi` です
- **コード署名** (SignPath Foundation): リポジトリの変数 `SIGNPATH_ORGANIZATION_ID` とシークレット `SIGNPATH_API_TOKEN` を設定すると、インストーラーとポータブル版を SignPath で署名してから添付します (リリースのたびに SignPath の画面で承認。待つのは最大 1 時間)。署名するファイルは `.signpath/artifact-configuration.xml`。設定がなければ署名せずに添付します

- **Linux 版**: `vpk pack` が AppImage を作ります。更新では AppImage のファイルを新しい版に置き換えます
- **Mac 版**: `pack-mac.sh` が作った `Edamichi.app` に、vpk が更新用のプログラム (UpdateMac) を足して ad-hoc で署名し直します。ダウンロードしたアプリを移動せずに開くと、macOS が読み取り専用の一時的な場所から動かすので更新できません (移すように案内します)

手元で作るときは、vpk (`dotnet tool install -g vpk --version 1.2.161`) と Inno Setup 6 (`winget install JRSoftware.InnoSetup`) を入れて実行します。

```powershell
.\tools\pack.ps1 -Version 0.5.0                       # artifacts\installer に作る
.\tools\pack.ps1 -Version 0.5.1 -PreviousFrom artifacts\installer\feed -Out artifacts\v051 -SkipInstaller   # 差分の更新も作る
```

```bash
bash tools/pack-linux.sh 0.5.0                                   # artifacts/linux-app に作る (Windows の Git Bash でも動く)
bash tools/pack-mac.sh 0.5.0                                     # artifacts/mac に作る (macOS だけ。vpk がなければ更新の機能なし)
bash tools/ci/update-test.sh 0.5.0 0.5.1                         # 2 つの版を作り、古い版から更新できるかを確かめる (CI でも実行)
```

更新を手元で試すときは、インストールした Edamichi を環境変数 `EDAMICHI_UPDATE_SOURCE` (新しい版の `feed` フォルダ) を付けて起動します。画面を出さずに確かめるときは `Edamichi.exe --update-selftest <結果のファイル> [--apply]` (確認・ダウンロード・終了後の適用だけをして終了)。

版は、リポジトリのルートの `Directory.Build.props` の `Version` (すべてのプロジェクトで共通。リリースの前にここを上げる)、またはタグから決まります。

紹介文 `docs/release-notes/<タグ>.md` があれば、Release の本文の先頭に入ります。紹介文の画像はスクリーンショットの名前 (`![…](shot:ja-dlg-gitignore)`) で書くと、リリースのビルドで撮った画像が表示されます (画像は `screenshots` ブランチの `release-<タグ>/` に置かれ、Release には添付しません)。書き方と確認のしかたは [docs/release-notes/README.md](release-notes/README.md) にあります。

## リポジトリの保護

リポジトリを公開 (public) にしたら、一度だけ次を実行します (GitHub の無料プランでは、非公開のリポジトリには設定できません)。

```powershell
.\tools\protect-repo.ps1
```

- `main` へ直接のプッシュ・強制プッシュ・削除を禁止。マージにはプルリクエスト、コードオーナー (`.github/CODEOWNERS`) の承認、CI (`build`) の成功が必要
- 管理者は、プルリクエストからなら承認なしでマージできる (自分のプルリクエストは自分で承認できないため)
- リリースのタグ (`v*`) の作成・変更・削除は、管理者だけ (タグのプッシュで署名・公開が動くため。Release Please は管理者のトークン `RELEASE_PLEASE_TOKEN` でタグを作る)
- 外部の人のプルリクエストでは、GitHub Actions を動かす前に毎回承認が必要
- ワークフローの actions は、コミットのハッシュで固定したものしか使えない (`uses: owner/action@<ハッシュ> # v1.2.3` と書く。更新は Dependabot がプルリクエストで出す。`.github/dependabot.yml`)
- 秘密の情報 (トークンなど) の検出と、それを含むプッシュの拒否
- 依存の脆弱性の通知と修正のプルリクエスト (Dependabot)、脆弱性の非公開の報告 (`SECURITY.md`)。脆弱性の修正はすぐに 1 つずつ、それ以外の更新は月に 1 回届く (パッチ・マイナーはまとめて 1 つ、メジャーは 1 つずつ)

ルールは `.github/rulesets/` にあります。変えたらもう一度実行すると上書きされます。

## テスト

### セルフテスト

```powershell
dotnet run --project tests\Edamichi.SelfTest
```

ハンクのステージ、日本語・Shift-JIS、ブランチ、スタッシュ、分岐の判定、マージ / リベース / プル / 取り消しのプレビュー、プルの前のコミットしていない変更の確認 (止まるかの見積もりと、スタッシュ / コミットしてからのプル)、GitHub 連携 (偽の API) などを検証します。プッシュとプルリクエストのたびに CI でも実行されます。

### 画面の確認 (スクリーンショットモード)

`--screenshot` を付けて起動すると、画面外・非アクティブで起動して画面を PNG に保存して終了します。テストモードでは本物の gh を呼びません。

```powershell
$E = ".\src\Edamichi\bin\Debug\net10.0-windows\Edamichi.exe"
& $E --screenshot out.png <repo>
& $E --screenshot out.png --view changes <repo>                     # ローカル変更
& $E --screenshot out.png --view changes --path-mode tree <repo>    # 変更ファイルをツリー表示で (full でルートからのパス)
& $E --screenshot out.png --layout b <repo>                         # 3カラムで撮影
& $E --screenshot out.png --layout a --toggle-layout <repo>         # 起動後に切替えてから撮影
& $E --screenshot out.png --theme light <repo>                      # ライトテーマ
& $E --screenshot out.png --switch-theme <repo>                     # 起動後にテーマ切替 (ウィンドウ作り直し)
& $E --screenshot out.png --terms ja <repo>                         # Git 用語を日本語で
& $E --screenshot out.png --lang en <repo>                          # 英語の画面で (テストの既定は日本語)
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
& $E --screenshot out.png --dialog pull <repo>                        # プル (コミットしていない変更で止まる見込みなら、プルの前にどうするかの選択肢も)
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
| `--github-view issues:10:refresh-new` | 表示中にほかからコメントが付いた状態で、上部の「更新」を押す (一覧と会話に出ることの確認) |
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

## Mac のランナーが割り当てられなかったとき

GitHub の Mac のランナーが混んでいると、Mac 版のジョブが 15 分待って一度も動かないまま失敗することがあります (`The job was not acquired by Runner …`)。このときだけ、`.github/workflows/retry-macos.yml` がそのジョブを自動でやり直します (3 回まで。CI とリリースが対象)。ビルドやテストの失敗はやり直しません。

## CI での画面の確認 (デグレード検査)

プルリクエストで画面に関わるファイル (`src/`・`tests/`・`tools/`・`docs/release-notes/`・ソリューション・このワークフロー) を変えたときに、`.github/workflows/ui.yml` が GitHub の Windows ランナー上で実行します。main へのマージでは実行しません (PR で確認済みのため)。Actions の画面から手動でも実行できます。

- **screenshots** — `tools/ci/screenshots.ps1` で、主な画面とダイアログを日本語 / 英語・ダーク / ライトで撮影します (サンプルのリポジトリと偽の GitHub API を使う)。撮影の時間切れ・画像ができない・`error.log` のエラー・英語の訳がない文言のどれかで失敗します。画像は成果物 (artifact) の `screenshots-1` 〜 `screenshots-4` に残るので、Actions の画面からダウンロードして見た目を確認できます
  - 速くするため、撮る場面を 4 つのジョブ (日本語 2・英語 2) に分け (`-Shard` / `-Shards`)、それぞれ 4 つ同時に撮ります (`-Lanes`。列ごとにサンプルのリポジトリと設定のフォルダを分ける)。`-Only` で名前を指定すると、その場面だけを撮ります
- **release-notes-preview** — まだリリースしていない紹介文を、撮った画像で組み立てて確かめます ([docs/release-notes/README.md](release-notes/README.md))
- **ui-tests** — `tests/Edamichi.UiTests` (FlaUI) で、実際に Edamichi を起動してマウス・キーボードで操作します。プル・取り込みのダイアログのプレビューの読み込み、タブの複数選択 (Ctrl / Shift + クリック)・まとめて閉じる・グループ・名前の変更などを確かめます。失敗したときの画面は成果物の `ui-test-failures` に残ります

手元で動かすとき:

```powershell
dotnet build Edamichi.sln -c Release
# 撮影中はウィンドウがいくつも開くので、PC を触らないこと (-Lanes 1 で 1 つずつ)
.\tools\ci\screenshots.ps1 -Bin src\Edamichi\bin\Release\net10.0-windows -TestBin tests\Edamichi.SelfTest\bin\Release\net10.0-windows -Out artifacts\screenshots
# UI テストはマウスとキーボードを実際に使うので、実行中は PC を触らないこと
dotnet tests\Edamichi.UiTests\bin\Release\net10.0-windows\Edamichi.UiTests.dll --exe src\Edamichi\bin\Release\net10.0-windows\Edamichi.exe
```

UI テストのためのアプリの仕組み: `--ui-test` (テストモードのまま、ウィンドウを画面に出す)、環境変数 `EDAMICHI_SETTINGS_DIR` (設定と error.log の保存先を切り替える)、ダイアログの OK / キャンセルの AutomationId (`OkButton` / `CancelButton`)。XAML で `x:Name` を付けた部品は、その名前で探せます。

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

英語版の README (`README.en.md`) のスクリーンショットは `docs/screenshots/en/` にあり、英語の画面と英語のサンプルデータで撮ります。

```powershell
.\tools\make-sample-repo.ps1 -Path $env:TEMP\en\sample-app -English
dotnet run --project tests\Edamichi.SelfTest -- --serve-mock 18766 --english   # 別のターミナルで
$G = "--lang", "en", "--github-api", "http://localhost:18766", "--github-repo", "sample-org/sample-app"
& $E --screenshot docs\screenshots\en\history.png @G $env:TEMP\en\sample-app
# ほかも上と同じ引数に @G を付けて docs\screenshots\en\ に (pull.png は main に手元のコミットを 1 件足したコピーで、GIF は --frames 1 の連番画像から作る)
```

## アイコン

`tools/icon/make-icon.py` で、アプリのアイコン (複数サイズの .ico と .png) を作ります。

```powershell
python tools\icon\make-icon.py src\Edamichi\Assets\Edamichi
```

## データの保存先

| 場所 | 内容 |
|---|---|
| `<設定フォルダ>/settings.json` | 開いているタブ・最近のリポジトリ・リポジトリのフォルダ (と前回見つけたリポジトリ)・ウィンドウの位置・表示の設定 |
| `<設定フォルダ>/pending-reviews.json` | 未送信のレビューコメント |
| `<設定フォルダ>/error.log` | 予期しないエラーの記録 |
| `%LOCALAPPDATA%\Edamichi\WebView2` | WebView2 の作業用フォルダ (Windows 版だけ) |
| `avatars` (Windows では `%LOCALAPPDATA%\Edamichi\avatars`) | アバター画像のキャッシュ。場所は .NET の `LocalApplicationData` の下の `Edamichi` |

設定フォルダは、Windows が `%APPDATA%\Edamichi`、Mac が `~/Library/Application Support/Edamichi`、Linux が `~/.config/Edamichi` です。

旧名 (Sprig) の設定フォルダ (Windows では `%APPDATA%\Sprig`) があり、Edamichi の設定フォルダがまだないときは、起動時に中身をコピーして引き継ぎます。

## 画面の言語 (日本語 / 英語)

画面の文言は日本語で書き、`L("…")` / `L($"…{x}…")` で包みます (`src/Edamichi/Loc.cs`。Edamichi.Core へリンク)。英語の画面では .NET のリソース `src/Edamichi/Localization/Strings.en.resx` (名前 = 日本語の文言、値 = 英語。Edamichi.Core にリンクで取り込まれ、ビルドでサテライトアセンブリ `en/Edamichi.Core.resources.dll` になる) の訳に置き換え、訳がなければ日本語のまま表示します。

- 補間文字列は、穴を `{0}` `{1}` … にした形が鍵になります (例: `L($"{n} 件のコミット")` → 鍵 `"{0} 件のコミット"`)。訳でも同じ番号で値を埋めます (語順を変えてよい)
- XAML は `Text="{l:T '日本語'}"`。同じ日本語でも場所によって訳を変えたいときは `{l:T ブランチ, En='Branches'}` / `Pick("ブランチ", "Branches")`
- 言語は起動時に決まります (初回は OS の表示言語が日本語なら日本語、それ以外は英語。設定 → 表示 → 言語で変更。Windows 版は再起動で反映、Linux 版・Mac 版はすぐに反映)
- 文言を追加・変更したら `Strings.en.resx` にも訳を追加します (Visual Studio の resx エディタなどで編集できます)。セルフテストの「英語の画面 (訳)」が、訳のない文言と `{0}` の食い違いを見つけます
- 実際の画面で訳がなかった文言は、環境変数 `EDAMICHI_LOC_MISSING` にファイル名を入れて起動すると、終了時に書き出します

## Linux 版 (試験的)

`src/Edamichi.Linux` は、画面を [Avalonia](https://avaloniaui.net/) で作り直した Linux 版です。Git の操作・グラフのレーンの計算・取り込みのプレビューの計算は `Edamichi.Core` を Windows 版と共有していて、Linux 版にあるのは画面だけです (同じ処理を二重に書かない)。Core のソースの大半は `src/Edamichi` に置いたまま、Core のプロジェクトへリンクで取り込んでいます。

### 必要なもの

- .NET 10 SDK (AppImage で使うだけなら不要)
- git (2.38 以降だとコンフリクトの予測も使える)
- 日本語のフォント (Noto Sans CJK JP があればそれを使う。Ubuntu なら `fonts-noto-cjk`)

### ビルドと起動

```bash
dotnet build src/Edamichi.Linux -c Release
dotnet run --project src/Edamichi.Linux -c Release -- <リポジトリのフォルダ>   # 前回のタブに足して開く。省略すると前回のタブだけ
```

`Edamichi.sln` にも入っているので、Windows で `dotnet build Edamichi.sln` してもビルドされます (Avalonia は Windows でもビルドできる)。

### 画面の確認 (スクリーンショット)

Windows 版と同じく `--screenshot` で、読み込み後の画面を PNG に保存して終了します (テストモード。設定を読み書きしない)。画面のない環境では Xvfb を使います。

```bash
B=src/Edamichi.Linux/bin/Release/net10.0/Edamichi.Linux.dll
xvfb-run -a -s "-screen 0 1600x1000x24" dotnet $B --screenshot out.png <repo>                       # 履歴
xvfb-run -a -s "-screen 0 1600x1000x24" dotnet $B --screenshot out.png --view changes <repo>        # ローカル変更
xvfb-run -a -s "-screen 0 1600x1000x24" dotnet $B --screenshot out.png --select 3 <repo>            # 4 番目のコミットを選んで
xvfb-run -a -s "-screen 0 1600x1000x24" dotnet $B --screenshot out.png --dialog merge:main <repo>   # マージ (rebase:<branch> / deliver:<branch> / pull も可)
xvfb-run -a -s "-screen 0 1600x1000x24" dotnet $B --screenshot out.png --dialog merge:main --run-dialog <repo>  # 既定の選択のまま実行して結果を撮る
xvfb-run -a -s "-screen 0 1600x1000x24" dotnet $B --screenshot out.png --lang en <repo>             # 英語の画面で (--theme light でライトテーマ)
xvfb-run -a -s "-screen 0 1600x1000x24" dotnet $B --screenshot out.png --dialog settings <repo1> <repo2>  # 設定画面 (リポジトリを複数渡すとタブで開く)
```

### 画面のテスト

`tests/Edamichi.Linux.Tests` は、一時フォルダに作ったリポジトリをウィンドウで開き、ボタン・メニュー・ダイアログを操作して git の状態を確かめます。GitHub の画面は、自己テストと同じ偽の API (`MockGitHub`) と偽の gh (`GhCliFake`) で動かし、本物の GitHub にはアクセスしません。Avalonia.Headless を使うので画面のない環境でも動き、CI では Linux と macOS の両方で実行します。

```bash
dotnet run --project tests/Edamichi.Linux.Tests -c Release -- artifacts/ui             # 画像も保存する (フォルダは省略可)
dotnet run --project tests/Edamichi.Linux.Tests -c Release -- --part 1/3               # 3 つに分けた 1 つ目だけ
```

### できること

| 画面 | 内容 | Windows 版で対応するもの |
|---|---|---|
| タブ | リポジトリごとのタブ。ドラッグで並べ替え、Ctrl (⌘) / Shift + クリックで複数選択、ピン留め、名前の変更、グループ (名前・色・折りたたみ・閉じて開き直す)。収まらなければスクロール。起動すると前回のタブに戻る | MainWindow のタブ (並びの計算は Core の TabLayout を共用) |
| 新しいタブ | 最近使ったリポジトリ、登録したフォルダの中のリポジトリ (階層のまま・絞り込み)、クローン、リポジトリではないフォルダの初期化 (.gitignore のテンプレート付き) | MainWindow の新しいタブ・RepoFolders・Init (計算は Core の RepoFolderEntry・RepoInit) |
| クイック起動 | Ctrl+P (⌘P) でブランチ・操作・コマンド・タブ・コミット・リポジトリを検索して実行。F1 でショートカットの一覧 | QuickLaunch (検索は Core の QuickSearch) |
| 設定 | リポジトリのフォルダ・言語・テーマ (ダーク / ライト)・Git 用語の表示・変更ファイルの表示・コミット欄の位置・自動フェッチ・コミットの送信キー。言語とテーマも再起動しないで変わる | 設定画面 |
| 履歴 | すべてのブランチのコミットをグラフ (レーン・色・マージの線) 付きで一覧。ブランチ / タグのバッジ、作者・日時・SHA | RepoView の CommitList と GraphCell |
| コミットの詳細 | 件名・本文・SHA・作者・日時・親、変更されたファイル、ファイルごとの差分 (統合 / 左右、外部のエディタで開く)。検索 (Ctrl+F)、戻る / 進む (Alt+← / →、Mac は ⌘[ / ⌘]) | RepoView の詳細と DiffView |
| サイドバー | ローカル変更 (件数)・すべてのコミット、ブランチ (↑↓ 件数)・リモート・タグ。選ぶとそのコミットへ、ダブルクリックで切り替え (リモートブランチは追跡ブランチを作る)。右クリックでマージ / リベース・作成・名前の変更・削除・タグのプッシュ | RepoView のサイドバー |
| 切り替えの確認 | ローカルの変更と重なって切り替えられないとき、スタッシュして切り替え / 切り替え先で戻す / 破棄 を選ぶ | RepoView.Checkout |
| スタッシュ | 退避・適用・ポップ・削除・中身の表示、「Edamichi 退避」の状態に戻す | サイドバーのスタッシュ |
| コミットの操作 | 右クリックで、切り離してチェックアウト・ブランチ / タグの作成・チェリーピック・取り消し (リバート / リセットを図で比べる)・リセット | RepoView の履歴のメニューと RepoView.Undo |
| ローカル変更 | 未ステージ / ステージ済みの一覧と差分、ファイル (複数選択)・ハンク・選んだ行ごとのステージ / 解除 / 破棄、すべてステージ / すべて戻す、一覧の間のドラッグ、フォルダのツリー表示、コミット、直前のコミットの修正 (アメンド) | RepoView のローカル変更 |
| ブランチを取り込む | 目的 (相手の最新を取り込む / いまのブランチを相手に入れる) とやり方 (マージ / リベース・マージの方法) を選ぶと、結果の履歴図・要点・コンフリクトの予測をアニメーションで表示して実行 | RepoView.Integrate と IntegratePreview |
| コンフリクトの解決 | ブロックごとに自分 / 相手 / 両方、ファイル全体をどちらかに、変更 / 削除のコンフリクトは残す / 削除。解決すると次のファイルへ | ConflictView |
| プル | 上流の最新を取り込む結果の図を見てから、マージ (fast-forward の扱いも選べる) / リベースでプル。コミットしていない変更で止まるときは、スタッシュ / 戻す / コミット を選ぶ | RepoView.Pull (選択肢は Core の PullOptions・PullBlock) |
| プッシュ | リモートとブランチ名・追跡 (-u)・タグ・強制プッシュ (確認付き)。リモートがなければ設定へ | RepoView の PushAsync |
| 分岐の解決 | 両側のコミットと原因・おすすめの対応・実行するコマンドを示して解決。終わったら元に戻せる | DivergenceDialog (診断と実行は Core の DivergencePlan) |
| 失敗したときの案内 | 原因の説明と次にする操作のボタン。タグの食い違い・取り込み元が複数・容量の上限を超えるファイルは専用の画面 | RepoView.TagClobber・MultipleUpstream・LargePush |
| ワークツリー・サブモジュール | 追加・開く・削除・記録の整理。サブモジュールの中の変更のステージとコミット、親の記録のステージ、入れ子のリポジトリの登録 | RepoView.Worktree・Submodules (Core の SubmoduleChanges) |
| リモートの設定 | GitHub に作成 (gh) / 既存を選ぶ / URL、名前・URL の変更、削除 | RepoView.Remote |
| ファイル | 作業フォルダかコミットの時点のファイルをツリーで見る。絞り込み、画像の表示 | FileBrowser (ツリーは Core の FileNode) |
| .gitignore | 変更の右クリックから追加、エディタ (一致するファイルの確認・並べ替え・テンプレート・テキスト編集)、大きなファイルの確認 | GitIgnoreEditor・PatternDialog (Core の GitIgnoreDocument・PathCandidate) |
| プルリクエスト / Issue | 一覧 (絞り込み・並び順・検索・続きの読み込み)、会話・チェック・変更ファイル、コメント、行へのコメントとレビュー、作成 (Issue テンプレートとフォーム)、編集・クローズ、チェックアウト、マージ (方法を図で選ぶ・ブランチの後片付け)、コンフリクトの解決の案内。ブランチとコミットに PR の番号を出す | GitHubView・RepoView.GitHub (通信と判定は Core の GitHubClient・PullMerge・TimelineBuilder) |
| アカウント・通知 | gh のアカウントの選択 (リポジトリごと / 既定)・ブラウザでのログイン・ログアウト、コミットの作成者、通知 (タブバーのベル) | MainWindow.Accounts・Notifications、RepoView.Author (Core の GhAuth・GhLogin・NotificationStore) |
| フォークの同期 | フォーク元より遅れているコミットの数と「同期」 | RepoView.SyncFork |
| 更新 | 新しい版があるとタブバーに「更新があります」。押したときだけダウンロードして入れ替える | MainWindow.Updates (状態は Core の UpdateSession) |
| そのほか | フェッチ、プッシュ (上流がなければ設定)、マージ / リベースの途中のバナー (続行・中止)、フォルダのドラッグ＆ドロップで開く | ツールバー・バナー |

### 制限 (Windows 版との違い)

- プルリクエスト / Issue の本文は、画像をリンクで表示する (WebView2 を使わず、Markdig で読んで部品で表示する)
- 履歴の 3 カラムのレイアウト、サイドバーの折りたたみ・フォルダ分け・絞り込みはない
- ファイルの画面は、画像のほかはテキストで表示する (Markdown・HTML・SVG の表示は WebView2 を使う Windows 版だけ)
- リポジトリのファイルの変更を監視しない (ウィンドウに戻ったときに読み直す)
- ターミナルで開く機能はない
- 設定画面に出すのは、この版で効くものだけ
- 設定は `~/.config/Edamichi/settings.json` (Windows 版と同じ形式)。配布は x64 の AppImage だけ。実行には libicu と fontconfig が要る (多くのデスクトップ環境には入っている)

## macOS 版 (試験的、Apple Silicon)

`src/Edamichi.Linux` は macOS (Apple Silicon の Mac、macOS 12 以降) でも動きます。できること・制限は上の Linux 版と同じで、macOS だけの処理は `MacIntegration.cs` にまとめています。

- メニューバー: 新しいタブ (⌘T)・開く (⌘O)・タブを閉じる (⌘W)・設定 (⌘,)・ローカル変更 (⌘1)・すべてのコミット (⌘2)・プルリクエスト (⌘3)・Issue (⌘4)・ファイル (⌘5)・更新 (⌘R)・フェッチ / プル / プッシュ (⇧⌘F / L / P)・マージ
- Dock のアイコンにフォルダをドロップするか、Finder の「このアプリケーションで開く」でリポジトリを開く
- Finder から起動したときも Homebrew の git・git-lfs などを使えるよう、`/opt/homebrew/bin` などを PATH に足す
- 設定は `~/Library/Application Support/Edamichi/settings.json`

必要なのは .NET 10 SDK (arm64) と git (`xcode-select --install` か `brew install git`) です。

```bash
dotnet run --project src/Edamichi.Linux -c Release -- <リポジトリのフォルダ>   # ビルドして起動
bash tools/pack-mac.sh                                                          # artifacts/mac に Edamichi.app と zip を作る (.NET のランタイム同梱)
```

CI の macos ジョブも同じスクリプトでアプリを作り、更新のテストと画面の撮影をします (成果物 `macos-app` と `macos-screenshots`)。

アプリの署名は ad-hoc で、Apple の公証は受けていません。ダウンロードしたアプリは初めて開くときに止められるので、「システム設定」→「プライバシーとセキュリティ」→「このまま開く」で許可します (手元で作ったアプリはそのまま開けます)。

## 環境変数

| 名前 | 内容 |
|---|---|
| `EDAMICHI_GITHUB_TOKEN` | GitHub のトークンを直接渡す (gh・Git Credential Manager より優先)。github.com と、環境変数 `GH_HOST` で指定したホストだけに使う。gh 用の `GH_TOKEN`・`GITHUB_TOKEN`・`GH_ENTERPRISE_TOKEN`・`GITHUB_ENTERPRISE_TOKEN` も、PR / Issue では同じホストだけに使う |
| `EDAMICHI_TEST=1` | テストモード (本物の gh を呼ばない) |
| `EDAMICHI_SETTINGS_DIR` | 設定と error.log の保存先 (テスト用。本物の設定を使わない) |
| `EDAMICHI_LOC_MISSING` | 英語の画面で訳がなかった文言を、終了時にこのファイルへ書き出す |
