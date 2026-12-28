#!/usr/bin/env bash
# Creates or repairs the least-privilege PostgreSQL role that BlazorShop.API uses. Safe to repeat;
# run it again after every database restore. Needs provision-app-db-role.sql in the same directory.
#
#   provision-app-db-role.sh <postgres-container>
#
# The password comes from BLAZORSHOP_DB_APP_PASSWORD or, when that is not set, from one line on stdin.
# It reaches psql over stdin only: never as an argument, never in the output.
{ set +x; } 2>/dev/null
set -euo pipefail

die() { echo "provision-app-db-role: $1" >&2; exit 1; }

[[ $# -eq 1 && -n "$1" ]] || die "usage: provision-app-db-role.sh <postgres-container>"
container=$1
sql=$(dirname -- "${BASH_SOURCE[0]}")/provision-app-db-role.sql
[[ -r "$sql" ]] || die "provision-app-db-role.sql is missing"

app_user=${BLAZORSHOP_DB_APP_USER:-blazorshop_app}
[[ "$app_user" =~ ^[a-z_][a-z0-9_]{0,62}$ ]] || die "BLAZORSHOP_DB_APP_USER must be a plain lower-case role name"
[[ "$app_user" != blazorshop ]] || die "BLAZORSHOP_DB_APP_USER must differ from the bootstrap role blazorshop"

app_password=${BLAZORSHOP_DB_APP_PASSWORD:-}
unset BLAZORSHOP_DB_APP_PASSWORD # keep it out of the environment of docker
[[ -n "$app_password" ]] || IFS= read -rs app_password || true
# Letters and digits need no quoting in SQL, in a connection string or in an .env file.
[[ "$app_password" =~ ^[A-Za-z0-9]{32,128}$ ]] || die "the password must be 32 to 128 letters and digits (openssl rand -hex 32)"

{
    printf "\\\\set app_user '%s'\n\\\\set app_password '%s'\n" "$app_user" "$app_password"
    cat -- "$sql"
} | docker exec -i "$container" psql -X -w -q -At -U blazorshop -d blazorshop -f - ||
    die "failed; without an OK line the result is not confirmed, so run it again"
