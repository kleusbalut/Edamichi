# 主な画面とダイアログを日本語 / 英語で撮影する (CI と手元の両方で使う)。テーマはライトが基準 (-dark の付く場面だけダーク)。
# 失敗の条件: 撮影の時間切れ・画像ができない・error.log に新しいエラー・英語の訳がない文言
#
# 使い方 (リポジトリのルートで):
#   dotnet build tests\Edamichi.SelfTest -c Release
#   .\tools\ci\screenshots.ps1 -Bin src\Edamichi\bin\Release\net10.0-windows -TestBin tests\Edamichi.SelfTest\bin\Release\net10.0-windows -Out artifacts\screenshots
#
# 速くするための指定:
#   -Lanes 4             同時に起動して撮る数 (撮影の列ごとに、サンプルのリポジトリと設定のフォルダを分ける)
#   -Shard 1 -Shards 2   撮る場面を分けて、別々のジョブで撮る (CI の matrix 用)
#   -Only ja-dlg-gitignore,en-changes   この名前だけ撮る (リリースの紹介文で使う画像だけ)
#   -Phase prepare → (ビルド) → -Phase shoot   サンプルのリポジトリをビルドと同時に作る (同じ -Shard / -Shards / -Only / -Work を渡す)
#   -ListScenes          撮れる場面の名前 (言語を付けない名前) を並べるだけ (撮らない。PR で撮る場面を決めるのに使う)
param(
    [string]$Bin,       # Edamichi.exe のあるフォルダ (撮るときは必須)
    [string]$TestBin,   # Edamichi.SelfTest.exe のあるフォルダ (偽の GitHub API に使う。撮るときは必須)
    [string]$Out = 'artifacts\screenshots',
    [string]$Work = (Join-Path ([IO.Path]::GetTempPath()) 'Edamichi-screenshots'),
    [int]$Lanes = 4,
    [int]$Shard = 1,
    [int]$Shards = 1,
    [string[]]$Only,
    # prepare: サンプルのリポジトリだけ作る (ビルドと同時に進めるため) / shoot: 作ってあるものを使って撮るだけ / all: 両方
    [ValidateSet('all', 'prepare', 'shoot')] [string]$Phase = 'all',
    [switch]$ListScenes
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$started = Get-Date

# ================================================================== 撮る場面
# Repo: どのサンプルのリポジトリで撮るか (repo = sample-app / div = main が分岐したコピー / lfs = LFS・大きなファイル用のコピー / sub = サブモジュールと入れ子のリポジトリ)
$scenes = @(
    @{ Name = 'history';                 Repo = 'repo'; Args = @() }
    @{ Name = 'history-dark';            Repo = 'repo'; Args = @('--theme', 'dark') }
    @{ Name = 'history-3col';            Repo = 'repo'; Args = @('--layout', 'b') }
    @{ Name = 'changes';                 Repo = 'repo'; Args = @('--view', 'changes', '--path-mode', 'tree') }
    @{ Name = 'changes-submodule';       Repo = 'sub';  Args = @('--view', 'changes', '--path-mode', 'tree') }
    @{ Name = 'changes-submodule-name';  Repo = 'sub';  Args = @('--view', 'changes') }
    @{ Name = 'changes-submodule-commit'; Repo = 'sub'; Args = @('--view', 'changes', '--select-change', 'libs/ui-kit') }
    @{ Name = 'changes-nested-repo';     Repo = 'sub';  Args = @('--view', 'changes', '--select-change', 'tools/scripts/') }
    @{ Name = 'changes-split';           Repo = 'repo'; Args = @('--view', 'changes', '--diff-side', '--select-lines', '2') }
    @{ Name = 'changes-select-text';     Repo = 'repo'; Args = @('--view', 'changes', '--select-text', '2:6:4:12') }
    @{ Name = 'changes-split-select-text'; Repo = 'repo'; Args = @('--view', 'changes', '--diff-side', '--select-text', '2:4:3:10:1') }
    @{ Name = 'files';                   Repo = 'repo'; Args = @('--view', 'files', '--browse-file', 'src/Views/LoginForm.cs') }
    @{ Name = 'files-select-text';       Repo = 'repo'; Args = @('--view', 'files', '--browse-file', 'src/Views/LoginForm.cs', '--select-text', '4:11:6:20') }
    @{ Name = 'pulls';                   Repo = 'repo'; Args = @('--github-view', 'pulls:12') }
    @{ Name = 'pulls-comment';           Repo = 'repo'; Args = @('--github-view', 'pulls:12:comment') }
    @{ Name = 'issues-refresh';          Repo = 'repo'; Args = @('--github-view', 'issues:10:refresh-new') }
    @{ Name = 'narrow';                  Repo = 'repo'; Args = @('--window-width', '900') }
    @{ Name = 'nav-back';                Repo = 'repo'; Args = @('--github-view', 'pulls:12:navback') }
    @{ Name = 'pulls-conflict';          Repo = 'repo'; Args = @('--github-view', 'pulls:12:conflict') }
    @{ Name = 'issues';                  Repo = 'repo'; Args = @('--github-view', 'issues:10') }
    @{ Name = 'issues-mine-empty';       Repo = 'repo'; Args = @('--github-view', 'issues::closed', '--github-mine', 'author') }
    @{ Name = 'quick';                   Repo = 'repo'; Args = @('--quick', 'login') }
    @{ Name = 'search';                  Repo = 'repo'; Args = @('--search', 'Hanako') }
    @{ Name = 'newtab';                  Repo = 'repo'; Args = @('--new-tab') }
    @{ Name = 'dlg-settings-display';    Repo = 'repo'; Args = @('--dialog', 'settings') }
    @{ Name = 'dlg-settings-folders';    Repo = 'repo'; Args = @('--dialog', 'settings', '--settings-page', '1') }
    @{ Name = 'dlg-settings-tools';      Repo = 'repo'; Args = @('--dialog', 'settings', '--settings-page', '6') }
    @{ Name = 'dlg-pull';                Repo = 'div';  Args = @('--dialog', 'pull') }
    # コミットしていない変更でプルが止まる見込みのとき (取り込むコミットが変えるファイルを、手元でも変えている)
    @{ Name = 'dlg-pull-blocked';        Repo = 'pullblock'; Args = @('--dialog', 'pull') }
    @{ Name = 'dlg-push';                Repo = 'repo'; Args = @('--dialog', 'push') }
    @{ Name = 'dlg-merge';               Repo = 'repo'; Args = @('--dialog', 'merge:main') }
    @{ Name = 'dlg-rebase';              Repo = 'repo'; Args = @('--dialog', 'rebase:origin/main') }
    @{ Name = 'dlg-undo';                Repo = 'repo'; Args = @('--dialog', 'undo:5') }
    @{ Name = 'dlg-diverge';             Repo = 'div';  Args = @('--dialog', 'diverge') }
    @{ Name = 'dlg-remotes';             Repo = 'repo'; Args = @('--dialog', 'remotes') }
    @{ Name = 'dlg-pathmenu';            Repo = 'repo'; Args = @('--dialog', 'pathmenu', '--path-mode', 'tree') }
    @{ Name = 'dlg-branchmenu';          Repo = 'repo'; Args = @('--dialog', 'branchmenu:main') }
    @{ Name = 'dlg-remotebranchmenu';    Repo = 'repo'; Args = @('--dialog', 'branchmenu:origin/main') }
    @{ Name = 'dlg-newpr';               Repo = 'repo'; Args = @('--dialog', 'newpr') }
    @{ Name = 'dlg-syncfork';            Repo = 'repo'; Args = @('--dialog', 'syncfork') }
    @{ Name = 'dlg-review';              Repo = 'repo'; Args = @('--dialog', 'review:12') }
    @{ Name = 'dlg-accounts';            Repo = 'repo'; Args = @('--dialog', 'accounts') }
    @{ Name = 'dlg-notifications';       Repo = 'repo'; Args = @('--dialog', 'notifications') }
    @{ Name = 'dlg-tabgroup';            Repo = 'repo'; Args = @('--new-tab', '--tab-group', 'VRC:blue:0', '--dialog', 'tabgroup') }
    @{ Name = 'tabgroups';               Repo = 'repo'; Args = @('--new-tab', '--tab-group', 'VRC:blue:0', '--tab-group', 'NP1:cyan:1') }
    @{ Name = 'tabs-overflow';           Repo = 'repo'; Args = @('--repeat-tab', '16', '--tab-group', 'VRC:blue:2,3') }
    @{ Name = 'tabs-drag-scroll';        Repo = 'repo'; Args = @('--repeat-tab', '16', '--tab-drag-edge') }
    # ピン留め: 1 つ目のタブとグループ (2・3 つ目) をピン留め。‹ はピン留めしたタブの右に出る
    @{ Name = 'tabs-pinned';             Repo = 'repo'; Args = @('--repeat-tab', '16', '--pin-tabs', '2', '--tab-group', 'VRC:blue:1,2') }
    @{ Name = 'tabs-pinned-drag';        Repo = 'repo'; Args = @('--repeat-tab', '16', '--pin-tabs', '2', '--tab-group', 'VRC:blue:1,2', '--tab-drag-edge') }
    # フェッチでタグが拒否されたとき (手元の v1.1.0 と GitHub 側のタグが別のコミット)
    @{ Name = 'dlg-tagclobber';          Repo = 'repo'; Args = @('--dialog', 'tagclobber') }
    @{ Name = 'dlg-multiupstream';       Repo = 'repo'; Args = @('--dialog', 'multiupstream') }
    # プッシュが容量の上限で拒否されたとき (Armor.blend 134.81 MB)
    @{ Name = 'dlg-largepush';           Repo = 'repo'; Args = @('--dialog', 'largepush') }
    @{ Name = 'dlg-prmerge';             Repo = 'repo'; Args = @('--dialog', 'prmerge:12') }
    # PR #12 のブランチがワークツリーでチェックアウト中のときのマージ (ブランチとワークツリーを一緒に削除)
    @{ Name = 'dlg-prmerge-worktree';    Repo = 'wt';   Args = @('--dialog', 'prmerge:12') }
    @{ Name = 'prmerge-worktree-done';   Repo = 'wt';   Args = @('--dialog', 'prmerge:12', '--run-dialog') }
    @{ Name = 'dlg-prconflict';          Repo = 'repo'; Args = @('--dialog', 'prconflict:12') }
    @{ Name = 'changes-lfs';             Repo = 'lfs';  Args = @('--view', 'changes', '--path-mode', 'tree') }
    # 大きなファイルの確認 (すべてステージしたとき。50 MB 以上: assets/intro.mp4 120 MB・assets/bgm.wav 64 MB)
    @{ Name = 'dlg-largefiles';          Repo = 'lfs';  Args = @('--dialog', "largefiles:$(50MB)") }
    # .gitignore に追加 ▸ (build/out のフォルダの行を選んだとき / ファイル 2 つを選んだとき)
    @{ Name = 'dlg-ignoremenu-folder';   Repo = 'lfs';  Args = @('--dialog', 'ignoremenu:build/out/', '--path-mode', 'tree') }
    @{ Name = 'dlg-ignoremenu-files';    Repo = 'lfs';  Args = @('--dialog', 'ignoremenu:build/out/app.pak|build/out/data.bin') }
    # .gitignore のエディタ (build/out をドロップしたところ) と、適用せずに閉じるときの確認
    @{ Name = 'dlg-gitignore';           Repo = 'lfs';  Args = @('--dialog', 'gitignore') }
    @{ Name = 'dlg-gitignore-unsaved';   Repo = 'lfs';  Args = @('--dialog', 'gitignore-unsaved') }
    # .gitignore のエディタ: 複数行の見出し (一覧で 1 つにまとめる) と、その編集ダイアログ
    @{ Name = 'dlg-gitignore-heading';   Repo = 'lfs';  Args = @('--dialog', 'gitignore-heading') }
    @{ Name = 'dlg-gitignore-heading-edit'; Repo = 'lfs'; Args = @('--dialog', 'gitignore-heading-edit') }
    # アプリの更新: 「更新があります」のポップアップと、見つかったときのタイトルバー・下のお知らせ (偽の新しい版 0.5.0)
    @{ Name = 'dlg-update';              Repo = 'repo'; Args = @('--dialog', 'update', '--update-available', '0.5.0') }
    @{ Name = 'updatebanner';            Repo = 'repo'; Args = @('--dialog', 'updatebanner', '--update-available', '0.5.0') }
    @{ Name = 'dlg-settings-update';     Repo = 'repo'; Args = @('--dialog', 'settings', '--settings-page', '7', '--update-available', '0.5.0') }
)
if ($ListScenes) { $scenes | ForEach-Object { $_.Name }; return }
if (-not $Bin -or -not $TestBin) { throw '-Bin と -TestBin を指定してください' }
$Out = [IO.Path]::GetFullPath($Out)
if ($Phase -ne 'shoot' -and (Test-Path $Work)) { Remove-Item $Work -Recurse -Force }
New-Item -ItemType Directory -Force $Work, $Out | Out-Null

# テーマはライトが基準 (場面で --theme を指定したときだけ、そのテーマ)
$shots = foreach ($lang in 'ja', 'en') {
    foreach ($s in $scenes) {
        $sceneArgs = if ($s.Args -contains '--theme') { $s.Args } else { @('--theme', 'light') + $s.Args }
        [pscustomobject]@{ Name = "$lang-$($s.Name)"; Lang = $lang; Repo = $s.Repo; Args = $sceneArgs }
    }
}
if ($Only) {
    $want = $Only | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }
    $unknown = $want | Where-Object { $_ -notin $shots.Name }
    if ($unknown) { throw "撮る場面にない名前: $($unknown -join ', ')" }
    $shots = $shots | Where-Object { $_.Name -in $want }
}
# 分ける。言語の数で割り切れるときは、1 つのジョブを 1 つの言語にする (サンプルのリポジトリを 1 つの言語分だけ作れば済む)。
# 同じ言語の中では、時間のかかる場面が偏らないよう交互に配る
$allLangs = @($shots.Lang | Select-Object -Unique)
if ($Shards -gt 1 -and $Shards % $allLangs.Count -eq 0) {
    $per = $Shards / $allLangs.Count
    $lang = $allLangs[[Math]::Floor(($Shard - 1) / $per)]
    $k = ($Shard - 1) % $per
    $mine = @($shots | Where-Object Lang -eq $lang)
    $shots = @(for ($i = 0; $i -lt $mine.Count; $i++) { if ($i % $per -eq $k) { $mine[$i] } })
}
else {
    $shots = @(for ($i = 0; $i -lt $shots.Count; $i++) { if ($i % $Shards -eq $Shard - 1) { $shots[$i] } })
}
$Lanes = [Math]::Max(1, [Math]::Min($Lanes, $shots.Count))
Write-Host "撮る場面: $($shots.Count) (同時に $Lanes)"

