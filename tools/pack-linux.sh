#!/bin/bash
# Linux 版 (x64) の AppImage と、アプリ内の更新 (Velopack) が読むパッケージを作る。Linux のほか、Windows の Git Bash でも動く
#
#   使い方: tools/pack-linux.sh [版] [前の版の取得元]
#           版: 省略時は Directory.Build.props の Version
#           前の版の取得元: 差分の更新を作るため。GitHub のリポジトリの URL か、前の feed のフォルダ (省略すると差分なし)
#   出力:   artifacts/linux-app/Edamichi-<版>-linux-x64.AppImage
#           artifacts/linux-app/feed/ … Release にそのまま添付する (名前を変えないこと)
#
# 必要なもの: .NET 10 SDK、vpk (dotnet tool install -g vpk --version 1.2.161。別の場所なら環境変数 VPK)
# GITHUB_TOKEN があれば、前の版を GitHub から取るときに使う (API の回数制限を避ける)
set -euo pipefail
cd "$(dirname "$0")/.."
source tools/pack-feed.sh

version="${1:-$(default_version)}"
out=artifacts/linux-app
rm -rf "$out"
mkdir -p "$out/releases" "$out/feed"

dotnet publish src/Edamichi.Linux -c Release -r linux-x64 --self-contained true -o "$out/publish" -nologo \
  "-p:Version=$version" -p:DebugType=none -p:PublishDocumentationFiles=false -p:PublishReferencesDocumentationFiles=false
cp README.md README.en.md LICENSE "$out/publish/"

previous_release linux "${2:-}" "$out/releases" "$version"
"$VPK" "[linux]" pack --packId Edamichi --packVersion "$version" --packDir "$out/publish" --mainExe Edamichi.Linux \
  --packTitle Edamichi --packAuthors kleusbalut --icon src/Edamichi/Assets/Edamichi.png --categories "Development;RevisionControl" \
  --channel linux --runtime linux-x64 --outputDir "$out/releases"

app="$out/Edamichi-$version-linux-x64.AppImage"
cp "$out/releases/"*.AppImage "$app"
chmod +x "$app"
collect_feed "$version" "$out/releases" "$out/feed"
rm -rf "$out/publish" "$out/releases"
ls -l "$out" "$out/feed"
