# 配布物を作る (Windows): Velopack の更新用のパッケージと、インストール先を選べるインストーラ (Inno Setup)
#
#   1. Edamichi を発行する (ランタイム同梱。1 つの exe にまとめず、更新の差分を小さくする)
#   2. vpk pack: 更新用のパッケージ (.nupkg と releases.win.json)・Velopack の Setup.exe・ポータブル版の zip
#   3. ISCC: Velopack の Setup.exe を包んだ、インストール先を選べるインストーラ (installer/Edamichi.iss)
#
# 出力 ($Out):
#   Edamichi-<版>-Setup.exe                 … インストーラ (配布の本体)
#   Edamichi-<版>-win-x64-portable.zip      … ポータブル版 (展開して使う。これも更新できる)
#   feed/                                   … 更新の配布物 (Release にそのまま添付する: *.nupkg・releases.win.json など)
#
# 必要なもの: vpk (dotnet tool install -g vpk)、Inno Setup 6 (ISCC.exe)
param(
    [string]$Version,                         # 版 (例: 0.5.0。省略時は Directory.Build.props の Version)
    [string]$Out = 'artifacts\installer',
    [string]$Vpk = 'vpk',                     # vpk のパス
    [string]$Iscc,                            # ISCC.exe のパス (省略時は PATH と既定のインストール先から探す)
    [string]$PreviousFrom,                    # 前の版の取得元 (差分の更新を作るため)。GitHub のリポジトリの URL か、前の feed のフォルダ
    [string]$Token,                           # 前の版を GitHub から取得するときのトークン (CI。API の回数制限を避ける)
    [switch]$SkipInstaller                    # インストーラ (Inno Setup) を作らない
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

if (-not $Version) { $Version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version }
$out = Join-Path $root $Out
$work = Join-Path $root 'artifacts\pack'
$publish = Join-Path $work 'publish'
$releases = Join-Path $work 'releases'
foreach ($d in $out, $work) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
New-Item -ItemType Directory -Force $out, $releases | Out-Null

Write-Host "== 発行 ($Version)"
dotnet publish src\Edamichi\Edamichi.csproj -c Release -r win-x64 --self-contained true -o $publish -nologo `
    "-p:Version=$Version" -p:DebugType=none -p:PublishReferencesDocumentationFiles=false
if ($LASTEXITCODE) { throw 'publish failed' }
Copy-Item README.md, README.en.md, LICENSE $publish

if ($PreviousFrom) {
    Write-Host "== 前の版を取得 (差分の更新のため): $PreviousFrom"
    if (Test-Path $PreviousFrom) { Copy-Item (Join-Path $PreviousFrom '*') $releases }
    else {
        $tokenArgs = if ($Token) { @('--token', $Token) } else { @() }
        & $Vpk download github --repoUrl $PreviousFrom --channel win -o $releases @tokenArgs
        if ($LASTEXITCODE) { Write-Warning '前の版を取得できませんでした (最初のリリースなど)。差分なしで作ります'; $global:LASTEXITCODE = 0 }
        # リリースのジョブをやり直したときは、いまの版が取れる。残っていると vpk pack が「同じ版がある」と止まる
        Remove-Item (Join-Path $releases "*-$Version-*.nupkg")
    }
}

Write-Host '== vpk pack'
& $Vpk pack --packId Edamichi --packVersion $Version --packDir $publish --mainExe Edamichi.exe `
    --packTitle Edamichi --packAuthors kleusbalut --icon src\Edamichi\Assets\Edamichi.ico `
    --channel win --runtime win-x64 --outputDir $releases
if ($LASTEXITCODE) { throw 'vpk pack failed' }

$setup = Get-ChildItem $releases -Filter '*-Setup.exe' | Select-Object -First 1
$portable = Get-ChildItem $releases -Filter '*-Portable.zip' | Select-Object -First 1
if (-not $setup -or -not $portable) { throw "vpk pack の出力が見つかりません: $releases" }

# 更新の配布物 (この版のパッケージと一覧。前の版のフル パッケージは前の Release にあるので入れない)
$feed = Join-Path $out 'feed'
New-Item -ItemType Directory -Force $feed | Out-Null
Get-ChildItem $releases -File | Where-Object {
    ($_.Name -like "*-$Version-*.nupkg") -or ($_.Name -notlike '*.nupkg' -and $_.Name -notlike '*-Setup.exe' -and $_.Name -notlike '*-Portable.zip')
} | Copy-Item -Destination $feed
Copy-Item $portable.FullName (Join-Path $out "Edamichi-$Version-win-x64-portable.zip")

if (-not $SkipInstaller) {
    if (-not $Iscc) {
        $Iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source
        if (-not $Iscc) {
            $Iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
                Where-Object { Test-Path $_ } | Select-Object -First 1
        }
    }
    if (-not $Iscc) { throw 'ISCC.exe (Inno Setup 6) が見つかりません。-Iscc で指定するか、-SkipInstaller を付けてください' }
    Write-Host '== Inno Setup'
    & $Iscc /Qp "/DAppVersion=$Version" "/DVelopackSetup=$($setup.FullName)" "/DOutputDir=$out" `
        "/DIconFile=$(Join-Path $root 'src\Edamichi\Assets\Edamichi.ico')" installer\Edamichi.iss
    if ($LASTEXITCODE) { throw 'ISCC failed' }
}

Get-ChildItem $out -Recurse -File | Select-Object @{ n = 'File'; e = { $_.FullName.Substring($out.Length + 1) } }, @{ n = 'KB'; e = { [math]::Round($_.Length / 1KB) } }