# ================================================================== サンプルのリポジトリ
# 撮影の列はすべて同じリポジトリを使う (撮影ではリポジトリを変えない。git の index.lock がぶつからないよう GIT_OPTIONAL_LOCKS=0 で起動する)
$langs = @($shots.Lang | Select-Object -Unique)
$needDiv = $shots.Repo -contains 'div'
$needLfs = $shots.Repo -contains 'lfs'
$needPullBlock = $shots.Repo -contains 'pullblock'
$needSub = $shots.Repo -contains 'sub'
$needWt = $shots.Repo -contains 'wt'
$base = Join-Path $Work 'base'
if ($Phase -ne 'shoot') {
foreach ($lang in $langs) {
    $path = Join-Path $base "$lang\sample-app"
    if ($lang -eq 'en') { & (Join-Path $root 'tools\make-sample-repo.ps1') -Path $path -English | Out-Null }
    else { & (Join-Path $root 'tools\make-sample-repo.ps1') -Path $path | Out-Null }
    if ($needDiv) {
        $div = Join-Path $base "$lang\diverged"
        git clone -q $path $div 2>$null
        git -C $div remote set-url origin "$path.origin.git"
        git -C $div fetch -q origin
        git -C $div checkout -q -B main origin/main
        git -C $div reset -q --hard origin/main~1
        Set-Content (Join-Path $div 'local.txt') 'local'
        git -C $div add -A
        git -C $div -c user.name=Sample -c user.email=sample@example.com commit -q -m 'Local fix'
        git -C $div branch -q -u origin/main main
    }
    if ($needPullBlock) {
        # プルが止まる見込みのとき用: 追跡先より 1 つ前のコミットにいて (fast-forward でプルできる)、
        # 取り込むコミットが変えるファイルを、手元でもコミットせずに変えておく
        $pb = Join-Path $base "$lang\pullblock"
        git clone -q $path $pb 2>$null
        git -C $pb remote set-url origin "$path.origin.git"
        git -C $pb fetch -q origin
        git -C $pb checkout -q -B main origin/main
        git -C $pb reset -q --hard origin/main~1
        git -C $pb branch -q -u origin/main main
        $incoming = @(git -C $pb diff --name-only --diff-filter=M HEAD origin/main)
        if (-not $incoming) { throw "pullblock: 取り込むコミットが変えるファイルがありません ($pb)" }
        Add-Content (Join-Path $pb $incoming[0]) 'local edit (not committed)'
    }
    if ($needWt) {
        # ワークツリー用: main にいて、PR #12 のブランチ (feature/login-validation) を別のワークツリーでチェックアウト中
        $wtMain = Join-Path $base "$lang\worktree-main"
        git clone -q $path $wtMain 2>$null
        git -C $wtMain remote set-url origin "$path.origin.git"
        git -C $wtMain fetch -q origin
        git -C $wtMain checkout -q -B main origin/main
        git -C $wtMain branch -q -f feature/login-validation origin/feature/login-validation
        git -C $wtMain worktree add -q (Join-Path $base "$lang\login-validation") feature/login-validation 2>$null
    }
    if ($needSub) {
        # サブモジュール用: libs/ui-kit (登録済み。中で 1 つコミットして親の記録と違う + 中の変更) と tools/scripts (登録していない入れ子のリポジトリ)
        $sub = Join-Path $base "$lang\submodules"
        git clone -q $path $sub 2>$null
        git -C $sub remote set-url origin "$path.origin.git"
        $kit = Join-Path $sub 'libs\ui-kit'
        $scripts = Join-Path $sub 'tools\scripts'
        foreach ($inner in @($kit, $scripts)) {
            New-Item -ItemType Directory -Force $inner | Out-Null
            git -C $inner init -q -b main
            git -C $inner config core.autocrlf false
        }
        Set-Content (Join-Path $kit 'Button.cs') 'public class Button { }'
        Set-Content (Join-Path $kit 'Theme.cs') 'public static class Theme { }'
        git -C $kit add -A
        git -C $kit -c user.name=Sample -c user.email=sample@example.com commit -q -m 'Add Button and Theme'
        git -C $sub submodule add -q https://github.com/sample-org/ui-kit libs/ui-kit 2>$null
        git -C $sub -c user.name=Sample -c user.email=sample@example.com commit -q -m 'Add ui-kit as a submodule'
        Add-Content (Join-Path $kit 'Button.cs') 'public class IconButton : Button { }'
        git -C $kit add -A
        git -C $kit -c user.name=Sample -c user.email=sample@example.com commit -q -m 'Add IconButton'
        Add-Content (Join-Path $kit 'Theme.cs') '// dark theme colors'
        Set-Content (Join-Path $kit 'Colors.cs') 'public static class Colors { }'
        git -C $kit add Colors.cs
        Set-Content (Join-Path $scripts 'build.ps1') 'dotnet build'
        git -C $scripts add -A
        git -C $scripts -c user.name=Sample -c user.email=sample@example.com commit -q -m 'Build script'
        Add-Content (Join-Path $sub 'README.md') 'See libs/ui-kit for the shared controls.'
    }
    if ($needLfs) {
        # Git LFS の印・大きなファイルの確認・.gitignore のメニュー用: *.psd を LFS で管理するコピー
        $lfs = Join-Path $base "$lang\lfs"
        git clone -q $path $lfs 2>$null
        git -C $lfs remote set-url origin "$path.origin.git"
        Set-Content (Join-Path $lfs '.gitattributes') '*.psd filter=lfs diff=lfs merge=lfs -text'
        New-Item -ItemType Directory -Force (Join-Path $lfs 'design'), (Join-Path $lfs 'build\out'), (Join-Path $lfs 'assets') | Out-Null
        Set-Content (Join-Path $lfs 'design\logo.psd') 'psd'
        [IO.File]::WriteAllBytes((Join-Path $lfs 'build\out\app.pak'), [byte[]]::new(4096))
        [IO.File]::WriteAllBytes((Join-Path $lfs 'build\out\data.bin'), [byte[]]::new(2048))
        # 大きなファイルの確認用: GitHub の警告 (50 MB) と上限 (100 MB) を超えるファイル (中身は 0。大きさだけ決める)
        foreach ($big in @(@('assets\intro.mp4', 120MB), @('assets\bgm.wav', 64MB))) {
            $fs = [IO.File]::Create((Join-Path $lfs $big[0])); $fs.SetLength($big[1]); $fs.Dispose()
        }
    }
}
Write-Host "準備: $([int]((Get-Date) - $started).TotalSeconds) 秒"
}
if ($Phase -eq 'prepare') { return }
$exe = (Resolve-Path (Join-Path $Bin 'Edamichi.exe')).Path
$selftest = (Resolve-Path (Join-Path $TestBin 'Edamichi.SelfTest.exe')).Path
function Get-LaneDir([int]$lane) { Join-Path $Work "lane$lane" }
# 列ごとの設定のフォルダ (error.log もここに)
for ($l = 0; $l -lt $Lanes; $l++) { New-Item -ItemType Directory -Force (Join-Path (Get-LaneDir $l) 'settings') | Out-Null }

