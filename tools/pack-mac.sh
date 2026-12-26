#!/bin/bash
# macOS 版 (Apple Silicon) のアプリ (Edamichi.app) と、それを入れた zip を作る。macOS で実行する (codesign・ditto を使う)
#
#   使い方: tools/pack-mac.sh [版] [前の版の取得元]     (版の省略時は Directory.Build.props の Version。取得元は pack-linux.sh と同じ)
#   出力:   artifacts/mac/Edamichi.app
#           artifacts/mac/Edamichi-<版>-macos-arm64.zip
#           artifacts/mac/feed/ … アプリ内の更新 (Velopack) が読むパッケージ。Release にそのまま添付する (名前を変えないこと)
#
# vpk (dotnet tool install -g vpk --version 1.2.161。別の場所なら環境変数 VPK) があれば、アプリの中から更新できる版を作る。
# なければ、更新の機能が働かないアプリと zip だけを作る (手元で試すとき)
#
# 署名は ad-hoc (Apple Silicon では署名のない実行ファイルは動かないため)。公証はしていないので、
# ダウンロードした人は初回だけ「プライバシーとセキュリティ」で開くのを許可する (docs/DEVELOPMENT.md)
set -euo pipefail
cd "$(dirname "$0")/.."
source tools/pack-feed.sh

version="${1:-$(default_version)}"
out=artifacts/mac
app="$out/Edamichi.app"
rm -rf "$out"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

# 1 つの実行ファイルにまとめる (Contents/MacOS に署名できない dll や json を置かないため。残るのは実行ファイルと .dylib だけ)
dotnet publish src/Edamichi.Linux -c Release -r osx-arm64 --self-contained true -o "$out/publish" -nologo \
  "-p:Version=$version" -p:PublishSingleFile=true -p:DebugType=none \
  -p:PublishDocumentationFiles=false -p:PublishReferencesDocumentationFiles=false
cp "$out/publish/Edamichi.Linux" "$app/Contents/MacOS/Edamichi"
cp "$out/publish/"*.dylib "$app/Contents/MacOS/"
rm -rf "$out/publish"
cp src/Edamichi/Assets/Edamichi.icns "$app/Contents/Resources/"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>io.github.kleusbalut.edamichi</string>
  <key>CFBundleName</key><string>Edamichi</string>
  <key>CFBundleDisplayName</key><string>Edamichi</string>
  <key>CFBundleExecutable</key><string>Edamichi</string>
  <key>CFBundleIconFile</key><string>Edamichi</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>CFBundleDevelopmentRegion</key><string>ja</string>
  <key>CFBundleLocalizations</key><array><string>ja</string><string>en</string></array>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.developer-tools</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>CFBundleDocumentTypes</key>
  <array>
    <dict>
      <key>CFBundleTypeName</key><string>Folder</string>
      <key>CFBundleTypeRole</key><string>Viewer</string>
      <key>LSHandlerRank</key><string>Alternate</string>
      <key>LSItemContentTypes</key><array><string>public.folder</string></array>
    </dict>
  </array>
</dict>
</plist>
PLIST
plutil -lint "$app/Contents/Info.plist"

chmod +x "$app/Contents/MacOS/Edamichi"
codesign --force --sign - "$app/Contents/MacOS/"*.dylib
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"

zip="$out/Edamichi-$version-macos-arm64.zip"
if ! command -v "$VPK" > /dev/null; then
  ditto -c -k --keepParent "$app" "$zip"
  echo "$zip (vpk がないので、更新の機能は働きません)"
  exit 0
fi

# vpk は .app に更新用のプログラム (UpdateMac) と版の情報を入れるので、入れたあとに署名し直す (- は ad-hoc)
mkdir -p "$out/releases" "$out/feed"
previous_release osx "${2:-}" "$out/releases" "$version"
"$VPK" pack --packId Edamichi --packVersion "$version" --packDir "$app" --mainExe Edamichi \
  --packTitle Edamichi --packAuthors kleusbalut --icon src/Edamichi/Assets/Edamichi.icns \
  --channel osx --runtime osx-arm64 --signAppIdentity - --noInst --outputDir "$out/releases"
cp "$out/releases/"*-Portable.zip "$zip"
collect_feed "$version" "$out/releases" "$out/feed"
rm -rf "$out/releases" "$app"

# 配布する zip の中身を確かめる: 署名が正しく、更新の機能が入っている
ditto -x -k "$zip" "$out"
codesign --verify --deep --strict "$app"
test -x "$app/Contents/MacOS/UpdateMac"
ls -l "$out" "$out/feed"
