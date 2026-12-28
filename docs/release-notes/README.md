# リリースの紹介文

GitHub の Release ページの本文の先頭に入れる紹介文です。

## どこに書くか

- **PR ごとの紹介文** (ふつうはこちら): 使う人に関わる変更 (`feat`・`improve`・`perf` と、不具合を直す `fix`) を入れた PR で、`docs/release-notes/next/<名前>.md` を足します (名前は自由。例 `diff-text-select.md`)。
  - 版の番号は Release Please がリリースのときに決めるので、PR では版を書きません。
  - リリースのとき、前の版のあとに足した紹介文を集めて 1 つにします。ファイルは消さなくてかまいません (同じものが次の版に入ることはありません)。
  - 先頭に `<!-- 種類: feat -->` (`feat` / `improve` / `fix`) と書くと、「新しい機能 / 改善 / 修正」の節に分けます。書かなければ `feat` です。
  - 本文は `###` の見出しから書きます (`##` の節は自動で付けます)。
- **版の紹介文** (任意): 版の全体の説明 (「0.5.0 から更新できます」など) は `docs/release-notes/v<版>.md` に書きます。PR ごとの紹介文より前に入ります。リリース PR をマージする前に main に入れておきます。

タグ (`v*`) をプッシュすると (Release Please がリリース PR のマージで作るタグも)、[release.yml](../../.github/workflows/release.yml) が次のことをします。

1. 配布物 (Windows 版のインストーラー・ポータブル版と、更新用のパッケージ) を作る (`tools/pack.ps1`)。Linux 版と Mac 版は別のジョブで作り、Release ができたあとに添付する
2. 紹介文を集めて 1 つにする ([tools/release-notes-collect.ps1](../../tools/release-notes-collect.ps1))
3. 紹介文があれば、そのビルドでスクリーンショットを撮る ([tools/ci/screenshots.ps1](../../tools/ci/screenshots.ps1))
4. 紹介文で使っている画像だけを `screenshots` ブランチの `release-<タグ>/` に置き、本文の画像をそのアドレスに置き換える (Release には添付しない)
5. ダウンロードの欄 (配布物へのリンク)・紹介文・「画面の変更」(PR のスクリーンショット) を、Release の本文の先頭に足す (その下に Release Please の変更履歴)

紹介文がなければ、これまでどおり変更履歴 (と画面の変更) だけになります。

## 画像の書き方

画像は、ファイルではなくスクリーンショットの名前で書きます。

```markdown
![.gitignore のエディタ](shot:ja-dlg-gitignore)
```

- 名前は `<言語>-<場面>` です。言語は `ja` / `en`、場面は `screenshots.ps1` の `$scenes` の `Name` です。
  例: `ja-changes`、`en-dlg-largefiles`、`ja-history-dark` (ダークテーマ。ほかはライトテーマで撮ります)
- 紹介したい画面がまだなければ、`screenshots.ps1` の `$scenes` に 1 行足します。特別な状態 (ダイアログやメニューを開いたところ) は `--dialog <名前>` で撮れます (`MainWindow.TakeScreenshotAndExitAsync`)。
- 画像は毎回リリースのビルドで撮り直すので、画面を変えても紹介文を直す必要はありません。リリースでは、紹介文で使っている画像だけを撮ります。

- 本文では**サムネイル** (幅 400 ピクセル。クリックで元の大きさ) で表示します。幅を変えるときは `shot:<名前>=<幅>` (例: `shot:ja-history=800`)、元の大きさのまま出すときは `shot:<名前>=full` と書きます。

`<!-- -->` のコメントは本文に出ません (書き方のメモなどに使えます)。

## 確認のしかた

- **PR**: UI checks の release-notes-preview ジョブが、まだリリースしていない紹介文 (最新のタグのあとに足した `docs/release-notes/next/*.md` と、タグのない `docs/release-notes/v*.md`) を、リリースと同じく 1 つにまとめて撮った画像で組み立てます。
  - 画像の名前が間違っている (そのスクリーンショットがない) と失敗します。
  - 組み立てた本文と画像は、成果物 `release-notes-preview` にあります。
- **手元**: スクリーンショットを撮ってから組み立てます。`body.md` を VS Code などのプレビューで開くと、画像付きで見られます。

  ```powershell
  dotnet build tests\Edamichi.SelfTest -c Release
  .\tools\ci\screenshots.ps1 -Bin src\Edamichi\bin\Release\net10.0-windows -TestBin tests\Edamichi.SelfTest\bin\Release\net10.0-windows -Out artifacts\screenshots -Only ja-dlg-gitignore,en-dlg-gitignore
  .\tools\release-notes-collect.ps1 -Since v0.10.0 -Out artifacts\notes.md
  .\tools\release-notes.ps1 -Notes artifacts\notes.md -Shots artifacts\screenshots -Out artifacts\release-preview -Preview
  ```

## 書き方の例

`docs/release-notes/next/gitignore-editor.md`:

```markdown
<!-- 種類: feat -->
### .gitignore のエディタ
無視するファイルを一覧で編集できるようになりました。ローカル変更からファイルやフォルダをドロップして追加できます。

![.gitignore のエディタ](shot:ja-dlg-gitignore)

<details><summary>English</summary>

### .gitignore editor
Edit ignored files as a list. Drop files and folders from Local changes to add them.

![.gitignore editor](shot:en-dlg-gitignore)

</details>
```

英語は `<details><summary>English</summary> … </details>` で畳んで書きます。紹介文ごとの英語を 1 つにまとめ (節も英語の名前で付けます)、Release の本文の**一番上に置きます** (畳んだまま)。英語がない紹介文は、日本語だけが載ります。

**英語の説明は、紹介文からしか作られません。** その下の変更履歴は PR のタイトル (日本語) のままなので、紹介文のない変更は、英語では何も載りません。

### あとから足すとき

リリース PR の CI (`release-notes` のチェック) は、英語つきの紹介文がない `feat` / `fix` / `improve` / `perf` の変更を並べて失敗します ([tools/ci/release-notes-check.sh](../../tools/ci/release-notes-check.sh))。マージに必須のチェックではありません。

足すときは、リリース PR をマージする前に、紹介文だけの PR (`docs: …`) を main に入れます。どの変更の紹介文かが分かるように、PR の番号を書きます (1 つの紹介文で複数の変更を説明してもかまいません)。

```markdown
<!-- 種類: fix -->
<!-- PR: #119, #122 -->
```

## 画面の変更

紹介文とは別に、PR の CI が撮ったスクリーンショット (screenshots ブランチの `pr-<番号>/`) も Release に載せます (「画面の変更」の節)。

- PR の本文に screenshots ブランチの画像を載せていれば、その画像を使います。
- 載せていなければ、本文に `` `dlg-largepush` `` のようにバッククォートで書いた場面を使います。
- 日本語の画像 (`ja-<場面>.png`) は本文に、英語の画像 (`en-<場面>.png`) は英語の折りたたみの中 (「Screen changes」) に載せます。PR の CI が両方を撮ります。
- 紹介文の `shot:` で使っている場面は、重ねて載せません。