# ================================================================== 偽の GitHub API (日本語 / 英語のデータ)
$ports = @{ ja = 18775; en = 18776 }
$mocks = foreach ($lang in $langs) {
    $a = @('--serve-mock', "$($ports[$lang])") + $(if ($lang -eq 'en') { @('--english') } else { @() })
    Start-Process -FilePath $selftest -ArgumentList $a -WindowStyle Hidden -PassThru
}
# 待ち受けを始めるまで待つ (最大 10 秒)
foreach ($lang in $langs) {
    for ($i = 0; $i -lt 50; $i++) {
        try { $c = [Net.Sockets.TcpClient]::new('localhost', $ports[$lang]); $c.Dispose(); break } catch { Start-Sleep -Milliseconds 200 }
    }
}

# ================================================================== 撮影 (列ごとに 1 つずつ。空いた列から次を撮る)
$failed = [Collections.Generic.List[string]]::new()
$times = [Collections.Generic.List[string]]::new()
$queue = [Collections.Generic.Queue[object]]::new([object[]]$shots)
$running = @{}
$missingDir = Join-Path $Work 'missing'
New-Item -ItemType Directory -Force $missingDir | Out-Null
$shootStart = Get-Date
try {
    while ($queue.Count -gt 0 -or $running.Count -gt 0) {
        for ($l = 0; $l -lt $Lanes; $l++) {
            if ($running.ContainsKey($l)) {
                $r = $running[$l]
                $elapsed = ((Get-Date) - $r.Start).TotalSeconds
                if ($r.Process.HasExited) {
                    if (-not (Test-Path $r.File)) { $failed.Add("$($r.Shot.Name) (画像ができない)") }
                    $times.Add(('{0} {1:0.0}s' -f $r.Shot.Name, $elapsed))
                    $running.Remove($l)
                }
                elseif ($elapsed -gt 120) {
                    # 原因を調べられるよう、止める前に画面全体を撮っておく (成果物の timeouts/ に。ダイアログが出たままなどがわかる)
                    try {
                        Add-Type -AssemblyName System.Drawing, System.Windows.Forms
                        $bounds = [Windows.Forms.SystemInformation]::VirtualScreen
                        $bmp = [Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
                        $g = [Drawing.Graphics]::FromImage($bmp)
                        $g.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bmp.Size)
                        $tdir = Join-Path $Out 'timeouts'
                        New-Item -ItemType Directory -Force $tdir | Out-Null
                        $bmp.Save((Join-Path $tdir "$($r.Shot.Name).png"))
                        $g.Dispose(); $bmp.Dispose()
                        $trace = Join-Path (Get-LaneDir $l) "trace-$($r.Shot.Name).log"
                        if (Test-Path $trace) { Copy-Item $trace (Join-Path $tdir "$($r.Shot.Name).log") }
                    } catch { Write-Warning "時間切れの画面を撮れませんでした: $_" }
                    Stop-Process -Id $r.Process.Id -Force -ErrorAction SilentlyContinue
                    $failed.Add("$($r.Shot.Name) (時間切れ)")
                    $running.Remove($l)
                }
            }
            if (-not $running.ContainsKey($l) -and $queue.Count -gt 0) {
                $s = $queue.Dequeue()
                $dir = Get-LaneDir $l
                $repoPath = switch ($s.Repo) { 'div' { "$base\$($s.Lang)\diverged" } 'lfs' { "$base\$($s.Lang)\lfs" } 'pullblock' { "$base\$($s.Lang)\pullblock" } 'sub' { "$base\$($s.Lang)\submodules" } 'wt' { "$base\$($s.Lang)\worktree-main" } default { "$base\$($s.Lang)\sample-app" } }
                $file = Join-Path $Out "$($s.Name).png"
                $a = @('--screenshot', $file, '--lang', $s.Lang, '--github-api', "http://localhost:$($ports[$s.Lang])", '--github-repo', 'sample-org/sample-app') + $s.Args + @($repoPath)
                # 設定と error.log は列ごとのフォルダに (本物の設定は使わない)。訳のない文言は場面ごとのファイルに
                $env:EDAMICHI_SETTINGS_DIR = Join-Path $dir 'settings'
                $env:GIT_OPTIONAL_LOCKS = '0'
                $env:EDAMICHI_LOC_MISSING = if ($s.Lang -eq 'en') { Join-Path $missingDir "$($s.Name).txt" } else { '' }
                # 途中経過 (時間切れのときに timeouts/ に残す)
                $env:EDAMICHI_TRACE = Join-Path $dir "trace-$($s.Name).log"
                Remove-Item $env:EDAMICHI_TRACE -ErrorAction SilentlyContinue
                $p = Start-Process -FilePath $exe -ArgumentList $a -PassThru
                $running[$l] = @{ Process = $p; Shot = $s; File = $file; Start = Get-Date }
            }
        }
        Start-Sleep -Milliseconds 100
    }
}
finally {
    foreach ($r in $running.Values) { Stop-Process -Id $r.Process.Id -Force -ErrorAction SilentlyContinue }
    if ($mocks) { Stop-Process -Id $mocks.Id -Force -ErrorAction SilentlyContinue }
    Remove-Item Env:EDAMICHI_LOC_MISSING, Env:EDAMICHI_SETTINGS_DIR, Env:GIT_OPTIONAL_LOCKS, Env:EDAMICHI_TRACE -ErrorAction SilentlyContinue
}

