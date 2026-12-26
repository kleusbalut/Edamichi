# pack-linux.sh と pack-mac.sh で共通の処理 (source で読み込む)

VPK="${VPK:-vpk}"

default_version() { sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props; }

# 前の版のパッケージを置く (差分の更新を作るため)。previous_release <チャンネル> <取得元> <置き場所> <これから作る版>
previous_release() {
  local channel="$1" from="$2" to="$3"
  [ -n "$from" ] || return 0
  if [ -d "$from" ]; then
    cp "$from"/* "$to/"
    return 0
  fi
  local token=()
  if [ -n "${GITHUB_TOKEN:-}" ]; then token=(--token "$GITHUB_TOKEN"); fi
  # ${token[@]+…}: macOS の bash 3.2 は、空の配列を set -u でエラーにする
  "$VPK" download github --repoUrl "$from" --channel "$channel" -o "$to" ${token[@]+"${token[@]}"} \
    || echo "前の版を取得できませんでした (最初のリリースなど)。差分なしで作ります"
  rm -f "$to"/*-"$4"-*.nupkg   # リリースのジョブをやり直したときは、いまの版が取れる (同じ版からは差分を作れない)
}

# Release に添付するもの: この版のパッケージと一覧 (前の版のパッケージは、前の Release にある)。collect_feed <版> <vpk の出力> <置き場所>
collect_feed() {
  local version="$1" from="$2" to="$3" f name
  for f in "$from"/*; do
    name="$(basename "$f")"
    case "$name" in
      *"-$version-"*.nupkg | releases.*.json | assets.*.json | RELEASES*) cp "$f" "$to/" ;;
    esac
  done
  ls "$to"/*-full.nupkg "$to"/releases.*.json > /dev/null   # なければ止める
}
