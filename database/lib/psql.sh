#!/usr/bin/env bash
# Shared psql access for database/ scripts. The password only travels through a mode-600 env-file,
# never on argv. Source this file; it defines functions only.

DB_LIB_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
DB_TOOLS_DIR=$(cd "$DB_LIB_DIR/../tools" && pwd)

# psql client image (receives a live password): pinned by digest. 17-alpine resolved to 17.12 on 2026-12-10.
# psql 17 reads older servers. Override only for tests.
PG_CLIENT_IMAGE=${PG_CLIENT_IMAGE:-postgres:17-alpine@sha256:cc4e2396139bef278ab10859a6c70354cdf388d845381a01ca0aadce12f104c0}

# write_pg_env <out-file>: writes PGHOST/PGPORT/PGDATABASE/PGUSER/PGPASSWORD from PG_HOST, PG_PORT,
# PG_DB, PG_USER, PG_PASS (set by parse_npgsql or by the caller) into a mode-600 file.
write_pg_env() {
  local out=$1
  (
    umask 077
    printf 'PGHOST=%s\nPGPORT=%s\nPGDATABASE=%s\nPGUSER=%s\nPGPASSWORD=%s\n' \
      "$PG_HOST" "$PG_PORT" "$PG_DB" "$PG_USER" "$PG_PASS" >"$out"
  )
  chmod 600 "$out"
}

# run_psql <pg-env-file> <psql args...>: runs psql in the pinned client image; tools/ is mounted at /tools.
run_psql() {
  local envf=$1
  shift
  docker run --rm --network "${TIHOMO_DB_NETWORK:-host}" --env-file "$envf" \
    -v "$DB_TOOLS_DIR:/tools:ro" "$PG_CLIENT_IMAGE" psql -X -At -v ON_ERROR_STOP=1 "$@"
}