# ================================================================== 結果
$count = (Get-ChildItem $Out -Filter *.png).Count
$shootSec = [int]((Get-Date) - $shootStart).TotalSeconds
Write-Host "撮影: $count 枚 → $Out ($shootSec 秒 / 全体 $([int]((Get-Date) - $started).TotalSeconds) 秒)"
$times | Write-Host
$errors = (Get-ChildItem $Work -Filter 'error.log' -Recurse | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n"
$missing = @(Get-ChildItem $missingDir -Filter *.txt | ForEach-Object { Get-Content $_.FullName -Encoding UTF8 } | Where-Object { $_.Trim() } | Select-Object -Unique)

$title = if ($Shards -gt 1) { "## スクリーンショットの確認 ($Shard/$Shards)" } else { '## スクリーンショットの確認' }
$summary = @($title, '', "- 撮影: $count 枚 ($shootSec 秒、同時に $Lanes)")
if ($failed.Count) { $summary += "- **失敗**: " + ($failed -join ', ') }
if ($errors.Trim()) { $summary += '- **error.log にエラー**:'; $summary += '```'; $summary += $errors.Trim(); $summary += '```' }
if ($missing.Count) { $summary += "- **英語の訳がない文言** ($($missing.Count) 件): " + (($missing | Select-Object -First 10) -join ' / ') }
if (-not ($failed.Count -or $errors.Trim() -or $missing.Count)) { $summary += '- 問題なし' }
$summary | Write-Host
if ($env:GITHUB_STEP_SUMMARY) { $summary | Out-File -Append -Encoding utf8 $env:GITHUB_STEP_SUMMARY }

if ($failed.Count -or $errors.Trim() -or $missing.Count) { exit 1 }
