#!/usr/bin/env bash
# Dev: bring local databases to the schema of the EF Core migrations in <Service>.Migrations (dotnet ef, no Docker).
# Usage: migrate.sh <update|list|script> <db-key>...
#   update  dotnet ef database update: apply every pending migration (latest schema)
#   list    dotnet ef migrations list: the migrations of the project, the ones not applied marked (Pending)
#   script  dotnet ef migrations script: the SQL of every migration (0 -> latest) on stdout; no database needed
# db-key: identity | corefinance | moneymanagement | planninginvestment
# Input: <KEY>_DB_CONNECTION_STRING (Npgsql format) per DB, read by the project's DesignTimeDbContextFactory (update, list).
#        Unset ones are read from <be-root>/.env when it exists (lib/dotenv.sh); the environment always wins.
# Needs the pinned dotnet-ef tool: run "dotnet tool restore" once in the be root. The deploy does not use this script:
# it runs migration bundles (build-bundles.sh, pipeline-migrate.sh).
# Exit: 0 all DBs succeeded; 1 dotnet ef error or missing connection string; 2 invalid command or db-key.
set -euo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=lib/ef.sh
source "$HERE/lib/ef.sh"
# shellcheck source=lib/dotenv.sh
source "$HERE/lib/dotenv.sh"

usage() { echo "usage: migrate.sh <update|list|script> <db-key>..." >&2; exit 2; }

cmd=${1:-}
case $cmd in
  update | list | script) ;;
  *) echo "command not allowed" >&2; usage ;;
esac
shift
[[ $# -ge 1 ]] || usage
for db in "$@"; do
  db_conn_var "$db" >/dev/null || { echo "unknown db-key: $db" >&2; exit 2; }
done
load_db_env "$@"

# The factory falls back to a placeholder when the variable is empty: never let update/list connect with it.
if [[ $cmd != script ]]; then
  for db in "$@"; do
    var=$(db_conn_var "$db")
    [[ -n ${!var:-} ]] || { echo "missing environment variable: $var" >&2; exit 1; }
  done
fi

ef_build "$@"
tmp=$(mktemp)
trap 'rm -f "$tmp"' EXIT
for db in "$@"; do
  echo "== ef $cmd $db" >&2
  rc=0
  case $cmd in
    update) ef_run "$db" database update || rc=$? ;;
    list) ef_run "$db" migrations list || rc=$? ;;
    script) ef_run "$db" migrations script -o "$tmp" >/dev/null && cat "$tmp" || rc=$? ;;
  esac
  if ((rc != 0)); then
    echo "dotnet ef $cmd failed for $db (exit $rc)" >&2
    [[ $cmd == update ]] && echo "a database built by the old V1__baseline.sql scripts has no __EFMigrationsHistory: rebuild the local database (see .env.example)" >&2
    exit 1
  fi
done
