#!/usr/bin/env bash
# build-bundles.sh <out-dir>: builds, for each of the four databases, the files pipeline-migrate.sh reads on the server
# (<deploy-dir>/migration-bundles/), into <out-dir>:
#   <db>.efbundle          dotnet ef migrations bundle --self-contained -r linux-x64: applies the pending migrations, or
#                          migrates to the MigrationId given as its argument; connection from <KEY>_DB_CONNECTION_STRING
#   <db>.migrations.txt    the MigrationIds of the bundle in order (dotnet ef migrations list --no-connect)
#   <db>.irreversible.txt  the MigrationIds whose database/<db>/<MigrationId>.down.sql holds the "irreversible:" marker
#                          of a contract migration (may be empty); pipeline-migrate.sh rollback refuses to cross them
# CI and dev run this same command. No database is needed; run "dotnet tool restore" once in the be root first.
# Exit 0 built, 1 on failure (the failing db and output printed), 2 on usage error.
set -euo pipefail
DB_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=lib/ef.sh
source "$DB_DIR/lib/ef.sh"

[[ $# -eq 1 && -n $1 ]] || { echo "usage: build-bundles.sh <out-dir>" >&2; exit 2; }
mkdir -p "$1"
out=$(cd "$1" && pwd)

ef_build "${EF_DBS[@]}"
for db in "${EF_DBS[@]}"; do
  start=$SECONDS
  ids=$(ef_migrations "$db")
  [[ -n $ids ]] || { echo "no migration in $(ef_project_dir "$db")" >&2; exit 1; }
  irreversible=()
  for id in $ids; do
    down="$DB_DIR/$db/$id.down.sql"
    [[ -f $down ]] || { echo "missing database/$db/$id.down.sql; generate it: bash database/check-migrations.sh --write" >&2; exit 1; }
    if grep -q 'irreversible:' "$down"; then irreversible+=("$id"); fi
  done
  if ! log=$(ef_run "$db" migrations bundle --self-contained -r linux-x64 -o "$out/$db.efbundle" --force 2>&1); then
    printf '%s\n' "$log" >&2
    echo "dotnet ef migrations bundle failed for $db" >&2
    exit 1
  fi
  printf '%s\n' "$ids" >"$out/$db.migrations.txt"
  printf '%s' "${irreversible[@]/%/$'\n'}" >"$out/$db.irreversible.txt"
  echo "$db: $(wc -l <"$out/$db.migrations.txt") migrations, ${#irreversible[@]} irreversible," \
    "bundle $(stat -c %s "$out/$db.efbundle") bytes, $((SECONDS - start)) s"
done
