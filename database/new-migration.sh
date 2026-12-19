#!/usr/bin/env bash
# new-migration.sh <db-key> <MigrationName>: adds an EF Core migration to <Service>.Migrations/Migrations (namespace
# <Service>.Infrastructure.Migrations) and writes its database/<db>/<MigrationId>.up.sql/.down.sql pair.
# Commit the model change, the migration, the snapshot and the SQL pair together. No database is needed.
# Exit 0 done, 1 on failure, 2 on usage error.
set -euo pipefail
DB_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=lib/ef.sh
source "$DB_DIR/lib/ef.sh"

usage() { echo "usage: new-migration.sh <$(IFS='|'; echo "${EF_DBS[*]}")> <MigrationName>" >&2; exit 2; }
[[ $# -eq 2 ]] || usage
db=$1 name=$2
svc=$(ef_service "$db") || usage
[[ $name =~ ^[A-Z][A-Za-z0-9]*$ ]] || { echo "migration name must be PascalCase (letters and digits): $name" >&2; exit 2; }
proj=$(ef_project_dir "$db")

shopt -s nullglob
existing=("$EF_BE_ROOT/$proj/Migrations/"*_"$name".cs)
if ((${#existing[@]})); then
  echo "a migration named $name already exists: $proj/Migrations/${existing[0]##*/}" >&2
  exit 1
fi

ef_build "$db"
if ! out=$(ef_run "$db" migrations add "$name" --output-dir Migrations --namespace "$svc.Infrastructure.Migrations" 2>&1); then
  printf '%s\n' "$out" | grep -E '^(error|info):' >&2 || true
  echo "dotnet ef migrations add failed for $proj" >&2
  exit 1
fi
ef_build "$db"

ids=$(ef_migrations "$db")
id=$(grep -E "^[0-9]+_$name\$" <<<"$ids" | tail -n 1) || true
[[ -n $id ]] || { echo "migration $name not found in migrations list of $proj" >&2; exit 1; }
prev=$(grep -B 1 -xF -- "$id" <<<"$ids" | head -n 1)
[[ $prev != "$id" ]] || prev=0

mkdir -p "$DB_DIR/$db"
ef_write_pair "$db" "$id" "$prev" "$DB_DIR/$db"
echo "created: $proj/Migrations/$id.cs, $id.Designer.cs (snapshot updated), database/$db/$id.up.sql, database/$db/$id.down.sql"
echo "next: review the SQL, then run bash database/check-migrations.sh"
