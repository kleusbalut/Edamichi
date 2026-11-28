# リポジトリを公開 (public) にしたあとで一度実行する。GitHub の無料プランでは、非公開のリポジトリにはこれらを設定できない。
#  - main の保護ルール (.github/rulesets/main.json): 直接のプッシュ・強制プッシュ・削除を禁止し、
#    マージにはプルリクエスト・メンテナーの承認・CI (build) の成功が必要。管理者はプルリクエストからなら承認なしでマージできる
#  - 外部の人のプルリクエストでは、GitHub Actions を動かす前に毎回承認が必要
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

$file = Join-Path $PSScriptRoot "..\.github\rulesets\main.json" | Resolve-Path
$name = (Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json).name
$existing = Invoke-Gh api "repos/$Repo/rulesets" | ConvertFrom-Json | Where-Object { $_.name -eq $name }
if ($existing) {
    Invoke-Gh api -X PUT "repos/$Repo/rulesets/$($existing.id)" --input $file | Out-Null
    Write-Host "保護ルール「$name」を更新しました"
} else {
    Invoke-Gh api -X POST "repos/$Repo/rulesets" --input $file | Out-Null
    Write-Host "保護ルール「$name」を作成しました"
}

Invoke-Gh api -X PUT "repos/$Repo/actions/permissions/fork-pr-contributor-approval" -f approval_policy=all_external_contributors | Out-Null
Write-Host "外部の人のプルリクエストで Actions を動かす前に、承認が必要になりました"
Write-Host "確認: https://github.com/$Repo/settings/rules"
