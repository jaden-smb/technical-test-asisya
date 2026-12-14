#!/usr/bin/env bash
# End-to-end check of asynchronous generation through the full Compose stack (nginx → API → PostgreSQL outbox →
# RabbitMQ → worker). Run against a disposable stack: it creates a category and generates products.
#   bash scripts/test-async-generation.sh http://127.0.0.1:8088 [count]
set -euo pipefail

api="${1:?Usage: bash scripts/test-async-generation.sh <nginx-base-url> [count]}/api"
count="${2:-1000}"
: "${SEED_USER_PASSWORD:?Set the seed user password for the disposable stack}"

request() {
  curl --silent --show-error --fail-with-body --max-time 30 --header 'Content-Type: application/json' "$@"
}

request --retry 5 --retry-connrefused "$api/health/ready" >/dev/null
credentials=$(jq -nc --arg username "${SEED_USER_USERNAME:-admin}" --arg password "$SEED_USER_PASSWORD" \
  '{username: $username, password: $password}')
token=$(request --data "$credentials" "$api/Auth/Login" | jq -er '.accessToken')
authorization="Authorization: Bearer $token"
category_id=$(request -H "$authorization" --data "$(jq -nc --arg name "CLOUD async $$" '{categoryName: $name}')" \
  "$api/Category" | jq -er '.categoryId')

body=$(jq -nc --argjson count "$count" --argjson category "$category_id" '{count: $count, categoryIds: [$category], seed: 2026}')
key="smoke-$$-$(date +%s)"
accepted=$(request -H "$authorization" -H "Idempotency-Key: $key" --data "$body" --write-out '\n%{http_code}' "$api/Products/bulk-jobs")
status_code=$(tail -n1 <<<"$accepted")
job_id=$(head -n1 <<<"$accepted" | jq -er '.jobId')
[[ "$status_code" == 202 ]] || { echo "Expected 202 Accepted, got $status_code" >&2; exit 1; }

replayed=$(request -H "$authorization" -H "Idempotency-Key: $key" --data "$body" "$api/Products/bulk-jobs" | jq -er '.jobId')
[[ "$replayed" == "$job_id" ]] || { echo "Idempotent replay returned job $replayed instead of $job_id" >&2; exit 1; }

deadline=$((SECONDS + 180))
while :; do
  job=$(request -H "$authorization" "$api/Products/bulk-jobs/$job_id")
  status=$(jq -er '.status' <<<"$job")
  case "$status" in
    Completed) break ;;
    Failed) echo "Job failed: $(jq -r '.failureReason' <<<"$job")" >&2; exit 1 ;;
  esac
  (( SECONDS < deadline )) || { echo "Job $job_id still $status after 180 s" >&2; exit 1; }
  sleep 1
done

persisted=$(request -H "$authorization" "$api/Products?categoryId=$category_id&pageSize=1" | jq -er '.totalCount')
[[ "$persisted" == "$count" ]] || { echo "Expected $count products, found $persisted" >&2; exit 1; }
printf 'Async job %s completed: %s products in %s ms (attempts: %s).\n' \
  "$job_id" "$persisted" "$(jq -r '.durationMilliseconds' <<<"$job")" "$(jq -r '.attemptCount' <<<"$job")"
