# Edamichi を dist\ に発行する (.NET 10 デスクトップランタイムが必要な軽量版)
param(
    [switch]$SelfContained,  # ランタイム同梱版を作る (サイズは大きくなる)
    [string]$Out = 'dist',   # 出力先 (起動中の dist\Edamichi.exe は上書きできないので、そのときは別名に)
    [string]$Version         # 版 (例: 0.2.0。省略時はリポジトリのルートの Directory.Build.props の Version)
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent  # リポジトリのルート (このスクリプトは tools\ にある)
Set-Location $root

$out = Join-Path $root $Out
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

$args = @('publish', 'src\Edamichi\Edamichi.csproj', '-c', 'Release', '-r', 'win-x64', '-o', $out, '-nologo',
          '-p:PublishSingleFile=true', '-p:DebugType=none')
if ($Version) { $args += "-p:Version=$Version" }
if ($SelfContained) {
    $args += @('--self-contained', 'true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true')
} else {
    $args += @('--self-contained', 'false')
}
dotnet @args
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

Get-ChildItem $out | Select-Object Name, @{ n = 'KB'; e = { [math]::Round($_.Length / 1KB) } }
Write-Host "`n出力: $out\Edamichi.exe"
