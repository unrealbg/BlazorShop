#!/usr/bin/env bash
# Verifies that a running Storefront container sends its security headers on every kind of
# response, and HSTS only for a public host served over HTTPS by a trusted proxy.
#
# The container must run outside Development, without a reachable API (so /catalog gives 503), and
# must trust the address this script connects from (ForwardedHeaders__KnownProxies__0; for a
# published port that is the gateway of the Docker network).
#
# Usage: scripts/verify-storefront-security-headers.sh http://127.0.0.1:18080
set -Eeuo pipefail

base_url="${1:?usage: $0 <base-url>}"
base_url="${base_url%/}"
public_host='shop.example.com'
headers_file="$(mktemp)"
trap 'rm -f "$headers_file"' EXIT

# Wait for the container to accept requests.
curl --silent --output /dev/null --retry 15 --retry-all-errors --retry-connrefused --retry-delay 1 --max-time 5 "$base_url/css/site.css"

expected_headers=(
  'X-Content-Type-Options|nosniff'
  'X-Frame-Options|DENY'
  'Referrer-Policy|strict-origin-when-cross-origin'
  'Permissions-Policy|camera=(), geolocation=(), microphone=(), payment=(), usb=()'
)

# route|expected status
routes=(
  '/about-us|200'
  '/css/site.css|200'
  '/robots.txt|200'
  '/signin|302'
  '/missing-page-check|404'
  '/css/missing-file-check.css|404'
  '/catalog|503'
)

failures=0

fail() {
  echo "FAIL $1"
  failures=$((failures + 1))
}

# GET, not HEAD: only the status is printed, the response headers go to the file.
get() {
  curl --silent --show-error --max-time 30 --output /dev/null --dump-header "$headers_file" --write-out '%{http_code}' "$@"
}

# Prints every value of a response header, one per line, so a duplicate never equals the expected value.
header_values() {
  tr -d '\r' < "$headers_file" | awk -v name="$1" '
    { colon = index($0, ":") }
    colon && tolower(substr($0, 1, colon - 1)) == tolower(name) {
      value = substr($0, colon + 1); sub(/^[ \t]+/, "", value); print value
    }'
}

expect_header() {
  local actual
  actual="$(header_values "$2")"
  if [[ "$actual" != "$3" ]]; then
    fail "$1: expected '$2: $3', got '${actual:-<none>}'"
  fi
}

# Every route is read as the public site: HTTPS at the proxy, plain HTTP to the container.
for entry in "${routes[@]}"; do
  IFS='|' read -r route expected_status <<< "$entry"
  status="$(get --header "Host: $public_host" --header 'X-Forwarded-Proto: https' "$base_url$route")"
  if [[ "$status" != "$expected_status" ]]; then
    fail "$route: expected HTTP $expected_status, got $status"
    continue
  fi

  for header in "${expected_headers[@]}"; do
    expect_header "$route" "${header%%|*}" "${header#*|}"
  done
  expect_header "$route" 'Strict-Transport-Security' 'max-age=31536000'
  echo "done $route (HTTP $status)"
done

# label|Host|X-Forwarded-Proto (empty = not sent)
without_hsts=(
  "plain HTTP|$public_host|"
  "HTTP at the proxy|$public_host|http"
  'localhost over HTTPS|localhost|https'
  '127.0.0.1 over HTTPS|127.0.0.1|https'
)

for entry in "${without_hsts[@]}"; do
  IFS='|' read -r label host proto <<< "$entry"
  arguments=(--header "Host: $host")
  if [[ -n "$proto" ]]; then
    arguments+=(--header "X-Forwarded-Proto: $proto")
  fi

  status="$(get "${arguments[@]}" "$base_url/css/site.css")"
  if [[ "$status" != '200' ]]; then
    fail "$label: expected HTTP 200, got $status"
  fi
  expect_header "$label" 'X-Content-Type-Options' 'nosniff'
  expect_header "$label" 'Strict-Transport-Security' ''
  echo "done $label (HTTP $status)"
done

if (( failures > 0 )); then
  echo "$failures Storefront security header check(s) failed."
  exit 1
fi

echo "All Storefront security header checks passed."
