#!/bin/bash
# macOS 版 (Apple Silicon) のアプリ (Edamichi.app) と、それを入れた zip を作る。macOS で実行する (codesign・ditto を使う)
#
#   使い方: tools/pack-mac.sh [版]     (省略時は Directory.Build.props の Version)
#   出力:   artifacts/mac/Edamichi.app
#           artifacts/mac/Edamichi-<版>-macos-arm64.zip
#
# 署名は ad-hoc (Apple Silicon では署名のない実行ファイルは動かないため)。公証はしていないので、
# ダウンロードした人は初回だけ「プライバシーとセキュリティ」で開くのを許可する (docs/DEVELOPMENT.md)
set -euo pipefail
cd "$(dirname "$0")/.."

version="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)}"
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

ditto -c -k --keepParent "$app" "$out/Edamichi-$version-macos-arm64.zip"
echo "$out/Edamichi-$version-macos-arm64.zip"
