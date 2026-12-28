#!/usr/bin/env bash
# 紹介文の抜けを調べる。英語の説明は紹介文 (docs/release-notes/next/*.md) からしか作られないので、
# 紹介文のない変更は、Release の英語の欄に載らない (変更履歴は PR のタイトルのまま = 日本語)。
#
# <前のタグ> のあとに main に入った feat / fix / improve / perf のうち、英語つきの紹介文がないものを並べ、あれば 1 で終わる。
# 紹介文があるとみなすもの:
#   - その変更のコミットで足した紹介文
#   - あとから足した紹介文で、<!-- PR: #119, #122 --> のように PR の番号を書いたもの
#
# 使い方: bash tools/ci/release-notes-check.sh v0.14.1 [HEAD]
set -euo pipefail
since=${1:?前のタグを渡してください}
until=${2:-HEAD}
dir=docs/release-notes/next

git rev-parse -q --verify "$since^{commit}" >/dev/null || { echo "$since がありません (タグと履歴を取ってあるか確かめてください)" >&2; exit 2; }
git rev-parse -q --verify "$until^{commit}" >/dev/null || { echo "$until がありません" >&2; exit 2; }

# <範囲かコミット> で足した紹介文のうち、いまもあって英語の折りたたみを含むものの中身
english_notes() {
  local f text
  while IFS= read -r f; do
    [[ $f == *.md && $f != */README.md ]] || continue
    text=$(git show "$until:$f" 2>/dev/null) || continue
    [[ $text =~ \<summary\>[[:space:]]*English[[:space:]]*\</summary\> ]] && printf '%s\n' "$text"
  done < <(git -c core.quotepath=false log -m --first-parent --diff-filter=A --format= --name-only "$@" -- "$dir")
  return 0
}

# あとから足した紹介文に書いた PR の番号
covered=" $(english_notes "$since..$until" | { grep -oE '<!-- *PR *:[^>]*-->' || true; } | { grep -oE '#[0-9]+' || true; } | tr '\n' ' ')"

missing=()
while IFS=$'\t' read -r sha subject; do
  [[ $subject =~ ^(feat|fix|improve|perf)(\([^\)]*\))?!?: ]] || continue
  [[ -n $(english_notes "$sha^..$sha") ]] && continue
  if [[ $subject =~ \((#[0-9]+)\)$ && $covered == *" ${BASH_REMATCH[1]} "* ]]; then continue; fi
  missing+=("$subject")
done < <(git log --first-parent --reverse --format='%H%x09%s' "$since..$until")

if [[ ${#missing[@]} -eq 0 ]]; then echo "英語の紹介文の抜けはありません ($since..$until)"; exit 0; fi

report="英語の紹介文がない変更が ${#missing[@]} 件あります。このままリリースすると、Release の英語の欄に載りません。"
echo "::error title=英語の紹介文がありません::$report"
printf -- '- %s\n' "${missing[@]}"
echo "足し方: docs/release-notes/README.md の「あとから足すとき」"
if [[ -n ${GITHUB_STEP_SUMMARY:-} ]]; then
  { echo "$report"; echo; printf -- '- %s\n' "${missing[@]}"; echo; echo '足し方: `docs/release-notes/README.md` の「あとから足すとき」'; } >> "$GITHUB_STEP_SUMMARY"
fi
exit 1
