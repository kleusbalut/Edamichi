# リポジトリを公開 (public) にしたあとで一度実行する。GitHub の無料プランでは、非公開のリポジトリにはこれらを設定できない。
#  - main の保護ルール (.github/rulesets/main.json): 直接のプッシュ・強制プッシュ・削除を禁止し、
#    マージにはプルリクエスト・メンテナーの承認・CI (build) の成功が必要。管理者はプルリクエストからなら承認なしでマージできる
#  - リリースのタグ (v*) の保護ルール (.github/rulesets/tags.json): 作成・変更・削除は管理者だけ
#    (Release Please は管理者のトークン RELEASE_PLEASE_TOKEN でタグを作る)。タグのプッシュでリリースのワークフロー (署名・公開) が動くので、ほかの人がタグを打てないようにする
#  - 外部の人のプルリクエストでは、GitHub Actions を動かす前に毎回承認が必要
#  - ワークフローの actions は、コミットのハッシュで固定したものしか使えない (タグの差し替えで中身が変わらないように)
#  - 秘密の情報 (トークンなど) の検出と、それを含むプッシュの拒否 (secret scanning / push protection)
#  - 依存の脆弱性の通知と、その修正のプルリクエスト (Dependabot)
#  - 脆弱性の非公開の報告 (SECURITY.md から案内している)
# 何度実行してもよい (同じ名前のルールがあれば上書きする)。gh にリポジトリの管理者としてログインしておくこと。
param([string]$Repo)
$ErrorActionPreference = "Stop"

function Invoke-Gh {
    $out = & gh @args
    if ($LASTEXITCODE -ne 0) { throw "gh $($args -join ' ') に失敗しました" }
    $out
}

if (-not $Repo) { $Repo = Invoke-Gh repo view --json nameWithOwner --jq .nameWithOwner }
$visibility = Invoke-Gh api "repos/$Repo" --jq .visibility
if ($visibility -ne "public") {
    throw "$Repo は $visibility です。公開 (public) にしてから実行してください (Settings → General → Danger Zone → Change visibility)"
}

$rulesets = Invoke-Gh api "repos/$Repo/rulesets" | ConvertFrom-Json
foreach ($file in Get-ChildItem (Join-Path $PSScriptRoot "..\.github\rulesets") -Filter *.json) {
    $name = (Get-Content $file.FullName -Raw -Encoding UTF8 | ConvertFrom-Json).name
    $existing = $rulesets | Where-Object { $_.name -eq $name }
    if ($existing) {
        Invoke-Gh api -X PUT "repos/$Repo/rulesets/$($existing.id)" --input $file.FullName | Out-Null
        Write-Host "保護ルール「$name」を更新しました"
    } else {
        Invoke-Gh api -X POST "repos/$Repo/rulesets" --input $file.FullName | Out-Null
        Write-Host "保護ルール「$name」を作成しました"
    }
}

Invoke-Gh api -X PUT "repos/$Repo/actions/permissions/fork-pr-contributor-approval" -f approval_policy=all_external_contributors | Out-Null
Write-Host "外部の人のプルリクエストで Actions を動かす前に、承認が必要になりました"

Invoke-Gh api -X PUT "repos/$Repo/actions/permissions" -F enabled=true -f allowed_actions=all -F sha_pinning_required=true | Out-Null
Write-Host "ハッシュで固定していない actions を使えないようにしました"

# JSON を標準入力で渡さない (PowerShell のバージョン・設定によって文字コードが変わり、GitHub が 400 を返す)
Invoke-Gh api -X PATCH "repos/$Repo" `
    -f "security_and_analysis[secret_scanning][status]=enabled" `
    -f "security_and_analysis[secret_scanning_push_protection][status]=enabled" | Out-Null
Write-Host "秘密の情報の検出と、それを含むプッシュの拒否を有効にしました"

Invoke-Gh api -X PUT "repos/$Repo/vulnerability-alerts" | Out-Null
Invoke-Gh api -X PUT "repos/$Repo/automated-security-fixes" | Out-Null
Write-Host "依存の脆弱性の通知と、修正のプルリクエスト (Dependabot) を有効にしました"

Invoke-Gh api -X PUT "repos/$Repo/private-vulnerability-reporting" | Out-Null
Write-Host "脆弱性の非公開の報告を有効にしました"

Write-Host "確認: https://github.com/$Repo/settings/rules と https://github.com/$Repo/settings/security_analysis"
