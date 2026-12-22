# screenshots ブランチ (生成物置き場)

PR の CI (`.github/workflows/ui.yml` の publish-screenshots) が撮ったスクリーンショットのうち、日本語・ダークの組を `pr-<PR 番号>/` に置くブランチです。

- 撮るのは、PR の本文 (`dlg-largepush` のようにバッククォートで書いた場面の名前・このブランチの画像) と、まだリリースしていない紹介文 (`shot:<名前>`) で使っている場面だけです。
- PR の本文には、変更した画面の画像をこのブランチのアドレス (`https://github.com/<owner>/<repo>/blob/screenshots/pr-<番号>/<名前>.png?raw=true`) で載せられます。
- リリースでは、対象の PR の本文で使っている画像を Release に添付し、本文の「画面の変更」に載せます (`.github/workflows/release.yml`)。
- CI が書き込むので、手で編集しないでください。リリース済みの PR のフォルダは、Release に画像を添付してあるので消してかまいません (PR の本文に画像を載せているものは残す)。
- 履歴は残しません。発行のたびに、いまの中身を 1 つのコミットにして上書きします (クローンを重くしないため)。

規約は main の `docs/RELEASING.md` にあります。
