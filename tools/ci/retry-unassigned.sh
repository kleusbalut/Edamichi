#!/bin/bash
# Mac のランナーが割り当てられずに失敗したジョブをやり直す (.github/workflows/retry-macos.yml)
#
#   使い方: tools/ci/retry-unassigned.sh <所有者/リポジトリ> <実行の ID>
#           DRY_RUN=1 を付けると、やり直さずに判定だけを出す
#
# 割り当てられなかったジョブの見分け方 (3 つとも満たすもの。テストの失敗や、人が止めたものは当てはまらない):
#   終わっている・ランナーの番号が 0 (一度も動いていない)・注釈に「not acquired by Runner」がある
# やり直しは 3 回まで (最初と合わせて 4 回)。やり直したあとは、ランナーが割り当てられるまで見届ける
# (GITHUB_TOKEN でやり直した実行が終わっても、workflow_run がまた起動するとは限らないので、起動に頼らない)
set -euo pipefail
repo="$1" run="$2"
max_attempts=4
poll="${POLL_SECONDS:-60}"

attempt() { gh api "repos/$repo/actions/runs/$run" --jq .run_attempt; }

# 最新の試行の Mac のジョブを「ID 状態 ランナーの番号」で並べる
mac_jobs() {
  gh api --paginate "repos/$repo/actions/runs/$run/jobs?filter=latest&per_page=100" \
    --jq '.jobs[] | select(any(.labels[]; startswith("macos"))) | "\(.id) \(.status) \(.runner_id // 0)"'
}

# 割り当てられなかったジョブの ID (なければ空)
unassigned_job() {
  local id status runner jobs reasons
  jobs="$(mac_jobs)"
  while read -r id status runner; do
    [ -n "$id" ] && [ "$status" = completed ] && [ "$runner" = 0 ] || continue
    reasons="$(gh api "repos/$repo/check-runs/$id/annotations" --jq '.[].message')"
    if [[ "$reasons" == *"not acquired by Runner"* ]]; then echo "$id"; return; fi
  done <<< "$jobs"
}

# まだランナーを待っているジョブがあるか (やり直した直後や一時的な通信の失敗で一覧が空のときも、待つ)
waiting() {
  local jobs
  jobs="$(mac_jobs)" || return 0
  [ -n "$jobs" ] || return 0
  grep -qE ' (queued|waiting|pending|requested) ' <<< "$jobs"
}

while true; do
  job="$(unassigned_job)"
  if [ -z "$job" ]; then echo "割り当てられなかった Mac のジョブはありません"; exit 0; fi
  n="$(attempt)"
  if [ "$n" -ge "$max_attempts" ]; then
    echo "::warning::Mac のランナーが $n 回続けて割り当てられませんでした。時間をおいて、手でやり直してください"
    exit 0
  fi
  echo "Mac のランナーが割り当てられませんでした (試行 $n)。ジョブ $job をやり直します"
  if [ -n "${DRY_RUN:-}" ]; then exit 0; fi
  gh api -X POST "repos/$repo/actions/jobs/$job/rerun" --silent
  for _ in $(seq 10); do   # 新しい試行に切り替わるまで少し待つ
    [ "$(attempt)" -gt "$n" ] && break
    sleep 5
  done
  while waiting; do sleep "$poll"; done
done
