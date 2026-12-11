#!/usr/bin/env bash
# Apply SQL schema scripts with Flyway. Usage: migrate.sh <migrate|info|validate> <db-key>...
# db-key: identity | corefinance | moneymanagement | planninginvestment
# Input: <KEY>_DB_CONNECTION_STRING (Npgsql format) per DB; TIHOMO_DB_NETWORK (docker network, default host).
#        Unset ones are read from <be-root>/.env when it exists (lib/dotenv.sh); the environment always wins.
# Exit: 0 all DBs succeeded; 1 Flyway error or missing connection string; 2 invalid command or db-key.
set -euo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=lib/flyway.sh
source "$HERE/lib/flyway.sh"
# shellcheck source=lib/dotenv.sh
source "$HERE/lib/dotenv.sh"

usage() { echo "usage: migrate.sh <migrate|info|validate> <db-key>..." >&2; exit 2; }

cmd=${1:-}
case $cmd in
  migrate | info | validate) ;;
  *) echo "command not allowed" >&2; usage ;;
esac
shift
[[ $# -ge 1 ]] || usage
for db in "$@"; do
  db_conn_var "$db" >/dev/null || { echo "unknown db-key: $db" >&2; exit 2; }
done
load_db_env "$@"

for db in "$@"; do
  echo "== flyway $cmd $db"
  rc=0
  run_flyway "$db" "$cmd" || rc=$?
  if ((rc != 0)); then
    echo "flyway $cmd failed for $db (exit $rc)" >&2
    exit "$rc"
  fi
done
