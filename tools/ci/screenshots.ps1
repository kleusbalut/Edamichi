# デグレードの確認: 主な画面とダイアログを日本語 / 英語・ダーク / ライトで撮影する (CI と手元の両方で使う)。
# 失敗の条件: 撮影の時間切れ・画像ができない・error.log に新しいエラー・英語の訳がない文言
#
# 使い方 (リポジトリのルートで):
#   dotnet build Edamichi.sln -c Release
#   .\tools\ci\screenshots.ps1 -Bin src\Edamichi\bin\Release\net8.0-windows -TestBin tests\Edamichi.SelfTest\bin\Release\net8.0-windows -Out artifacts\screenshots
param(
    [Parameter(Mandatory)] [string]$Bin,       # Edamichi.exe のあるフォルダ
    [Parameter(Mandatory)] [string]$TestBin,   # Edamichi.SelfTest.exe のあるフォルダ (偽の GitHub API に使う)
    [string]$Out = 'artifacts\screenshots',
    [string]$Work = (Join-Path ([IO.Path]::GetTempPath()) 'Edamichi-screenshots')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$exe = (Resolve-Path (Join-Path $Bin 'Edamichi.exe')).Path
$selftest = (Resolve-Path (Join-Path $TestBin 'Edamichi.SelfTest.exe')).Path
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path $Work) { Remove-Item $Work -Recurse -Force }
New-Item -ItemType Directory -Force $Work, $Out | Out-Null

# 設定と error.log はこの作業フォルダに (本物の設定は使わない)
$settingsDir = Join-Path $Work 'settings'
$env:EDAMICHI_SETTINGS_DIR = $settingsDir

# ---- サンプルのリポジトリ (日本語 / 英語)。分岐の解決用に、main が分岐したコピーも作る
foreach ($lang in 'ja', 'en') {
    $path = Join-Path $Work "$lang\sample-app"
    if ($lang -eq 'en') { & (Join-Path $root 'tools\make-sample-repo.ps1') -Path $path -English | Out-Null }
    else { & (Join-Path $root 'tools\make-sample-repo.ps1') -Path $path | Out-Null }
    $div = Join-Path $Work "$lang\diverged"
    git clone -q $path $div 2>$null
    git -C $div remote set-url origin "$path.origin.git"
    git -C $div fetch -q origin
    git -C $div checkout -q -B main origin/main
    git -C $div reset -q --hard origin/main~1
    Set-Content (Join-Path $div 'local.txt') 'local'
    git -C $div add -A
    git -C $div -c user.name=Sample -c user.email=sample@example.com commit -q -m 'Local fix'
    git -C $div branch -q -u origin/main main
    # Git LFS の印・大きなファイルの確認・.gitignore のメニュー用: *.psd を LFS で管理するコピー
    $lfs = Join-Path $Work "$lang\lfs"
    git clone -q $path $lfs 2>$null
    git -C $lfs remote set-url origin "$path.origin.git"
    Set-Content (Join-Path $lfs '.gitattributes') '*.psd filter=lfs diff=lfs merge=lfs -text'
    New-Item -ItemType Directory -Force (Join-Path $lfs 'design') | Out-Null
    Set-Content (Join-Path $lfs 'design\logo.psd') 'psd'
    New-Item -ItemType Directory -Force (Join-Path $lfs 'build\out') | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $lfs 'build\out\app.pak'), [byte[]]::new(4096))
    [IO.File]::WriteAllBytes((Join-Path $lfs 'build\out\data.bin'), [byte[]]::new(2048))
    # 大きなファイルの確認用: GitHub の警告 (50 MB) と上限 (100 MB) を超えるファイル (中身は 0。大きさだけ決める)
    New-Item -ItemType Directory -Force (Join-Path $lfs 'assets') | Out-Null
    foreach ($big in @(@('assets\intro.mp4', 120MB), @('assets\bgm.wav', 64MB))) {
        $fs = [IO.File]::Create((Join-Path $lfs $big[0])); $fs.SetLength($big[1]); $fs.Dispose()
    }
}

# ---- 偽の GitHub API (日本語 / 英語のデータ)
$mockJa = Start-Process -FilePath $selftest -ArgumentList '--serve-mock', '18775' -WindowStyle Hidden -PassThru
$mockEn = Start-Process -FilePath $selftest -ArgumentList '--serve-mock', '18776', '--english' -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 3

$failed = [Collections.Generic.List[string]]::new()
function Shoot([string]$name, [string[]]$a) {
    $file = Join-Path $Out "$name.png"
    $p = Start-Process -FilePath $exe -ArgumentList (@('--screenshot', $file) + $a) -PassThru
    if (-not $p.WaitForExit(120000)) { Stop-Process -Id $p.Id -Force; $failed.Add("$name (時間切れ)"); return }
    if (-not (Test-Path $file)) { $failed.Add("$name (画像ができない)") }
}

