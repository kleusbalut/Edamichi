# PR で撮るスクリーンショットを決める (撮るのは、PR の本文と紹介文で使っている場面だけ)。
# 撮る名前 (<言語>-<場面>。例 ja-dlg-gitignore) を 1 行ずつ出す。ないときは何も出さない。
#
#   PR の本文:
#     `dlg-largepush` のようにバッククォートで書いた場面の名前 → ja-<場面> (`en-dlg-largepush` と書けば英語)
#     screenshots ブランチの画像 (pr-<番号>/ja-<場面>.png) と shot:<言語>-<場面> → その名前
#   紹介文:
#     まだリリースしていない紹介文 (tools/release-notes-collect.ps1 で -Since のあとに足したものを集めたもの) の shot:<言語>-<場面>
#
# 撮る場面にない名前は除く (紹介文の名前の間違いは、release-notes-preview で分かる)。
#
# 使い方:
#   .\tools\ci\screenshot-plan.ps1 -Body pr-body.md -Since v0.10.0
param(
    [string]$Body,              # PR の本文を書いたファイル (なければ本文からは選ばない)
    [string]$Since,             # 紹介文を集める範囲の始まり (最新のタグ。なければ紹介文からは選ばない)
    [string]$Until = 'HEAD',
    [string]$Version            # まだタグのない版の紹介文 docs/release-notes/v<版>.md (あれば)
)
$ErrorActionPreference = 'Stop'
$scenes = @(& "$PSScriptRoot/screenshots.ps1" -ListScenes)
$all = foreach ($l in 'ja', 'en') { foreach ($s in $scenes) { "$l-$s" } }
$names = [Collections.Generic.List[string]]::new()

if ($Body -and (Test-Path $Body)) {
    $text = [IO.File]::ReadAllText((Resolve-Path $Body).Path)
    foreach ($m in [regex]::Matches($text, 'pr-\d+/((?:ja|en)-[A-Za-z0-9_.\-]+?)\.png')) { $names.Add($m.Groups[1].Value) }
    foreach ($m in [regex]::Matches($text, 'shot:((?:ja|en)-[A-Za-z0-9_.\-]+?)(?:=(?:\d+|full))?\)')) { $names.Add($m.Groups[1].Value) }
    foreach ($m in [regex]::Matches($text, '`(?:(ja|en)-)?([a-z0-9]+(?:-[a-z0-9]+)*)`')) {
        $lang = if ($m.Groups[1].Success) { $m.Groups[1].Value } else { 'ja' }
        if ($scenes -contains $m.Groups[2].Value) { $names.Add("$lang-$($m.Groups[2].Value)") }
    }
}

if ($Since) {
    $notes = Join-Path ([IO.Path]::GetTempPath()) "edamichi-plan-notes-$PID.md"
    if (Test-Path $notes) { Remove-Item $notes }
    & "$PSScriptRoot/../release-notes-collect.ps1" -Since $Since -Until $Until -Version "$Version" -Out $notes | Out-Host
    if (Test-Path $notes) {
        $text = [IO.File]::ReadAllText($notes)
        foreach ($m in [regex]::Matches($text, 'shot:([A-Za-z0-9_.\-]+?)(?:=(?:\d+|full))?\)')) { $names.Add($m.Groups[1].Value) }
        Remove-Item $notes
    }
}

$unknown = @($names | Where-Object { $all -notcontains $_ } | Select-Object -Unique)
if ($unknown) { Write-Warning "撮る場面にない名前は除きます: $($unknown -join ', ')" }
$names | Where-Object { $all -contains $_ } | Select-Object -Unique | Sort-Object
