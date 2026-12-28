# リリースの規約

Edamichi の版の付け方・リリースの流れ・PR のタイトルとスクリーンショットの決まりをまとめています。配布物の中身と作り方は [DEVELOPMENT.md の「リリース」](DEVELOPMENT.md#リリース) を見てください。

## リリースの形式

- 版は [Semantic Versioning](https://semver.org/lang/ja/) (`X.Y.Z`) で付けます。いまの版は `Directory.Build.props` の `Version` と `.release-please-manifest.json` にあります (どちらも Release Please が書き換えるので、手で変えない)。
- タグは `vX.Y.Z` (例: `v0.6.0`) です。
- 配布物 (Windows 版のインストーラー・ポータブル版、Linux 版、Mac 版、アプリ内の更新用のパッケージ) は、これまでどおり [release.yml](../.github/workflows/release.yml) がタグの push で作って Release に添付します。

## 流れ

1. 変更は PR で main に入れます (タイトルは下の規約で)。
2. main に入るたびに [Release Please](https://github.com/googleapis/release-please) ([release-please.yml](../.github/workflows/release-please.yml)) が、次の版と変更履歴を計算して **リリース PR** (タイトルは `chore(main): release …`) を作り、その後も更新し続けます。リリース PR では `CHANGELOG.md`・`version.txt`・`Directory.Build.props` の版・`.release-please-manifest.json` が書き換わります。
3. 変更がたまってリリースしたくなったら、リリース PR をマージします (紹介文は、それぞれの PR で `docs/release-notes/next/` に入れておく)。
4. Release Please がタグ `vX.Y.Z` と GitHub Release (下書きでない公開。本文は変更履歴) を作ります。
5. タグの push で release.yml が動き、配布物を Release に添付し、本文の画像を `screenshots` ブランチの `release-<タグ>/` に置いて、本文の先頭にダウンロードの欄 (Windows 版・Linux 版・Mac 版へのリンク)・紹介文・「画面の変更」を足します (Release Please の変更履歴はその下に残ります)。

Release は 4 の時点で公開され、配布物は 5 が終わるまで (署名の承認を待つと最大 1 時間ほど) 付きません。

手でタグを push してリリースすることもできますが (release.yml が Release を作る)、Release Please の版 (`.release-please-manifest.json`) とずれるので、通常は使いません。

## PR のタイトル

PR のタイトルは [Conventional Commits](https://www.conventionalcommits.org/ja/v1.0.0/) の形で書きます。種類の後ろの件名は日本語でかまいません。

```
feat: タブのグループを色で見分けられるように
fix: フェッチでタグが食い違うと止まる問題を直す
improve: ツールバーのボタンの並びを整理
feat(github): PR のレビューコメントを下書きで保存
feat!: 設定ファイルの形式を変える
```

| 種類 | 変更履歴の節 | 版への効き方 |
|---|---|---|
| `feat` | 新機能 | マイナーを上げる (0.5.0 → 0.6.0) |
| `fix` | 不具合修正 | パッチを上げる (0.5.0 → 0.5.1) |
| `improve` | 改善 | パッチを上げる |
| `perf` | 改善 | パッチを上げる |
| `deps` | 依存の更新 | パッチを上げる |
| `refactor` | 内部の変更 | パッチを上げる |
| `docs` | ドキュメント | パッチを上げる |
| `chore`・`test`・`ci`・`build` | (載せない) | これだけではリリース PR は作られない |

- **`feat` はできることが増えるときだけ** に使います。いまある画面の並び・見た目・文言・使い勝手を直すだけの変更 (UI の調整) は、規模が大きくても `improve` にします。動きがおかしいのを直すなら `fix` です。迷ったら「リリースの紹介で『新しくこれができます』と書けるか」で決めます。
- 版は、リリースに入る変更のうち一番大きいものに合わせて上がります (feat が 1 つでもあればマイナー)。
- **破壊的変更** (設定やデータの互換がなくなるなど) は、`feat!:` / `fix!:` のように `!` を付けるか、本文 (コミットメッセージの本文) に `BREAKING CHANGE: <説明>` と書きます。1.0 になるまではマイナー (0.5.0 → 0.6.0)、1.0 以降はメジャー (1.2.0 → 2.0.0) を上げます。
- `deps` は配布物に入る依存 (`src/` の NuGet パッケージ) の更新に使います。Dependabot の PR のタイトルは [dependabot-title.yml](../.github/workflows/dependabot-title.yml) が、変えたファイルに合わせて `deps`・`ci` (actions)・`build` (テストの依存など) にそろえます。PR ができた直後は、このワークフローが終わってタイトルが直ってからマージしてください。
- 規約に従わないタイトル (種類がない・知らない種類) の変更は、変更履歴に載らず、版も上げません。

### マージのしかた

Release Please が読むのは main のコミットメッセージです。PR のタイトルを変更履歴に使うため、PR は **Squash and merge** でマージします (スカッシュのコミットメッセージが PR のタイトルになるように、リポジトリの設定 → General → Pull Requests の「Allow squash merging」で既定のメッセージを「Default to pull request title」にしておく)。

「Create a merge commit」でマージすると、マージのコミット (`Merge pull request #… from …`) は規約の形ではないので、PR のタイトルではなく PR の中の個々のコミットのメッセージが読まれます (それらが規約の形でなければ変更履歴に載りません)。

### マージしたあとで種類を直す

マージ済みの PR の種類が違っていた (UI の調整を `feat` にしたなど) ときは、リリース前なら、その PR の本文の末尾に次のように書くと、Release Please がコミットメッセージの代わりにこれを読みます。次に Release Please が動いたとき (main への push、または Actions から release-please.yml を手で実行) にリリース PR の変更履歴と版が直ります。

```
BEGIN_COMMIT_OVERRIDE
improve: ツールバーと絞り込みの整理
END_COMMIT_OVERRIDE
```

## スクリーンショット

- 画面に関わるファイルを変えた PR では、UI checks ([ui.yml](../.github/workflows/ui.yml)) が **PR の本文と、まだリリースしていない紹介文で使っている場面だけ** を撮ります (撮る場面は [tools/ci/screenshot-plan.ps1](../tools/ci/screenshot-plan.ps1) が決める)。
  - 本文: `` `dlg-largepush` `` のようにバッククォートで書いた場面の名前 (日本語と英語の両方を撮る)、`screenshots` ブランチの画像、`shot:<名前>`
  - 紹介文 (`docs/release-notes/next/*.md` など): `shot:<名前>`
  - 場面の名前は [tools/ci/screenshots.ps1](../tools/ci/screenshots.ps1) の `$scenes` にあります。どこにも書いていなければ撮りません。
  - 全場面を撮るときは、Actions から UI checks を手で実行し、`all` を選びます。
- テーマは **ライトが基準** です (ダークは `history-dark` のように `-dark` の付く場面だけ)。
- 撮った画像 (`ja-<場面>.png` と `en-<場面>.png`) が、専用ブランチ `screenshots` の `pr-<PR 番号>/` に発行されます (publish-screenshots ジョブ)。UI checks の実行の概要 (Summary。PR の Checks から開く) に、画像の一覧と本文に載せる書き方が出ます (PR へのコメントは、メールの通知が届くので付けません)。同じリポジトリのブランチからの PR だけで、fork からの PR では発行しません。
  - コミットを push するたびに撮り直して `pr-<PR 番号>/` を置き換えます。使わなくなった場面の画像は消えます。
  - **本文を書き換えたとき** は、撮る場面が変わったときだけ撮り直します (UI テストはしません)。紹介文を変えたときは、そのコミットの push で撮り直します。
  - 使っている場面がなくなったら、`pr-<PR 番号>/` を消します。
- **PR の本文には、変更した画面の場面の名前を書く** か、画像を `screenshots` ブランチのアドレスで載せます。画像の書き方は UI checks の実行の概要からコピーできます。

  ```markdown
  ![ja-history](https://github.com/kleusbalut/Edamichi/blob/screenshots/pr-31/ja-history.png?raw=true)
  ```

- リリースのとき、release.yml は前のタグからそのタグまでにマージした PR の **本文に載っている** `screenshots/pr-<番号>/<名前>.png` の画像を `screenshots` ブランチの `release-<タグ>/pr-<番号>-<名前>.png` に写し、Release の本文の「画面の変更」の節に PR へのリンクと一緒に並べます (紹介文があればその後ろ)。画像を載せていない PR は、本文に `` `場面の名前` `` (例 `` `dlg-largepush` ``) と書いた場面の画像を使います。画面を変えていない PR では何も載せなくてかまいません。
- `screenshots` ブランチは CI の生成物置き場です。手で編集しないでください。履歴は残さず、発行のたびにいまの中身を 1 つのコミットにして上書きします (`git clone` は既定ですべてのブランチを取るので、画像の履歴を積み増すとクローンが重くなるため)。古い PR のフォルダは残しておいてかまいません (消すときは、リリース済みの PR のものから。まだリリースしていない PR のフォルダを消すと、リリースの「画面の変更」に出なくなります)。

## 紹介文

使う人に関わる変更 (`feat`・`fix`・`improve`・`perf`) を入れた PR で、`docs/release-notes/next/<名前>.md` に紹介文を日本語と英語で足しておくと、リリースのときに前の版のあとに足したものを集めて、Release の本文の先頭に入れます。版の全体の説明は `docs/release-notes/<タグ>.md` (例: `docs/release-notes/v0.6.0.md`) に書けます (書き方は [docs/release-notes/README.md](release-notes/README.md))。

なくてもリリースはできますが、**Release の英語の説明は紹介文からしか作られない** ので、紹介文のない変更は英語では載りません。抜けは、リリース PR の CI の `release-notes` のチェックで分かります (マージに必須ではありません)。

## セットアップ (最初に一度)

### シークレット `RELEASE_PLEASE_TOKEN` (推奨)

GitHub の仕様で、ワークフローの `GITHUB_TOKEN` で作ったタグや PR は、ほかのワークフローを起動しません。そのため Release Please には専用のトークンを渡すことを勧めます。release-please.yml は、シークレット `RELEASE_PLEASE_TOKEN` があればそれを、なければ `GITHUB_TOKEN` を使います。

- **PAT (fine-grained personal access token) の場合**: GitHub の Settings → Developer settings → Personal access tokens → Fine-grained tokens で、対象のリポジトリを Edamichi だけにし、権限を Contents: Read and write・Pull requests: Read and write (Metadata: Read は自動) にして作ります。リポジトリの Settings → Secrets and variables → Actions に `RELEASE_PLEASE_TOKEN` として登録します。期限が切れたら作り直して登録し直します。
- **GitHub App の場合**: 同じ権限 (Contents・Pull requests の Read and write) の App を作ってこのリポジトリにインストールし、release-please.yml で [actions/create-github-app-token](https://github.com/actions/create-github-app-token) で発行したトークンを `token` に渡すように変えます (App の ID と秘密鍵をシークレットに登録)。個人の期限付きのトークンに頼らずに済みます。

**トークンがないとき** (`GITHUB_TOKEN` で動いたとき) も、リリース PR・タグ・GitHub Release は Release Please が作ります。ただし:

- タグの push で起動する release.yml が動かないので、Release に配布物 (Windows 版・Linux 版・Mac 版と、アプリ内の更新用のファイル) が添付されません。release.yml はタグの push でだけ動くワークフローなので、Actions の画面から手で実行することもできません。アプリ内の更新からも、その版は見えません。
- リリース PR で CI (マージに必須のチェック `build`) が動かないので、リリース PR は管理者が保護ルールを越えてマージすることになります。

このため、トークンを設定してから運用してください。

### そのほかの設定

- Actions がリリース PR を作れるように、リポジトリの Settings → Actions → General → Workflow permissions で「Allow GitHub Actions to create and approve pull requests」をオンにします (`GITHUB_TOKEN` で動かすとき)。
- スカッシュのコミットメッセージの既定を「Default to pull request title」にします (上の「マージのしかた」)。

## 設定のファイル

| ファイル | 内容 |
|---|---|
| `release-please-config.json` | Release Please の設定 (版の付け方・タグの形 `vX.Y.Z`・変更履歴の節の名前・版を書き換えるファイル) |
| `.release-please-manifest.json` | いまの版 (Release Please が更新する) |
| `version.txt` | 版 (Release Please の `simple` の形式が書き換えるファイル) |
| `CHANGELOG.md` | 変更履歴 (最初のリリース PR で作られる) |
| `Directory.Build.props` | `<!-- x-release-please-version -->` の付いた行の版を Release Please が書き換える |
