# README のスクリーンショット用のサンプルリポジトリ (架空の sample-org/sample-app) を作る。
# 使い方: .\tools\make-sample-repo.ps1 -Path $env:TEMP\sample-app
#         .\tools\make-sample-repo.ps1 -Path $env:TEMP\sample-app-en -English   (コミットメッセージ・ファイルの中身を英語で。README.en.md 用)
#   -> <Path> (作業用) と <Path>.origin.git (リモート) ができる。中身・作成者・日時はすべて架空。
param(
    [Parameter(Mandatory)] [string]$Path,
    [switch]$English   # コミットメッセージ・ファイルの中身を英語にする
)
$ErrorActionPreference = 'Stop'

# 日本語 / 英語のどちらかの文言
function T([string]$ja, [string]$en) { if ($English) { $en } else { $ja } }

if (Test-Path $Path) { Remove-Item $Path -Recurse -Force }
$origin = "$Path.origin.git"
if (Test-Path $origin) { Remove-Item $origin -Recurse -Force }

git init -q --bare -b main $origin
git init -q -b main $Path
Push-Location $Path
try {
    git config core.autocrlf false
    git config user.name 'Hanako Sato'
    git config user.email 'hanako@example.com'
    git remote add origin $origin

    $authors = @{
        hanako = @('Hanako Sato', 'hanako@example.com')
        taro   = @('Taro Yamada', 'taro@example.com')
        ken    = @('Ken Suzuki', 'ken@example.com')
        you    = @('You Dev', 'you-dev@example.com')
    }
    $script:day = Get-Date '2026-10-01T10:00:00+09:00'

    function Write-File([string]$file, [string[]]$lines) {
        $full = Join-Path $Path $file
        New-Item -ItemType Directory -Force (Split-Path $full) | Out-Null
        [IO.File]::WriteAllText($full, ($lines -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
    }

    function Commit([string]$who, [string]$message, [scriptblock]$edit, [double]$hours = 7) {
        & $edit
        git add -A
        $script:day = $script:day.AddHours($hours)
        $a = $authors[$who]
        $env:GIT_AUTHOR_NAME = $a[0]; $env:GIT_AUTHOR_EMAIL = $a[1]
        $env:GIT_COMMITTER_NAME = $a[0]; $env:GIT_COMMITTER_EMAIL = $a[1]
        $env:GIT_AUTHOR_DATE = $script:day.ToString('o'); $env:GIT_COMMITTER_DATE = $env:GIT_AUTHOR_DATE
        git commit -q -m $message
    }

    function Merge([string]$who, [string]$branch, [string]$message) {
        $script:day = $script:day.AddHours(3)
        $a = $authors[$who]
        $env:GIT_AUTHOR_NAME = $a[0]; $env:GIT_AUTHOR_EMAIL = $a[1]
        $env:GIT_COMMITTER_NAME = $a[0]; $env:GIT_COMMITTER_EMAIL = $a[1]
        $env:GIT_AUTHOR_DATE = $script:day.ToString('o'); $env:GIT_COMMITTER_DATE = $env:GIT_AUTHOR_DATE
        git merge -q --no-ff $branch -m $message
    }

    $login = @(
        'namespace SampleApp.Views;', '',
        'public sealed class LoginForm',
        '{',
        '    public string Email { get; set; } = "";',
        '    public string Password { get; set; } = "";', '',
        '    public bool CanSubmit => Email.Length > 0;', '',
        '    public string? Submit()',
        '    {',
        (T '        if (!CanSubmit) return "入力してください";' '        if (!CanSubmit) return "Please fill in the form";'),
        '        return null;',
        '    }',
        '}')

    Commit hanako (T 'プロジェクトを作成' 'Create the project') {
        Write-File 'README.md' @('# sample-app', '', (T '社内向けの在庫管理アプリのサンプルです。' 'A sample inventory app for internal use.'))
        Write-File 'src/App.cs' @('namespace SampleApp;', '', 'public static class App', '{', '    public static void Main() => new Views.MainWindow().Show();', '}')
        Write-File 'src/Views/MainWindow.cs' @('namespace SampleApp.Views;', '', 'public sealed class MainWindow', '{', '    public void Show() { }', '}')
        Write-File '.gitignore' @('bin/', 'obj/')
    }
    Commit taro (T 'ログイン画面を追加' 'Add login screen') { Write-File 'src/Views/LoginForm.cs' $login }
    Commit ken (T '在庫一覧の API クライアントを追加' 'Add API client for the stock list') {
        Write-File 'src/Api/StockClient.cs' @('namespace SampleApp.Api;', '', 'public sealed class StockClient', '{', '    public Task<string[]> ListAsync() => Task.FromResult(Array.Empty<string>());', '}')
    }
    Commit hanako (T 'CI を追加' 'Add CI') { Write-File '.github/workflows/ci.yml' @('name: CI', 'on: [push, pull_request]', 'jobs:', '  build:', '    runs-on: windows-latest', '    steps:', '      - uses: actions/checkout@v4', '      - run: dotnet build') }
    git tag v1.0.0

    # docs/setup (PR #11、マージ済み)
    git checkout -q -b docs/setup
    Commit taro (T 'README にセットアップ手順を追記' 'Add setup steps to README') { Write-File 'README.md' @('# sample-app', '', (T '社内向けの在庫管理アプリのサンプルです。' 'A sample inventory app for internal use.'), '', (T '## セットアップ' '## Setup'), '', (T '1. .NET 8 SDK をインストール' '1. Install the .NET 8 SDK'), '2. `dotnet run --project src`') }
    git checkout -q main
    Commit ken (T '在庫一覧に検索欄を追加' 'Add search box to the stock list') { Write-File 'src/Views/StockList.cs' @('namespace SampleApp.Views;', '', 'public sealed class StockList', '{', '    public string Query { get; set; } = "";', '}') } 5
    Merge hanako docs/setup "Merge pull request #11 from sample-org/docs/setup"
    Commit hanako (T 'ダークテーマのコントラストを改善 (#8)' 'Improve dark theme contrast (#8)') { Write-File 'src/Themes/Dark.xaml' @('<ResourceDictionary>', '  <Color x:Key="Text">#DCDDDE</Color>', '</ResourceDictionary>') }
    git tag v1.1.0

    # feature/settings-layout (PR #9、作業中)
    git checkout -q -b feature/settings-layout
    Commit you (T '設定画面のレイアウトを 2 列に' 'Use a two-column layout for settings') { Write-File 'src/Views/SettingsPage.cs' @('namespace SampleApp.Views;', '', 'public sealed class SettingsPage', '{', '    public int Columns => 2;', '}') }
    git checkout -q main

    # feature/login-validation (PR #12)
    git checkout -q -b feature/login-validation
    Commit hanako (T 'メールアドレスの形式チェックを追加' 'Validate email address format') {
        $l = $login.Clone(); $l[7] = '    public bool CanSubmit => IsValidEmail(Email) && Password.Length > 0;'
        $l += @('', 'static partial class Validation', '{', '    public static bool IsValidEmail(string s) => s.Contains(''@'');', '}')
        Write-File 'src/Views/LoginForm.cs' $l
    }
    Commit hanako (T '未入力時のエラーメッセージを表示' 'Show an error message for empty fields') { Write-File 'src/Views/LoginForm.Messages.cs' @('namespace SampleApp.Views;', '', 'static class Messages', '{', (T '    public const string EmptyPassword = "パスワードを入力してください";' '    public const string EmptyPassword = "Please enter your password";'), '}') }
    Commit hanako (T 'バリデーションの単体テストを追加' 'Add unit tests for validation') { Write-File 'tests/LoginFormTests.cs' @('public class LoginFormTests', '{', '    [Fact] public void EmptyEmail() { }', '}') }
    git push -q -u origin feature/login-validation 2>$null
    git checkout -q main
    Commit taro (T 'パスワードに記号を含めるとログインできない問題を修正 (#10)' 'Fix login failing for passwords with symbols (#10)') { Write-File 'src/Api/AuthClient.cs' @('namespace SampleApp.Api;', '', 'public sealed class AuthClient', '{', '    public string Escape(string s) => Uri.EscapeDataString(s);', '}') } 20
    Commit ken (T 'CSV エクスポートを追加' 'Add CSV export') { Write-File 'src/Export/CsvExporter.cs' @('namespace SampleApp.Export;', '', 'public sealed class CsvExporter', '{', '    public string Encoding { get; set; } = "utf-8";', '}') }
    git push -q origin main v1.0.0 v1.1.0 2>$null
    git push -q origin feature/settings-layout docs/setup 2>$null

    # 手元: main に未プッシュのコミット 1 件 + origin/main に他の人のコミット 1 件 (↑1 ↓1)
    $tmp = "$Path.other"
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    git -c core.autocrlf=false clone -q $origin $tmp 2>$null   # 改行を変えずに取り出す (全体が CRLF に変わったコミットにしない)
    Push-Location $tmp
    git config core.autocrlf false
    $env:GIT_AUTHOR_NAME = 'Ken Suzuki'; $env:GIT_AUTHOR_EMAIL = 'ken@example.com'; $env:GIT_COMMITTER_NAME = 'Ken Suzuki'; $env:GIT_COMMITTER_EMAIL = 'ken@example.com'
    $script:day = $script:day.AddHours(5); $env:GIT_AUTHOR_DATE = $script:day.ToString('o'); $env:GIT_COMMITTER_DATE = $env:GIT_AUTHOR_DATE
    [IO.File]::AppendAllText((Join-Path $tmp 'src/Export/CsvExporter.cs'), (T "// Shift_JIS にも対応予定`n" "// Shift_JIS support planned`n"))
    git commit -q -am (T 'CSV の文字コードを選べるように (#7)' 'Allow choosing the CSV encoding (#7)')
    git push -q origin main 2>$null
    Pop-Location
    Remove-Item $tmp -Recurse -Force
    git fetch -q origin

    git checkout -q feature/login-validation
    Commit hanako (T 'ログインボタンの無効表示を追加' 'Show the login button as disabled') { Write-File 'src/Views/LoginButton.cs' @('namespace SampleApp.Views;', '', 'public sealed class LoginButton', '{', '    public bool IsEnabled { get; set; }', '}') } 2

    # ローカル変更 (未ステージ・ステージ済み・未追跡)
    $l = (Get-Content 'src/Views/LoginForm.cs')
    $l[3] = (T '{  // ログイン画面の入力' '{  // login screen input')
    $l[11] = '        if (!CanSubmit) return Messages.EmptyPassword;'
    $l += @('', (T '// TODO: パスワードの強度チェック' '// TODO: check password strength'))
    Write-File 'src/Views/LoginForm.cs' $l
    Write-File 'src/Views/LoginForm.Messages.cs' @('namespace SampleApp.Views;', '', 'static class Messages', '{', (T '    public const string EmptyPassword = "パスワードを入力してください";' '    public const string EmptyPassword = "Please enter your password";'), (T '    public const string InvalidEmail = "メールアドレスの形式が正しくありません";' '    public const string InvalidEmail = "The email address is not valid";'), '}')
    Write-File 'README.md' @('# sample-app', '', (T '社内向けの在庫管理アプリのサンプルです。' 'A sample inventory app for internal use.'), '', (T '## セットアップ' '## Setup'), '', (T '1. .NET 8 SDK をインストール' '1. Install the .NET 8 SDK'), '2. `dotnet run --project src`', (T '3. ブラウザで http://localhost:5000 を開く' '3. Open http://localhost:5000 in your browser'))
    Write-File 'src/Views/PasswordStrength.cs' @('namespace SampleApp.Views;', '', 'public static class PasswordStrength', '{', '}')
    Write-File 'tests/LoginFormTests.cs' @('public class LoginFormTests', '{', '    [Fact] public void EmptyEmail() { }', '    [Fact] public void InvalidEmail() { }', '}')
    git add tests/LoginFormTests.cs
}
finally {
    Pop-Location
    foreach ($v in 'GIT_AUTHOR_NAME', 'GIT_AUTHOR_EMAIL', 'GIT_COMMITTER_NAME', 'GIT_COMMITTER_EMAIL', 'GIT_AUTHOR_DATE', 'GIT_COMMITTER_DATE') {
        Remove-Item "Env:$v" -ErrorAction SilentlyContinue
    }
}
Write-Host "作成しました: $Path"
