#!/usr/bin/env bash
# run_flyway <db-key> <command> [flyway args...]: the only place that runs the Flyway image.
# Target comes from <KEY>_DB_CONNECTION_STRING (Npgsql format); to point at another database, reset
# that variable in a subshell. The password only travels through a mode-600 env-file.
# Commands: migrate, info, validate; baseline (cutover.sh only) and repair (manual break-glass over SSH).
# Source this file; it defines functions only.

FLYWAY_LIB_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
DB_ROOT_DIR=$(cd "$FLYWAY_LIB_DIR/.." && pwd)
# shellcheck source=npgsql-connection.sh
source "$FLYWAY_LIB_DIR/npgsql-connection.sh"

# Flyway OSS 13.13.0 (Apache-2.0), pinned by multi-arch index digest.
FLYWAY_IMAGE=flyway/flyway:13.13.0-alpine@sha256:ebea270d71794bf0fd2bd4d0282dd12be324d0efc0a55a81c0f654180591c124

# db_conn_var <db-key>: prints the connection-string variable name, or fails for an unknown key.
db_conn_var() {
  case $1 in
    identity) echo IDENTITY_DB_CONNECTION_STRING ;;
    corefinance) echo COREFINANCE_DB_CONNECTION_STRING ;;
    moneymanagement) echo MONEYMANAGEMENT_DB_CONNECTION_STRING ;;
    planninginvestment) echo PLANNINGINVESTMENT_DB_CONNECTION_STRING ;;
    *) return 1 ;;
  esac
}

run_flyway() (
  set -euo pipefail
  local db=${1:-} cmd=${2:-} var dir f name envf
  shift 2 || true

  if ! var=$(db_conn_var "$db"); then echo "unknown db-key: $db" >&2; exit 2; fi
  case $cmd in
    migrate | info | validate | baseline | repair) ;;
    *) echo "flyway command not allowed: $cmd" >&2; exit 2 ;;
  esac

  # Only versioned scripts may sit in a DB folder: callbacks (beforeMigrate.sql ...) and R__ scripts
  # would run without a history row or checksum.
  dir="$DB_ROOT_DIR/$db"
  [[ -d $dir ]] || { echo "missing script folder: $db" >&2; exit 2; }
  for f in "$dir"/* "$dir"/.[!.]* "$dir"/..?*; do
    [[ -e $f ]] || continue
    name=${f##*/}
    if [[ ! -f $f || ! $name =~ ^V[0-9]+__[a-z0-9_]+\.sql$ ]]; then
      echo "file not allowed in $db/: $name (expected V<n>__<snake_case>.sql)" >&2
      exit 2
    fi
  done

  if [[ -z ${!var:-} ]]; then echo "missing environment variable: $var" >&2; exit 1; fi
  parse_npgsql "${!var}" || { echo "invalid $var" >&2; exit 1; }

  umask 077
  envf=$(mktemp)
  trap 'rm -f "$envf"' EXIT
  printf '%s\n' \
    "FLYWAY_URL=jdbc:postgresql://$PG_HOST:$PG_PORT/$PG_DB" \
    "FLYWAY_USER=$PG_USER" \
    "FLYWAY_PASSWORD=$PG_PASS" \
    "FLYWAY_LOCATIONS=filesystem:/flyway/sql" \
    "FLYWAY_CLEAN_DISABLED=true" \
    "FLYWAY_BASELINE_ON_MIGRATE=false" \
    "FLYWAY_VALIDATE_MIGRATION_NAMING=true" \
    "FLYWAY_FAIL_ON_MISSING_LOCATIONS=true" \
    "FLYWAY_LOCK_RETRY_COUNT=300" \
    "FLYWAY_POSTGRESQL_TRANSACTIONAL_LOCK=false" \
    "FLYWAY_PLACEHOLDER_REPLACEMENT=false" \
    "REDGATE_DISABLE_TELEMETRY=true" \
    "FLYWAY_GROUP=true" \
    "FLYWAY_IGNORE_MIGRATION_PATTERNS=*:future,*:pending" >"$envf"

  docker run --rm --network "${TIHOMO_DB_NETWORK:-host}" --env-file "$envf" \
    -v "$dir:/flyway/sql:ro" "$FLYWAY_IMAGE" "$cmd" "$@"
)
