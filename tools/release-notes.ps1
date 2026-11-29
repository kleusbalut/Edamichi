# リリースの紹介文 (docs/release-notes/v<版>.md) から、GitHub の Release の本文と添付するスクリーンショットを作る。
#
# 紹介文の中の画像は、スクリーンショット (tools/ci/screenshots.ps1 が撮るもの) の名前で書く:
#   ![.gitignore のエディタ](shot:ja-dlg-gitignore)
# リリースでは、使っている画像だけを Release に添付し (screenshot-<名前>.png)、shot:<名前> をその URL に置き換える。
# 画像はリリースしたビルドで撮ったものになる (古い画面が残らない)。
#
# 使い方:
#   リリース (release.yml):  .\tools\release-notes.ps1 -Notes docs\release-notes\v0.3.0.md -Shots artifacts\screenshots -Out artifacts\release -Repo owner/name -Tag v0.3.0
#   確認 (PR・手元):         .\tools\release-notes.ps1 -Notes docs\release-notes\v0.3.0.md -Shots artifacts\screenshots -Out artifacts\release-preview -Preview
#     -Preview では画像を本文の横に置いて相対パスで参照する (VS Code などのプレビューでそのまま見られる)
#
# 出力 (-Out): body.md (本文) と screenshot-<名前>.png (添付する画像)。
# 失敗の条件: 紹介文で使っている画像の名前のスクリーンショットがない (撮っていない・名前の間違い)。
param(
    [Parameter(Mandatory)] [string]$Notes,
    [Parameter(Mandatory)] [string]$Shots,
    [Parameter(Mandatory)] [string]$Out,
    [string]$Repo,
    [string]$Tag,
    [switch]$Preview
)
$ErrorActionPreference = 'Stop'
if (-not $Preview -and (-not $Repo -or -not $Tag)) { throw '-Repo と -Tag を指定してください (確認だけなら -Preview)' }

$text = [IO.File]::ReadAllText((Resolve-Path $Notes).Path)
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
New-Item -ItemType Directory -Force $Out | Out-Null

# 書き方の説明などのコメント (<!-- -->) は本文に出さない
$text = [regex]::Replace($text, '(?s)<!--.*?-->\r?\n?', '')

$missing = [Collections.Generic.List[string]]::new()
$used = [Collections.Generic.List[string]]::new()
$body = [regex]::Replace($text, '\(shot:([A-Za-z0-9_.\-]+)\)', {
    param($m)
    $name = $m.Groups[1].Value
    $src = Join-Path $Shots "$name.png"
    if (-not (Test-Path $src)) { $missing.Add($name); return $m.Value }
    $asset = "screenshot-$name.png"
    if (-not $used.Contains($name)) {
        $used.Add($name)
        Copy-Item $src (Join-Path $Out $asset)
    }
    if ($Preview) { return "($asset)" }
    return "(https://github.com/$Repo/releases/download/$Tag/$asset)"
})

if ($missing.Count) {
    $list = ($missing | Select-Object -Unique) -join ', '
    $msg = "スクリーンショットがありません: $list (tools/ci/screenshots.ps1 で撮る名前を確かめてください)"
    if ($env:GITHUB_STEP_SUMMARY) { "- **$msg**" | Out-File -Append -Encoding utf8 $env:GITHUB_STEP_SUMMARY }
    throw $msg
}

[IO.File]::WriteAllText((Join-Path $Out 'body.md'), $body.Trim() + "`n", [Text.UTF8Encoding]::new($false))
Write-Host "本文: $(Join-Path $Out 'body.md') / 画像: $($used.Count) 枚"
if ($env:GITHUB_STEP_SUMMARY) {
    "- 紹介文 $($Notes): 画像 $($used.Count) 枚 ($($used -join ', '))" | Out-File -Append -Encoding utf8 $env:GITHUB_STEP_SUMMARY
}
