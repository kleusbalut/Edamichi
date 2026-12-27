# Linux 版・Mac 版の配布物を、もうある Release に添付し、本文のダウンロードの欄に行を足す (release.yml の attach ジョブ)
#
# $Dir の中: linux/ と macos/ (それぞれ pack-linux.sh・pack-mac.sh の出力: 配布物 1 つと feed/)。片方だけでもよい
# 試すとき: -BodyIn <いまの本文のファイル> -BodyOut <書き出すファイル> を付けると、GitHub には触らず、本文だけを作る
param(
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Dir,
    [string]$BodyIn,
    [string]$BodyOut
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)   # gh の出力 (Release の本文) を UTF-8 で読む

$kinds = @(
    @{ Folder = 'linux'; Filter = '*.AppImage'; Label = 'Linux (x64、試験的) / Linux (x64, experimental)'
       Note = @('> Linux: 実行の権限を付けてから起動します (`chmod +x Edamichi-*.AppImage`)。', '>', '> Linux: make it executable first (`chmod +x Edamichi-*.AppImage`).') }
    @{ Folder = 'macos'; Filter = '*-macos-*.zip'; Label = 'Mac (Apple Silicon、試験的) / Mac (Apple Silicon, experimental)'
       Note = @('> Mac: 取り出した Edamichi.app を「アプリケーション」フォルダに移してから開きます。初回は止められるので、「システム設定」→「プライバシーとセキュリティ」→「このまま開く」で許可します。', '>',
                '> Mac: move Edamichi.app to the Applications folder, then open it. macOS blocks it the first time; allow it in System Settings → Privacy & Security → Open Anyway.') }
)
$rows = @(); $notes = @(); $packages = @(); $index = @()
foreach ($k in $kinds) {
    $folder = Join-Path $Dir $k.Folder
    $app = Get-ChildItem $folder -Filter $k.Filter -File -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $app) { Write-Warning "$($k.Folder) の配布物がありません (この版では添付しません)"; continue }
    $url = "https://github.com/$Repo/releases/download/$Tag/$($app.Name)"
    $rows += "| $($k.Label) | [$($app.Name)]($url) | $('{0:N1} MB' -f ($app.Length / 1MB)) |"
    if ($notes) { $notes += '>' }
    $notes += $k.Note
    $feed = @(Get-ChildItem (Join-Path $folder 'feed') -File)
    $packages += $app.FullName
    $packages += $feed | Where-Object Extension -eq '.nupkg' | ForEach-Object FullName
    $index += $feed | Where-Object Extension -ne '.nupkg' | ForEach-Object FullName
}
if (-not $rows) { Write-Warning '添付するものがありません'; exit 0 }

if (-not $BodyIn) {
    # アプリが読む一覧 (releases.*.json など) は、パッケージを送り終えてから最後に送る (理由は release.yml の Create release)
    gh release upload $Tag @packages --repo $Repo --clobber
    if ($LASTEXITCODE) { throw '配布物を Release に添付できませんでした' }
    gh release upload $Tag @index --repo $Repo --clobber
    if ($LASTEXITCODE) { throw '更新の一覧を Release に添付できませんでした' }
    $body = (gh release view $Tag --repo $Repo --json body --jq '.body') -join "`n"
    if ($LASTEXITCODE) { throw 'Release の本文を読めませんでした' }
} else { $body = [IO.File]::ReadAllText((Resolve-Path $BodyIn).Path) }
$body = $body -replace "`r`n", "`n"

# ダウンロードの表のポータブル版の行の下に足す。ジョブをやり直したときに二重に足さない
$rows = @($rows | Where-Object { -not $body.Contains(($_ -split '\]\(')[1].Split(')')[0]) })
if ($rows) {
    $portable = [regex]::Match($body, '(?m)^\| Windows \(x64\) ポータブル版 / Windows \(x64\) portable \|.*$')
    if (-not $portable.Success) { throw 'Release の本文にダウンロードの表がありません' }
    $body = $body.Insert($portable.Index + $portable.Length, "`n" + ($rows -join "`n"))
    # 表の下の注意書き (> [!NOTE] …) の最後に続ける
    $note = [regex]::Match($body, '(?m)^> \[!NOTE\]\n(?:>.*(?:\n|$))+')
    if ($note.Success) { $body = $body.Insert($note.Index + $note.Value.TrimEnd("`n").Length, "`n>`n" + ($notes -join "`n")) }
}
$file = if ($BodyOut) { $BodyOut } else { Join-Path ([IO.Path]::GetTempPath()) 'release-body.md' }
[IO.File]::WriteAllText($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($file), $body.Trim() + "`n", [Text.UTF8Encoding]::new($false))
if (-not $BodyIn) {
    gh release edit $Tag --repo $Repo --notes-file $file
    if ($LASTEXITCODE) { throw 'Release の本文を更新できませんでした' }
}
Write-Host "添付: $(($packages + $index | ForEach-Object { Split-Path $_ -Leaf }) -join ', ')"
