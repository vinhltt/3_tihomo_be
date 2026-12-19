#!/usr/bin/env bash
# check-migrations.sh [--write]: the EF Core migration gate for the four databases. CI
# (.github/workflows/migrations-check.yml) runs this same command; run it locally before a PR.
#   (1) dotnet ef migrations has-pending-model-changes is clean;
#   (2) migrations list --no-connect maps 1-1 to database/<db>/<MigrationId>.up.sql/.down.sql (only these two suffixes);
#   (3) every .up.sql/.down.sql is byte-equal to a fresh dotnet ef migrations script (up = <prev> <id>, down = <id> <prev>);
#   (4) with BASE_REF set: no migration .cs file was modified, deleted or renamed between merge-base(BASE_REF, HEAD) and
#       HEAD (*ModelSnapshot.cs excepted);
#   (5) no Down() in a migration .cs file contains throw.
# --write regenerates every SQL pair in database/<db>/ instead of comparing (3): after an EF Core upgrade, or to add a
# missing pair. No database is needed. Exit 0 clean, 1 on a finding (file and fix command printed), 2 on usage error.
set -euo pipefail
DB_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=lib/ef.sh
source "$DB_DIR/lib/ef.sh"

mode=check
if [[ $# -eq 1 && $1 == --write ]]; then
  mode=write
elif [[ $# -ne 0 ]]; then
  echo "usage: check-migrations.sh [--write]" >&2
  exit 2
fi

FINDINGS=0
finding() { FINDINGS=$((FINDINGS + 1)); echo "FAIL $*" >&2; }
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
shopt -s nullglob

# Migration .cs files of the four projects, relative to the be root.
cd "$EF_BE_ROOT"
mig_files=()
for db in "${EF_DBS[@]}"; do mig_files+=("$(ef_project_dir "$db")"/Migrations/*.cs); done

# (5) A throw in Down() breaks "migrations script <id> <prev>", so its .down.sql could not be generated.
throws=
if ((${#mig_files[@]})); then
  throws=$(awk '
    FNR == 1 { inside = 0 }
    !inside && /override void Down[(]/ { inside = 1; depth = 0; opened = 0 }
    inside {
      line = $0; sub(/\/\/.*/, "", line)
      if (line ~ /(^|[^A-Za-z0-9_])throw([^A-Za-z0-9_]|$)/) print FILENAME ":" FNR
      o = gsub(/[{]/, "", line); c = gsub(/[}]/, "", line)
      depth += o - c; if (o > 0) opened = 1
      if ((opened && depth <= 0) || (!opened && line ~ /;[[:space:]]*$/)) inside = 0
    }' "${mig_files[@]}")
fi
for loc in $throws; do
  # shellcheck disable=SC2016
  finding "(5) $loc: Down() throws, but dotnet ef migrations script calls Down() to write .down.sql." \
    'For a contract migration use: migrationBuilder.Sql("DO $$ BEGIN RAISE EXCEPTION '"'"'irreversible: <MigrationId>'"'"'; END $$;");'
done

# (4) A migration that reached the target branch is never edited, renamed or deleted (EF has no checksum).
if [[ -n ${BASE_REF:-} ]]; then
  if ! base=$(git merge-base "$BASE_REF" HEAD 2>/dev/null); then
    finding "(4) cannot resolve merge-base of BASE_REF ($BASE_REF) and HEAD; fetch the target branch (git fetch origin) or unset BASE_REF"
  else
    specs=()
    for db in "${EF_DBS[@]}"; do specs+=("$(ef_project_dir "$db")/Migrations/*.cs"); done
    specs+=(':(exclude)*ModelSnapshot.cs')
    changes=$(git diff -M --name-status --diff-filter=MDR "$base" HEAD -- "${specs[@]}")
    while IFS=$'\t' read -r status path _; do
      [[ -n $status ]] || continue
      case $status in M*) what=modified ;; D*) what=deleted ;; *) what=renamed ;; esac
      finding "(4) $path: $what, but it exists on $BASE_REF; restore it from $BASE_REF and fix the mistake with a new migration: bash database/new-migration.sh <db-key> <MigrationName>"
    done <<<"$changes"
  fi
else
  echo "skip (4): BASE_REF is not set (example: BASE_REF=origin/develop bash database/check-migrations.sh)"
fi

ef_build "${EF_DBS[@]}"

for db in "${EF_DBS[@]}"; do
  echo "== $db"
  proj=$(ef_project_dir "$db")
  sql_dir="$DB_DIR/$db"

  # (1)
  if ! out=$(ef_run "$db" migrations has-pending-model-changes 2>&1); then
    printf '%s\n' "$out" | grep -E '^(error|info):' >&2 || true
    finding "(1) $proj: the model has changes without a migration; add one: bash database/new-migration.sh $db <MigrationName>"
  fi

  if ! ids=$(ef_migrations "$db"); then
    finding "(2) $proj: dotnet ef migrations list failed"
    continue
  fi

  # (3) generate, then compare; --write generates in place instead
  if [[ $mode == write ]]; then
    mkdir -p "$sql_dir"
    ef_write_all "$db" "$sql_dir"
  else
    mkdir "$TMP/$db"
    ef_write_all "$db" "$TMP/$db"
    for f in "$TMP/$db"/*.sql; do
      name=${f##*/}
      if [[ -f $sql_dir/$name ]] && ! cmp -s "$f" "$sql_dir/$name"; then
        finding "(3) database/$db/$name differs from dotnet ef migrations script output (generated files are never hand-edited); regenerate: bash database/check-migrations.sh --write"
      fi
    done
  fi

  # (2)
  for id in $ids; do
    for ext in up down; do
      [[ -f $sql_dir/$id.$ext.sql ]] ||
        finding "(2) database/$db/$id.$ext.sql is missing; generate it: bash database/check-migrations.sh --write"
    done
  done
  for f in "$sql_dir"/*.up.sql "$sql_dir"/*.down.sql; do
    name=${f##*/}
    id=${name%.*.sql}
    grep -qxF -- "$id" <<<"$ids" ||
      finding "(2) database/$db/$name: no migration $id in $proj/Migrations; delete the file or restore the migration"
  done
done

if ((FINDINGS)); then
  echo "check-migrations: $FINDINGS finding(s)" >&2
  exit 1
fi
echo "check-migrations: OK"
