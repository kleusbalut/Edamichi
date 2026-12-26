#!/bin/bash
# Linux・Mac 版の更新のテスト: 古い版と新しい版を作り、古い版を起動して、新しい版への更新 (確認・ダウンロード・入れ替え) ができるかを確かめる。
# 配布元は手元のフォルダ (EDAMICHI_UPDATE_SOURCE)。GitHub の Release には触らない
#
#   使い方: tools/ci/update-test.sh <古い版> <新しい版>     (終わると artifacts に新しい版が残る)
set -euo pipefail
cd "$(dirname "$0")/../.."
old="$1" new="$2"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

if [ "$(uname)" = Darwin ]; then
  out=artifacts/mac pack=tools/pack-mac.sh app="$work/Edamichi.app"
  run() { "$app/Contents/MacOS/Edamichi" "$@"; }
  install_old() { ditto "$out/Edamichi.app" "$app"; }
  check_app() { codesign --verify --deep --strict "$app"; }
else
  out=artifacts/linux-app pack=tools/pack-linux.sh app="$work/Edamichi.AppImage"
  run() { "$app" "$@"; }
  install_old() { cp "$out/Edamichi-$old-linux-x64.AppImage" "$app"; }
  check_app() { test -x "$app"; }
fi

bash "$pack" "$old"
install_old
cp -R "$out/feed" "$work/feed-old"
bash "$pack" "$new" "$work/feed-old"
ls "$out/feed/"*-delta.nupkg   # 差分の更新もできている

export EDAMICHI_UPDATE_SOURCE="$PWD/$out/feed"
echo "== 確認・ダウンロード・終了後の入れ替え"
run --update-selftest "$work/log.txt" --apply || { cat "$work/log.txt"; exit 1; }
cat "$work/log.txt"
grep -q "available=True current=$old" "$work/log.txt"
grep -q "update=$new" "$work/log.txt"
grep -q "apply=scheduled" "$work/log.txt"

for _ in $(seq 30); do
  sleep 1
  run --update-selftest "$work/after.txt" > /dev/null 2>&1 || true
  if grep -q "current=$new" "$work/after.txt" 2> /dev/null; then
    cat "$work/after.txt"
    check_app
    echo "OK: $old から $new に更新できました"
    exit 0
  fi
done
echo "NG: 更新されませんでした"
cat "$work/after.txt" || true
exit 1
