#!/usr/bin/env bash
# Run against a disposable Compose stack: the test creates a category and a product.
set -euo pipefail

api="${1:?Usage: bash scripts/test-proxy-edit.sh <nginx-base-url>}/api"
: "${SEED_USER_PASSWORD:?Set the seed user password for the disposable stack}"

request() {
  curl --silent --show-error --fail-with-body --max-time 10 --compressed \
    --header 'Accept-Encoding: gzip' --header 'Content-Type: application/json' "$@"
}

request --retry 3 --retry-connrefused "$api/health/ready" >/dev/null
credentials=$(jq -nc --arg username "${SEED_USER_USERNAME:-admin}" --arg password "$SEED_USER_PASSWORD" \
  '{username: $username, password: $password}')
token=$(request --data "$credentials" "$api/Auth/Login" | jq -er '.accessToken')
authorization="Authorization: Bearer $token"
category=$(jq -nc --arg name "Proxy edit test $$" '{categoryName: $name}')
category_id=$(request -H "$authorization" --data "$category" "$api/Category" | jq -er '.categoryId')
product=$(jq -nc --argjson categoryId "$category_id" \
  '{productName: "Proxy edit test", categoryId: $categoryId, quantityPerUnit: null, unitPrice: 42,
    unitsInStock: 4, unitsOnOrder: 0, reorderLevel: 0, discontinued: false}')
product_id=$(request -H "$authorization" --data "$product" "$api/Products" | jq -er '.productId')
url="$api/Products/$product_id"

etag=$(request -H "$authorization" --output /dev/null --write-out '%header{etag}' "$url")
if [[ -z "$etag" ]]; then
  echo 'Product GET through nginx did not return an ETag.' >&2
  exit 1
fi

updated=$(jq -c '.productName = "Updated through nginx"' <<<"$product")
if ! saved=$(request -H "$authorization" -H "If-Match: $etag" -X PUT --data "$updated" "$url"); then
  printf 'Conditional PUT through nginx failed with ETag %s.\n' "$etag" >&2
  exit 1
fi
if [[ "$etag" != \"*\" ]]; then
  printf 'Expected a strong ETag from nginx, got %s\n' "$etag" >&2
  exit 1
fi
jq -e '.productName == "Updated through nginx"' <<<"$saved" >/dev/null
request -H "$authorization" "$url" | jq -e '.productName == "Updated through nginx"' >/dev/null
printf 'Product edit through nginx passed with strong ETag %s.\n' "$etag"