try {
    foreach ($lang in 'ja', 'en') {
        $repo = Join-Path $Work "$lang\sample-app"
        $div = Join-Path $Work "$lang\diverged"
        $port = if ($lang -eq 'ja') { 18775 } else { 18776 }
        $G = @('--lang', $lang, '--github-api', "http://localhost:$port", '--github-repo', 'sample-org/sample-app')
        $env:EDAMICHI_LOC_MISSING = if ($lang -eq 'en') { Join-Path $Work 'missing-en.txt' } else { '' }
        Shoot "$lang-history" ($G + @($repo))
        Shoot "$lang-history-light" ($G + @('--theme', 'light', $repo))
        Shoot "$lang-history-3col" ($G + @('--layout', 'b', $repo))
        Shoot "$lang-changes" ($G + @('--view', 'changes', '--path-mode', 'tree', $repo))
        Shoot "$lang-changes-split" ($G + @('--view', 'changes', '--diff-side', '--select-lines', '2', $repo))
        Shoot "$lang-files" ($G + @('--view', 'files', '--browse-file', 'src/Views/LoginForm.cs', $repo))
        Shoot "$lang-pulls" ($G + @('--github-view', 'pulls:12', $repo))
        Shoot "$lang-issues" ($G + @('--github-view', 'issues:10', $repo))
        Shoot "$lang-quick" ($G + @('--quick', 'login', $repo))
        Shoot "$lang-search" ($G + @('--search', 'Hanako', $repo))
        Shoot "$lang-newtab" ($G + @('--new-tab', $repo))
        Shoot "$lang-dlg-settings-display" ($G + @('--dialog', 'settings', $repo))
        Shoot "$lang-dlg-settings-folders" ($G + @('--dialog', 'settings', '--settings-page', '1', $repo))
        Shoot "$lang-dlg-settings-tools" ($G + @('--dialog', 'settings', '--settings-page', '6', $repo))
        Shoot "$lang-dlg-pull" ($G + @('--dialog', 'pull', $div))
        Shoot "$lang-dlg-push" ($G + @('--dialog', 'push', $repo))
        Shoot "$lang-dlg-merge" ($G + @('--dialog', 'merge:main', $repo))
        Shoot "$lang-dlg-rebase" ($G + @('--dialog', 'rebase:origin/main', $repo))
        Shoot "$lang-dlg-undo" ($G + @('--dialog', 'undo:5', $repo))
        Shoot "$lang-dlg-diverge" ($G + @('--dialog', 'diverge', $div))
        Shoot "$lang-dlg-remotes" ($G + @('--dialog', 'remotes', $repo))
        Shoot "$lang-dlg-pathmenu" ($G + @('--dialog', 'pathmenu', '--path-mode', 'tree', $repo))
        Shoot "$lang-dlg-branchmenu" ($G + @('--dialog', 'branchmenu:main', $repo))
        Shoot "$lang-dlg-newpr" ($G + @('--dialog', 'newpr', $repo))
        Shoot "$lang-dlg-review" ($G + @('--dialog', 'review:12', $repo))
        Shoot "$lang-dlg-accounts" ($G + @('--dialog', 'accounts', $repo))
        Shoot "$lang-dlg-notifications" ($G + @('--dialog', 'notifications', $repo))
        $lfs = Join-Path $Work "$lang\lfs"
        Shoot "$lang-changes-lfs" ($G + @('--view', 'changes', '--path-mode', 'tree', $lfs))
        # 大きなファイルの確認 (すべてステージしたとき。50 MB 以上: assets/intro.mp4 120 MB・assets/bgm.wav 64 MB)
        Shoot "$lang-dlg-largefiles" ($G + @('--dialog', "largefiles:$(50MB)", $lfs))
        # .gitignore に追加 ▸ (build/out のフォルダの行を選んだとき / ファイル 2 つを選んだとき)
        Shoot "$lang-dlg-ignoremenu-folder" ($G + @('--dialog', 'ignoremenu:build/out/', '--path-mode', 'tree', $lfs))
        Shoot "$lang-dlg-ignoremenu-files" ($G + @('--dialog', 'ignoremenu:build/out/app.pak|build/out/data.bin', $lfs))
        # .gitignore のエディタ (build/out をドロップしたところ) と、適用せずに閉じるときの確認
        Shoot "$lang-dlg-gitignore" ($G + @('--dialog', 'gitignore', $lfs))
        Shoot "$lang-dlg-gitignore-unsaved" ($G + @('--dialog', 'gitignore-unsaved', $lfs))
    }
}
finally {
    Stop-Process -Id $mockJa.Id, $mockEn.Id -Force -ErrorAction SilentlyContinue
    Remove-Item Env:EDAMICHI_LOC_MISSING, Env:EDAMICHI_SETTINGS_DIR -ErrorAction SilentlyContinue
}

# ---- 結果
$count = (Get-ChildItem $Out -Filter *.png).Count
Write-Host "撮影: $count 枚 → $Out"
$errorLog = Join-Path $settingsDir 'error.log'
$errors = if (Test-Path $errorLog) { Get-Content $errorLog -Raw } else { '' }
$missingFile = Join-Path $Work 'missing-en.txt'
$missing = if (Test-Path $missingFile) { @(Get-Content $missingFile -Encoding UTF8 | Where-Object { $_.Trim() }) } else { @() }

$summary = @("## スクリーンショットの確認", "", "- 撮影: $count 枚 (成果物の screenshots に保存)")
if ($failed.Count) { $summary += "- **失敗**: " + ($failed -join ', ') }
if ($errors) { $summary += '- **error.log にエラー**:'; $summary += '```'; $summary += $errors.Trim(); $summary += '```' }
if ($missing.Count) { $summary += "- **英語の訳がない文言** ($($missing.Count) 件): " + (($missing | Select-Object -First 10) -join ' / ') }
if (-not ($failed.Count -or $errors -or $missing.Count)) { $summary += '- 問題なし' }
$summary | Write-Host
if ($env:GITHUB_STEP_SUMMARY) { $summary | Out-File -Append -Encoding utf8 $env:GITHUB_STEP_SUMMARY }

if ($failed.Count -or $errors -or $missing.Count) { exit 1 }
