# リリースの紹介文

GitHub の Release ページの本文の先頭に入れる紹介文です。`v0.3.0` をリリースするなら `docs/release-notes/v0.3.0.md` に書きます。
新しい機能や画面の変更を入れた PR で、一緒に書き足してください。

タグ (`v*`) をプッシュすると、[release.yml](../../.github/workflows/release.yml) が次のことをします。

1. 配布物 (インストーラー・ポータブル版・更新用のパッケージ) を作る (`tools/pack.ps1`)
2. 紹介文があれば、そのビルドでスクリーンショットを撮る ([tools/ci/screenshots.ps1](../../tools/ci/screenshots.ps1))
3. 紹介文で使っている画像だけを Release に添付し、本文の画像をその添付に置き換える
4. 紹介文の下に、自動のリリースノート (マージした PR の一覧) を付けて Release を作る

紹介文がなければ、これまでどおり自動のリリースノートだけになります。

## 画像の書き方

画像は、ファイルではなくスクリーンショットの名前で書きます。

```markdown
![.gitignore のエディタ](shot:ja-dlg-gitignore)
```

- 名前は `<言語>-<場面>` です。言語は `ja` / `en`、場面は `screenshots.ps1` の `$scenes` の `Name` です。
  例: `ja-changes`、`en-dlg-largefiles`、`ja-history-light` (ライトテーマ)
- 紹介したい画面がまだなければ、`screenshots.ps1` の `$scenes` に 1 行足します。特別な状態 (ダイアログやメニューを開いたところ) は `--dialog <名前>` で撮れます (`MainWindow.TakeScreenshotAndExitAsync`)。
- 画像は毎回リリースのビルドで撮り直すので、画面を変えても紹介文を直す必要はありません。リリースでは、紹介文で使っている画像だけを撮ります。

- 本文では**サムネイル** (幅 400 ピクセル。クリックで元の大きさ) で表示します。幅を変えるときは `shot:<名前>=<幅>` (例: `shot:ja-history=800`)、元の大きさのまま出すときは `shot:<名前>=full` と書きます。

`<!-- -->` のコメントは本文に出ません (書き方のメモなどに使えます)。

## 確認のしかた

- **PR**: UI checks の release-notes-preview ジョブが、まだリリースしていない紹介文 (タグのない `docs/release-notes/v*.md`) を撮った画像で組み立てます。
  - 画像の名前が間違っている (そのスクリーンショットがない) と失敗します。
  - 組み立てた本文と画像は、成果物 `release-notes-preview` にあります。
- **手元**: スクリーンショットを撮ってから組み立てます。`body.md` を VS Code などのプレビューで開くと、画像付きで見られます。

  ```powershell
  dotnet build tests\Edamichi.SelfTest -c Release
  .\tools\ci\screenshots.ps1 -Bin src\Edamichi\bin\Release\net8.0-windows -TestBin tests\Edamichi.SelfTest\bin\Release\net8.0-windows -Out artifacts\screenshots -Only ja-dlg-gitignore,en-dlg-gitignore
  .\tools\release-notes.ps1 -Notes docs\release-notes\v0.3.0.md -Shots artifacts\screenshots -Out artifacts\release-preview -Preview
  ```

## 書き方の例

```markdown
## 新しい機能

### .gitignore のエディタ
無視するファイルを一覧で編集できるようになりました。ローカル変更からファイルやフォルダをドロップして追加できます。

![.gitignore のエディタ](shot:ja-dlg-gitignore)

<details><summary>English</summary>

### .gitignore editor
Edit ignored files as a list. Drop files and folders from Local changes to add them.

![.gitignore editor](shot:en-dlg-gitignore)

</details>
```

英語は `<details><summary>English</summary> … </details>` で畳んで書きます。紹介文のどこに書いても、Release の本文では**一番上に移します** (畳んだまま)。
