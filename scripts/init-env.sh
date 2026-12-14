#!/usr/bin/env bash
# Creates .env from .env.example with freshly generated secrets.
# If .env already exists, its values are never changed: only keys present in .env.example but missing from .env are
# appended (secrets generated, other keys with their example defaults), e.g. RABBITMQ_PASSWORD after an upgrade.
set -euo pipefail

cd "$(dirname "$0")/.."

random() { openssl rand -base64 "$1" | tr -d '\n/+=' | cut -c1-"$2"; }

# Generated value for secret keys; empty output means "use the example default".
secret_for() {
  case "$1" in
    POSTGRES_PASSWORD | RABBITMQ_PASSWORD | REDIS_PASSWORD) openssl rand -hex 32 ;;
    JWT_SIGNING_KEY) random 64 64 ;;
    SEED_USER_PASSWORD) random 24 20 ;;
  esac
}

if [[ -f .env ]]; then
  added=()
  while IFS= read -r line; do
    [[ "$line" =~ ^([A-Z0-9_]+)=(.*)$ ]] || continue
    key="${BASH_REMATCH[1]}"
    grep -q "^${key}=" .env && continue

    value="$(secret_for "$key")"
    [[ -n "$value" ]] || value="${BASH_REMATCH[2]}"
    if [[ ${#added[@]} -eq 0 ]]; then
      # Keep the existing last line intact even if it has no trailing newline.
      [[ -s .env && -n "$(tail -c1 .env)" ]] && printf '\n' >> .env
      printf '\n# Added by scripts/init-env.sh on %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" >> .env
    fi
    printf '%s=%s\n' "$key" "$value" >> .env
    added+=("$key")
  done < .env.example

  if [[ ${#added[@]} -eq 0 ]]; then
    echo ".env already exists and has every key from .env.example; leaving it unchanged." >&2
  else
    echo "Existing values in .env were kept. Added missing keys: ${added[*]}" >&2
  fi
  exit 0
fi

POSTGRES_PASSWORD="$(secret_for POSTGRES_PASSWORD)"
JWT_SIGNING_KEY="$(secret_for JWT_SIGNING_KEY)"
SEED_USER_PASSWORD="$(secret_for SEED_USER_PASSWORD)"
RABBITMQ_PASSWORD="$(secret_for RABBITMQ_PASSWORD)"
REDIS_PASSWORD="$(secret_for REDIS_PASSWORD)"
umask 077

sed -e "s|^POSTGRES_PASSWORD=.*|POSTGRES_PASSWORD=${POSTGRES_PASSWORD}|" \
    -e "s|^JWT_SIGNING_KEY=.*|JWT_SIGNING_KEY=${JWT_SIGNING_KEY}|" \
    -e "s|^SEED_USER_PASSWORD=.*|SEED_USER_PASSWORD=${SEED_USER_PASSWORD}|" \
    -e "s|^RABBITMQ_PASSWORD=.*|RABBITMQ_PASSWORD=${RABBITMQ_PASSWORD}|" \
    -e "s|^REDIS_PASSWORD=.*|REDIS_PASSWORD=${REDIS_PASSWORD}|" \
    .env.example > .env
chmod 600 .env

echo "Created .env with generated secrets."
echo "Development login credentials are in .env (SEED_USER_USERNAME and SEED_USER_PASSWORD)."
