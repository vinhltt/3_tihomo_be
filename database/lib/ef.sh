#!/usr/bin/env bash
# The one place that maps a db-key to its EF Core Migrations project and runs the pinned dotnet-ef tool
# (.config/dotnet-tools.json) against it. Design-time options come from the project's DesignTimeDbContextFactory,
# which reads <KEY>_DB_CONNECTION_STRING itself; nothing here takes or prints a connection string.
# Build once with ef_build, then every ef_* call runs with --no-build.
# Source this file; it defines functions only.

EF_BE_ROOT=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
EF_DBS=(identity corefinance moneymanagement planninginvestment)

# ef_service <db-key>: prints the service folder name (also the project prefix), or fails for an unknown key.
ef_service() {
  case $1 in
    identity) echo Identity ;;
    corefinance) echo CoreFinance ;;
    moneymanagement) echo MoneyManagement ;;
    planninginvestment) echo PlanningInvestment ;;
    *) return 1 ;;
  esac
}

# db_conn_var <db-key>: prints the connection-string variable name read by the project's DesignTimeDbContextFactory,
# or fails for an unknown key.
db_conn_var() {
  case $1 in
    identity) echo IDENTITY_DB_CONNECTION_STRING ;;
    corefinance) echo COREFINANCE_DB_CONNECTION_STRING ;;
    moneymanagement) echo MONEYMANAGEMENT_DB_CONNECTION_STRING ;;
    planninginvestment) echo PLANNINGINVESTMENT_DB_CONNECTION_STRING ;;
    *) return 1 ;;
  esac
}

# ef_context <db-key>: prints the fully qualified DbContext type.
ef_context() {
  case $1 in
    identity) echo Identity.Infrastructure.Data.IdentityDbContext ;;
    corefinance) echo CoreFinance.Infrastructure.CoreFinanceDbContext ;;
    moneymanagement) echo MoneyManagement.Infrastructure.MoneyManagementDbContext ;;
    planninginvestment) echo PlanningInvestment.Infrastructure.PlanningInvestmentDbContext ;;
    *) return 1 ;;
  esac
}

# ef_project_dir <db-key>: prints the Migrations project folder, relative to the be root.
ef_project_dir() {
  local svc
  svc=$(ef_service "$1") || return 1
  echo "$svc/$svc.Migrations"
}

# ef_build <db-key>...: builds the Migrations projects; build output is shown only when the build fails.
ef_build() (
  set -euo pipefail
  local db dir out
  cd "$EF_BE_ROOT"
  for db in "$@"; do
    dir=$(ef_project_dir "$db") || { echo "unknown db-key: $db" >&2; exit 2; }
    if ! out=$(dotnet build "$dir/${dir##*/}.csproj" -nologo -v q 2>&1); then
      printf '%s\n' "$out" >&2
      echo "build failed: $dir" >&2
      exit 1
    fi
  done
)

# ef_run <db-key> <dotnet-ef args...>: runs dotnet ef from the be root with --project/--startup-project set to the
# Migrations project, --context set, --no-build and --prefix-output (data lines start with "data:").
ef_run() (
  set -euo pipefail
  local db=$1 dir
  shift
  dir=$(ef_project_dir "$db") || { echo "unknown db-key: $db" >&2; exit 2; }
  cd "$EF_BE_ROOT"
  dotnet ef "$@" --project "$dir" --startup-project "$dir" --context "$(ef_context "$db")" --no-build --prefix-output
)

# ef_migrations <db-key>: prints the migration ids of the project in order, one per line (no database needed).
ef_migrations() (
  set -euo pipefail
  local out
  out=$(ef_run "$1" migrations list --no-connect 2>&1) || { printf '%s\n' "$out" >&2; exit 1; }
  printf '%s\n' "$out" | sed -n 's/^data: *//p'
)

# ef_write_pair <db-key> <MigrationId> <previous MigrationId or 0> <dir>: writes <dir>/<id>.up.sql
# (script <prev> <id>) and <dir>/<id>.down.sql (script <id> <prev>), exactly as dotnet ef generates them.
ef_write_pair() (
  set -euo pipefail
  local db=$1 id=$2 prev=$3 dir out
  dir=$(cd "$4" && pwd)
  out=$(ef_run "$db" migrations script "$prev" "$id" -o "$dir/$id.up.sql" 2>&1) || { printf '%s\n' "$out" >&2; exit 1; }
  out=$(ef_run "$db" migrations script "$id" "$prev" -o "$dir/$id.down.sql" 2>&1) || { printf '%s\n' "$out" >&2; exit 1; }
)

# ef_write_all <db-key> <dir>: writes the SQL pair of every migration of the project into <dir>.
ef_write_all() (
  set -euo pipefail
  local db=$1 dir=$2 id prev=0 ids
  ids=$(ef_migrations "$db")
  for id in $ids; do
    ef_write_pair "$db" "$id" "$prev" "$dir"
    prev=$id
  done
)
