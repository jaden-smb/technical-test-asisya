#!/usr/bin/env bash
set -euo pipefail

mode=${1:-}
if [[ $mode != run && $mode != open && $mode != smoke ]]; then
  echo 'Usage: bash scripts/catalog-e2e.sh {run|open|smoke} [Cypress options for run/open]' >&2
  exit 2
fi
shift
if [[ $mode == smoke && $# != 0 ]]; then
  echo 'The smoke mode does not accept Cypress options.' >&2
  exit 2
fi
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
web="$root/apps/catalog-web"
if [[ $mode != smoke && ! -x $web/node_modules/.bin/cypress ]]; then
  echo 'Install Cypress in apps/catalog-web with npm ci && npx cypress install.' >&2
  exit 2
fi

base_url=${CYPRESS_BASE_URL:-http://127.0.0.1:8088}
if [[ ! $base_url =~ ^http://(127\.0\.0\.1|localhost):([1-9][0-9]{0,4})$ ]] || (( BASH_REMATCH[2] > 65535 )); then
  echo 'CYPRESS_BASE_URL must be an explicit HTTP loopback origin, e.g. http://127.0.0.1:18088.' >&2
  exit 2
fi
port=${BASH_REMATCH[2]}
project="asisya-e2e-$(openssl rand -hex 8)"
umask 077
tmp=$(mktemp -d)
compose=(env -i "PATH=$PATH" "HOME=$HOME")
# Keep Docker client connectivity, but never inherit deployment interpolation variables or read .env.
for key in DOCKER_CONFIG DOCKER_CONTEXT DOCKER_HOST DOCKER_TLS_VERIFY DOCKER_CERT_PATH SSH_AUTH_SOCK XDG_RUNTIME_DIR; do
  if [[ -v $key ]]; then compose+=("$key=${!key}"); fi
done
compose+=(docker compose --project-directory "$root" --project-name "$project" --env-file "$tmp/stack.env"
  -f "$root/docker-compose.yml" -f "$root/docker-compose.e2e.yml")
up=(up --detach --wait --wait-timeout 180 --build)
down=(down --volumes --remove-orphans --rmi local)
diagnostics=${CATALOG_TEST_DIAGNOSTICS:-}
started=false
child=

# Wait in the shell so INT/TERM can trigger teardown without waiting for Cypress or Compose.
run_command() {
  "$@" &
  child=$!
  local status=0
  wait "$child" || status=$?
  child=
  return "$status"
}

redact() {
  sed -E "${redactions[@]}" \
    -e 's/eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+/[REDACTED JWT]/g'
}

collect_failure() {
  local logs="$diagnostics/$mode"
  mkdir -p "$logs" || return
  "${compose[@]}" ps --all --format 'table {{.Service}}\t{{.State}}\t{{.Status}}' 2>&1 |
    redact > "$logs/status.log"
  "${compose[@]}" logs --no-color --tail 150 api worker web db rabbitmq redis 2>&1 |
    sed -E '/cookie hash/Id' | redact > "$logs/services.log"
}

cleanup() {
  local status=$? report
  trap - EXIT
  if [[ -n $child ]]; then
    kill -TERM "$child" 2>/dev/null || true
  fi
  if [[ -n $diagnostics && $mode == run ]]; then
    for report in "$tmp"/e2e-*.xml; do
      [[ -f $report ]] || continue
      if ! redact < "$report" > "$diagnostics/cypress/${report##*/}"; then
        status=1
      fi
    done
  fi
  if "$started"; then
    if (( status != 0 )) && [[ -n $diagnostics ]]; then
      collect_failure || echo 'Could not collect all stack diagnostics.' >&2
    fi
    if ! "${compose[@]}" "${down[@]}"; then
      echo "Could not tear down $project; inspect this project before retrying." >&2
      status=1
    fi
  fi
  rm -rf -- "$tmp"
  exit "$status"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

if [[ ${CATALOG_E2E_USE_BUILT_IMAGES:-0} == 1 ]]; then
  # Use the base project's build tags without sharing its containers, networks or volumes.
  cat > "$tmp/images.yml" <<'EOF'
services:
  api:
    image: asisya-api:latest
    pull_policy: never
  worker:
    image: asisya-worker:latest
    pull_policy: never
  web:
    image: asisya-web:latest
    pull_policy: never
EOF
  compose+=(-f "$tmp/images.yml")
  up=(up --detach --wait --wait-timeout 180 --no-build)
  down=(down --volumes --remove-orphans)
fi
if [[ -n $diagnostics && $mode == run ]]; then
  mkdir -p "$diagnostics/cypress"
  set -- "$@" --reporter junit --reporter-options "mochaFile=$tmp/e2e-[hash].xml"
fi

postgres_password=$(openssl rand -hex 24)
jwt_key=$(openssl rand -hex 32)
seed_password=$(openssl rand -hex 24)
rabbitmq_password=$(openssl rand -hex 24)
redis_password=$(openssl rand -hex 24)
marker=$(openssl rand -hex 24)
redactions=()
for value in "$postgres_password" "$jwt_key" "$seed_password" "$rabbitmq_password" "$redis_password" "$marker"; do
  redactions+=(-e "s/$value/[REDACTED]/g")
  if [[ ${GITHUB_ACTIONS:-} == true ]]; then
    printf '::add-mask::%s\n' "$value"
  fi
done

export CATALOG_E2E_USERNAME=catalog-e2e
export CATALOG_E2E_PASSWORD="$seed_password"
export CATALOG_E2E_STACK_MARKER="$marker"
export CYPRESS_BASE_URL="$base_url"
printf '%s' "$CATALOG_E2E_STACK_MARKER" > "$tmp/marker"
chmod 644 "$tmp/marker" # Nginx runs unprivileged inside the container.
cat > "$tmp/stack.env" <<EOF
POSTGRES_DB=catalog_e2e
POSTGRES_PASSWORD=$postgres_password
JWT_SIGNING_KEY=$jwt_key
SEED_USER_USERNAME=$CATALOG_E2E_USERNAME
SEED_USER_PASSWORD=$seed_password
RABBITMQ_PASSWORD=$rabbitmq_password
REDIS_PASSWORD=$redis_password
FRONTEND_PORT=$port
E2E_NETWORK_PREFIX=${CATALOG_E2E_NETWORK_PREFIX:-172.30.89}
E2E_STACK_MARKER_FILE=$tmp/marker
EOF
started=true
run_command "${compose[@]}" "${up[@]}"

if [[ $mode == smoke ]]; then
  export SEED_USER_USERNAME="$CATALOG_E2E_USERNAME" SEED_USER_PASSWORD="$seed_password"
  status=0
  run_command bash "$root/scripts/test-proxy-edit.sh" "$base_url" || status=$?
  run_command bash "$root/scripts/test-async-generation.sh" "$base_url" 1000 || status=$?
  exit "$status"
fi

cd -- "$web"
run_command ./node_modules/.bin/cypress "$mode" --e2e "$@"
