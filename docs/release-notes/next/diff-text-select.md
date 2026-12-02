<!-- 種類: improve -->
<!-- #72 の紹介文。書き方は docs/release-notes/README.md -->
### ドラッグで文字列を選んでコピー
差分とファイルの表示で、テキストエディタのようにドラッグして文字単位で選べるようになりました。複数行にまたがって選べ、一覧の外までドラッグすると自動でスクロールします。Ctrl+C か、右クリックの「選択した文字列をコピー」でコピーします。
- クリックだけなら、これまでどおり行の選択です (行単位のステージもそのまま)
- 左右表示では、ドラッグを始めた側 (変更前 / 変更後) だけを選びます

![差分の文字列の選択](shot:ja-changes-select-text)

### .gitignore の見出しを複数行で
.gitignore のエディタで、続けて書いた `#` の行を 1 つの見出しとしてまとめて表示します。見出しの編集と追加は複数行の入力欄で行い、1 行ずつが `#` の行になります。「上へ」「下へ」も見出しをまとめて動かします。

![見出しの編集](shot:ja-dlg-gitignore-heading-edit)

<details><summary>English</summary>

### Select and copy text by dragging
In diffs and the file view, drag to select text character by character, as in a text editor. Selections can span lines, and the view scrolls when you drag past its edge. Copy with Ctrl+C or "Copy selected text" in the context menu.
- A plain click still selects lines, so line staging works as before
- In split view, only the side where you started dragging (before / after) is selected

![Selecting text in a diff](shot:en-changes-select-text)

### Multi-line headings in .gitignore
The .gitignore editor shows consecutive `#` lines as one heading. Edit or add a heading in a multi-line box; each line becomes a `#` line. Up and Down move the whole heading.

![Editing a heading](shot:en-dlg-gitignore-heading-edit)

</details>
