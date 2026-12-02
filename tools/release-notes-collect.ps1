# リリースの紹介文を集めて 1 つにする。できたものは tools/release-notes.ps1 に渡す (画像の置き換えなど)。
#
# 集めるもの:
#   1. 版ごとの紹介文 docs/release-notes/v<版>.md (あれば。-Version で渡す)。版の全体の説明など、先頭に置く
#   2. PR ごとの紹介文 docs/release-notes/next/*.md のうち、-Since から -Until までに足したもの (足した順)
#      版の番号は Release Please がリリースのときに決めるので、PR では版を書かずにここへ置く。
#      ファイルの先頭の <!-- 種類: feat | improve | fix --> で「新しい機能 / 改善 / 修正」の節に分ける (書かなければ feat)
#
# 英語の折りたたみ (<details><summary>English</summary> … </details>) は、それぞれから取り出して 1 つにまとめ、本文の一番上に置く。
# 紹介文が 1 つもなければ、何も書き出さない (-Out のファイルを作らない)。
#
# 使い方:
#   .\tools\release-notes-collect.ps1 -Since v0.10.0 -Until v0.11.0 -Version docs\release-notes\v0.11.0.md -Out artifacts\notes.md
param(
    [Parameter(Mandatory)] [string]$Since,
    [string]$Until = 'HEAD',
    [string]$Version,
    [Parameter(Mandatory)] [string]$Out
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$dir = 'docs/release-notes/next'

# 節の名前 (日本語・英語)。この順に並べる
$sections = [ordered]@{
    feat    = @('新しい機能', 'New features')
    improve = @('改善', 'Improvements')
    fix     = @('修正', 'Fixes')
}

function Read-Text([string]$path) {
    $t = [IO.File]::ReadAllText((Resolve-Path $path).Path)
    return $t.Replace("`r`n", "`n")
}

# 英語の折りたたみを取り出す: (日本語の部分, 英語の中身)
function Split-English([string]$text) {
    $m = [regex]::Match($text, '(?s)<details>\s*<summary>\s*English\s*</summary>(.*?)</details>[ \t]*\n?')
    if (-not $m.Success) { return @($text.Trim(), '') }
    return @($text.Remove($m.Index, $m.Length).Trim(), $m.Groups[1].Value.Trim())
}

# 範囲で足した PR ごとの紹介文 (足した順。あとで消したものは除く)
$files = @(git -c core.quotepath=false log --reverse --diff-filter=A --format= --name-only "$Since..$Until" -- $dir |
    Where-Object { $_ -and $_ -like '*.md' -and (Split-Path $_ -Leaf) -ne 'README.md' } | Select-Object -Unique |
    Where-Object { Test-Path $_ })
if ($LASTEXITCODE) { throw "$Since..$Until の履歴を読めませんでした (タグと履歴を取ってあるか確かめてください)" }

$ja = @{}; $en = @{}
foreach ($k in $sections.Keys) { $ja[$k] = [Collections.Generic.List[string]]::new(); $en[$k] = [Collections.Generic.List[string]]::new() }
foreach ($f in $files) {
    $text = Read-Text $f
    $kind = 'feat'
    $km = [regex]::Match($text, '<!--\s*種類\s*:\s*([a-z]+)\s*-->')
    if ($km.Success) {
        $kind = $km.Groups[1].Value
        if (-not $sections.Contains($kind)) { throw "$f の種類 '$kind' は feat / improve / fix のどれかにしてください" }
    }
    $parts = Split-English $text
    if ($parts[0]) { $ja[$kind].Add($parts[0]) }
    if ($parts[1]) { $en[$kind].Add($parts[1]) }
    Write-Host "紹介文: $f ($kind)"
}

$headJa = ''; $headEn = ''
if ($Version -and (Test-Path $Version)) {
    $parts = Split-English (Read-Text $Version)
    $headJa = $parts[0]; $headEn = $parts[1]
    Write-Host "版の紹介文: $Version"
}

function Join-Body([string]$head, $bySection, [int]$lang) {
    $blocks = [Collections.Generic.List[string]]::new()
    if ($head) { $blocks.Add($head) }
    foreach ($k in $sections.Keys) {
        if ($bySection[$k].Count -eq 0) { continue }
        $blocks.Add("## $($sections[$k][$lang])")
        foreach ($b in $bySection[$k]) { $blocks.Add($b) }
    }
    return ($blocks -join "`n`n").Trim()
}

$bodyJa = Join-Body $headJa $ja 0
$bodyEn = Join-Body $headEn $en 1
if (-not $bodyJa -and -not $bodyEn) { Write-Host "紹介文はありません ($Since..$Until)"; exit 0 }

$body = $bodyJa
if ($bodyEn) { $body = "<details><summary>English</summary>`n`n$bodyEn`n`n</details>`n`n$bodyJa" }
$outDir = Split-Path $Out
if ($outDir) { New-Item -ItemType Directory -Force $outDir | Out-Null }
[IO.File]::WriteAllText([IO.Path]::GetFullPath($Out, $PWD.Path), $body.Trim() + "`n", [Text.UTF8Encoding]::new($false))
Write-Host "紹介文をまとめました: $Out (PR ごと $($files.Count) 件)"
if ($env:GITHUB_STEP_SUMMARY) {
    "- 紹介文: PR ごと $($files.Count) 件$(if ($headJa -or $headEn) { ' と版の紹介文' })" | Out-File -Append -Encoding utf8 $env:GITHUB_STEP_SUMMARY
}
