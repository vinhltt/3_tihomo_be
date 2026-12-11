#!/usr/bin/env bash
# load_db_env <db-key>...: fill the connection-string variables of the given db-keys and TIHOMO_DB_NETWORK from
# <be-root>/.env (the gitignored file next to docker-compose.infrastructure.yml; dev machines only), for each one that
# is unset or empty. A variable already set in the environment always wins, so deploy and tests are unchanged.
# The file is read as data (never sourced): last assignment wins, one outer single quote on each side is removed.
# Only those variables are read; no value is ever printed. Needs db_conn_var (lib/flyway.sh); callers validate db-keys.
# Source this file; it defines functions only.

DOTENV_FILE=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)/.env

load_db_env() {
  local db var value
  local vars=(TIHOMO_DB_NETWORK)
  [[ -f $DOTENV_FILE ]] || return 0
  for db in "$@"; do
    var=$(db_conn_var "$db") || return 1
    vars+=("$var")
  done
  for var in "${vars[@]}"; do
    if [[ -n ${!var:-} ]]; then continue; fi
    value=$(grep -E "^$var=" "$DOTENV_FILE" | tail -n 1 | cut -d= -f2-) || true
    value=${value#\'}
    value=${value%\'}
    if [[ -n $value ]]; then export "$var=$value"; fi
  done
  return 0
}
