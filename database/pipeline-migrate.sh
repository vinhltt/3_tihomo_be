#!/usr/bin/env bash
# Deploy-time schema migration on the server with EF Core migration bundles, detached from the SSH session that starts it.
# Usage (from any cwd; the script lives in <deploy-dir>/src/be/database/):
#   pipeline-migrate.sh start    <environment> <run-id> <db-key>...  start a detached run, return at once
#   pipeline-migrate.sh rollback <environment> <run-id> <db-key> <target-MigrationId>
#                                     check the target without the database (refused: exit 2, no run), then start a
#                                     detached rollback of <db-key> to <target-MigrationId>, return at once
#   pipeline-migrate.sh wait     <environment> <run-id>              print the run log until it ends; exit with its code
#                                                                    (exit 1, step=died, when the run died without one)
#   pipeline-migrate.sh run | run-rollback ...                       the detached bodies (started by start / rollback)
# Inputs: <deploy-dir>/.env with COMPOSE_PROJECT_NAME and <KEY>_DB_CONNECTION_STRING='...' (one pair of single quotes);
#         <deploy-dir>/migration-bundles/<db>.efbundle (executable), <db>.migrations.txt and <db>.irreversible.txt,
#         built by database/build-bundles.sh; ALLOW_INTEGRITY_DOWN=1 in the environment of "rollback" to roll
#         corefinance back before 20261007120000_EnforceExpectedTransactionIntegrity.
# State:  <DEPLOY_PATH>/.migrate/<environment>/ shared by every branch deploying to that environment, where
#         <deploy-dir> = <DEPLOY_PATH>/deploy_<DEPLOY_BRANCH> (DEPLOY_BRANCH from .env; it may contain "/"):
#         lock, <run-id>.log, <run-id>.status (exit code), <run-id>.pid (pid of the detached run),
#         <run-id>.result on failure only: "db=<db-key|-> step=<step> version=<MigrationId|none|unknown> failed=<MigrationId|->"
#         step: lock | precheck (docker, .env, network, image pull, bundle files, history, rollback target) | migrate |
#         rollback | died; version: last MigrationId applied; failed: the MigrationId the bundle was applying (migrate)
#         or reverting (rollback) when it failed.
# A run waits for the previous run of the same environment (flock), then pass 1 checks every DB (connection string,
# bundle files, every MigrationId of __EFMigrationsHistory listed in <db>.migrations.txt) and only then pass 2 runs each
# bundle in a read-only runtime-deps container on the DB network. Each migration runs in its own transaction and the
# bundle locks __EFMigrationsHistory, so concurrent bundles never apply a migration twice.
# Exit: 0 done; 1 failure; 2 usage error or rollback refused. Never prints connection strings; no set -x.
set -uo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
SELF="$HERE/$(basename "${BASH_SOURCE[0]}")"
DEPLOY_DIR=$(cd "$HERE/../../.." && pwd)
BUNDLES="$DEPLOY_DIR/migration-bundles"
KEEP_LOGS=20
# Runs the self-contained linux-x64 bundles (receives a live connection string): pinned by digest, 10.0 on 2026-12-12.
RUNTIME_IMAGE=mcr.microsoft.com/dotnet/runtime-deps:10.0@sha256:b1a0b1e8116082810ca5962a25a5fbbbc5c1254562305454f6747122dbf25545
INTEGRITY_ID=20261007120000_EnforceExpectedTransactionIntegrity
Q_STATE="SELECT (to_regclass('\"__EFMigrationsHistory\"') IS NOT NULL)::int || ' ' || (SELECT count(*) FROM pg_catalog.pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema'))"
Q_IDS='SELECT migration_id FROM "__EFMigrationsHistory" ORDER BY migration_id'
# shellcheck source=lib/ef.sh
source "$HERE/lib/ef.sh"
# shellcheck source=lib/npgsql-connection.sh
source "$HERE/lib/npgsql-connection.sh"
# shellcheck source=lib/psql.sh
source "$HERE/lib/psql.sh"

usage() {
  echo "usage: pipeline-migrate.sh <start|run> <environment> <run-id> <db-key>... | wait <environment> <run-id>" \
    "| rollback <environment> <run-id> <db-key> <target-MigrationId>" >&2
  exit 2
}

cmd=${1:-}
env_name=${2:-}
run_id=${3:-}
[[ $env_name =~ ^[a-z0-9]+$ ]] || usage
[[ $run_id =~ ^[A-Za-z0-9_-]+$ ]] || usage
shift 3 2>/dev/null || usage
# The lock must be shared by every branch: strip /deploy_<branch> (the branch may hold "/") to reach DEPLOY_PATH
branch=$(grep -m1 '^DEPLOY_BRANCH=' "$DEPLOY_DIR/.env" 2>/dev/null | cut -d= -f2-)
branch=${branch#\"}
branch=${branch%\"}
if [[ -z $branch || $DEPLOY_DIR != */deploy_"$branch" ]]; then
  echo "cannot derive DEPLOY_PATH: $DEPLOY_DIR does not end with /deploy_<DEPLOY_BRANCH from .env>" >&2
  exit 1
fi
STATE="${DEPLOY_DIR%/deploy_"$branch"}/.migrate/$env_name"
LOG="$STATE/$run_id.log"
STATUS="$STATE/$run_id.status"
RESULT="$STATE/$run_id.result"
PIDFILE="$STATE/$run_id.pid"

check_dbs() {
  [[ $# -ge 1 ]] || usage
  for db in "$@"; do
    db_conn_var "$db" >/dev/null || { echo "unknown db-key: $db" >&2; exit 2; }
  done
}

# check_target_arg <target>: a MigrationId or 0, nothing else reaches a file lookup or a docker argument
check_target_arg() { [[ $1 == 0 || $1 =~ ^[0-9]+_[A-Za-z0-9]+$ ]] || usage; }

# check_target <db> <target>: the rollback checks that need no database. Prints the reason and fails when refused.
check_target() {
  local db=$1 target=$2 list="$BUNDLES/$1.migrations.txt" irr="$BUNDLES/$1.irreversible.txt" after id
  [[ $target != 0 ]] || { echo "target 0 (revert every migration) is never allowed"; return 1; }
  [[ -f $list && -f $irr ]] || { echo "migration-bundles/$db.migrations.txt or $db.irreversible.txt is missing"; return 1; }
  grep -qxF -- "$target" "$list" || { echo "$target is not a migration of the $db bundle"; return 1; }
  after=$(awk -v t="$target" 'found { print } $0 == t { found = 1 }' "$list")
  if [[ $db == corefinance && ${ALLOW_INTEGRITY_DOWN:-} != 1 ]] && grep -qxF -- "$INTEGRITY_ID" <<<"$after"; then
    echo "rolling corefinance back before $INTEGRITY_ID needs ALLOW_INTEGRITY_DOWN=1"
    return 1
  fi
  for id in $after; do
    if grep -qxF -- "$id" "$irr"; then echo "the Down range crosses $id, an irreversible (contract) migration"; return 1; fi
  done
  return 0
}

# write_file <path> <content>: atomic, so "wait" never reads a half-written status
write_file() { printf '%s\n' "$2" >"$1.tmp" && mv -f "$1.tmp" "$1"; }

# run_alive: false only when the run recorded in <run-id>.pid is gone (or its pid now belongs to another process).
# A run started before pid files existed has none and counts as alive, as before.
run_alive() {
  local pid args
  [[ -f $PIDFILE ]] || return 0
  pid=$(<"$PIDFILE")
  [[ $pid =~ ^[0-9]+$ ]] && kill -0 "$pid" 2>/dev/null || return 1
  args=$(tr '\0' ' ' <"/proc/$pid/cmdline" 2>/dev/null) || return 1
  [[ $args == *" run $env_name $run_id "* || $args == *" run-rollback $env_name $run_id "* ]]
}

# value of KEY in .env, without one outer pair of single quotes; empty when absent
env_value() {
  local line
  line=$(grep -m1 "^$1=" "$DEPLOY_DIR/.env" 2>/dev/null) || return 0
  line=${line#*=}
  if [[ $line == \'*\' && ${#line} -ge 2 ]]; then line=${line:1:${#line}-2}; fi
  printf '%s' "$line"
}

# psql_db <db> <sql>: runs one query on the database of <db> (its connection string exported); prints the rows only
psql_db() (
  local var envf
  var=$(db_conn_var "$1") && [[ -n ${!var:-} ]] && parse_npgsql "${!var}" 2>/dev/null || exit 1
  envf=$(umask 077 && mktemp) || exit 1
  trap 'rm -f "$envf"' EXIT
  write_pg_env "$envf"
  run_psql "$envf" -c "$2"
)

# last MigrationId applied to one DB as one token: "none" before the first one, "unknown" when unreadable
db_version() {
  local v
  case $(psql_db "$1" "$Q_STATE" 2>/dev/null) in
    '0 '*) printf none; return 0 ;;
    '1 '*) ;;
    *) printf unknown; return 0 ;;
  esac
  v=$(psql_db "$1" "$Q_IDS" 2>/dev/null) || { printf unknown; return 0; }
  v=${v##*$'\n'}
  [[ -n $v ]] || v=none
  [[ $v =~ ^[A-Za-z0-9_]+$ ]] || v=unknown
  printf '%s' "$v"
}

failed() { # failed <db> <step> [failed MigrationId, default -] [exit code, default 1]
  echo "[migrate] FAILED: db=$1 step=$2"
  local version=unknown
  [[ $1 != - ]] && version=$(db_version "$1")
  write_file "$RESULT" "db=$1 step=$2 version=$version failed=${3:--}"
  exit "${4:-1}"
}

# setup <what> <db>...: environment lock, docker, network, connection strings from .env, images
setup() {
  local what=$1 project db var value image
  shift
  trap 'rc=$?; rm -rf "${WORK:-}"; [[ -f $STATUS ]] || write_file "$STATUS" "$rc"' EXIT
  exec 9>"$STATE/lock"
  echo "[migrate] $what $run_id ($env_name): $*; waiting for the environment lock"
  flock -w 600 9 || failed - lock
  echo "[migrate] lock acquired"

  if ! docker ps >/dev/null 2>&1; then
    if sudo -n docker ps >/dev/null 2>&1; then
      docker() { sudo -n docker "$@"; }
      export -f docker
    else
      echo "[migrate] docker is not usable by this user (with or without sudo -n)"
      failed - precheck
    fi
  fi

  project=$(env_value COMPOSE_PROJECT_NAME)
  [[ $project =~ ^[a-z0-9_-]+$ ]] || { echo "[migrate] COMPOSE_PROJECT_NAME missing or invalid in .env"; failed - precheck; }
  export TIHOMO_DB_NETWORK="${project}_tihomo-network"
  docker network inspect "$TIHOMO_DB_NETWORK" >/dev/null 2>&1 \
    || { echo "[migrate] docker network $TIHOMO_DB_NETWORK not found"; failed - precheck; }
  # An empty connection string stops here: the bundle must never run with the design-time placeholder.
  for db in "$@"; do
    var=$(db_conn_var "$db")
    value=$(env_value "$var")
    [[ -n $value ]] || { echo "[migrate] $var missing or empty in .env"; failed "$db" precheck; }
    export "$var=$value"
  done

  for image in "$RUNTIME_IMAGE" "$PG_CLIENT_IMAGE"; do
    docker image inspect "$image" >/dev/null 2>&1 && continue
    echo "[migrate] pulling $image"
    docker pull -q "$image" >/dev/null || { echo "[migrate] cannot pull $image"; failed - precheck; }
  done
  WORK=$(umask 077 && mktemp -d) || failed - precheck
}

# precheck_db <db>: connection string, bundle files and history; sets APPLIED[<db>] (MigrationIds applied, in order)
declare -A APPLIED
precheck_db() {
  local db=$1 var err state ids id list="$BUNDLES/$1.migrations.txt" unknown=() pending=()
  var=$(db_conn_var "$db")
  err=$(parse_npgsql "${!var}" 2>&1) || { echo "[migrate] $var: $err"; failed "$db" precheck; }
  [[ -x $BUNDLES/$db.efbundle ]] || { echo "[migrate] migration-bundles/$db.efbundle missing or not executable"; failed "$db" precheck; }
  [[ -s $list && -f $BUNDLES/$db.irreversible.txt ]] \
    || { echo "[migrate] migration-bundles/$db.migrations.txt or $db.irreversible.txt missing"; failed "$db" precheck; }
  state=$(psql_db "$db" "$Q_STATE") || { echo "[migrate] cannot read the database of $db"; failed "$db" precheck; }
  case $state in
    '1 '*) ids=$(psql_db "$db" "$Q_IDS") || { echo "[migrate] cannot read __EFMigrationsHistory of $db"; failed "$db" precheck; } ;;
    '0 0') ids='' ;;
    '0 '*)
      echo "[migrate] $db has tables but no __EFMigrationsHistory (not built by EF migrations): not migrating"
      failed "$db" precheck
      ;;
    *) echo "[migrate] unexpected answer from the database of $db"; failed "$db" precheck ;;
  esac
  for id in $ids; do grep -qxF -- "$id" "$list" || unknown+=("$id"); done
  if ((${#unknown[@]})); then
    echo "[migrate] $db history holds migrations the bundle does not know (database ahead of the code, or a renamed migration): ${unknown[*]}"
    failed "$db" precheck
  fi
  while read -r id; do grep -qxF -- "$id" <<<"$ids" || pending+=("$id"); done <"$list"
  echo "[migrate] $db: $(grep -c . <<<"$ids") applied, ${#pending[@]} pending${pending[*]:+: ${pending[*]}}"
  APPLIED[$db]=$ids
}

# run_bundle <db> <migrate|rollback> [target]: runs <db>.efbundle in a read-only container on the DB network; the
# connection string goes in through a mode-600 env-file, removed right after
run_bundle() {
  local db=$1 step=$2 var envf rc word id
  var=$(db_conn_var "$db")
  envf=$(umask 077 && mktemp "$WORK/bundle.XXXXXX") || failed "$db" "$step"
  printf '%s=%s\n' "$var" "${!var}" >"$envf"
  echo "[migrate] $step $db${3:+ to $3}"
  docker run --rm --read-only --network "$TIHOMO_DB_NETWORK" --env-file "$envf" -v "$BUNDLES:/bundles:ro" \
    "$RUNTIME_IMAGE" "/bundles/$db.efbundle" ${3:+"$3"} 2>&1 | tee "$WORK/$db.out"
  rc=${PIPESTATUS[0]}
  rm -f "$envf"
  if ((rc != 0)); then
    word=Applying
    [[ $step == rollback ]] && word=Reverting
    id=$(sed -n "s/.*$word migration '\([A-Za-z0-9_]*\)'.*/\1/p" "$WORK/$db.out" | tail -n 1)
    failed "$db" "$step" "${id:--}"
  fi
}

do_run() {
  check_dbs "$@"
  setup run "$@"
  local db
  echo "[migrate] pass 1/2: precheck"
  for db in "$@"; do precheck_db "$db"; done
  echo "[migrate] pass 2/2: migrate"
  for db in "$@"; do run_bundle "$db" migrate; done
  for db in "$@"; do echo "[migrate] $db at $(db_version "$db")"; done
  echo "[migrate] OK: $*"
}

do_rollback() {
  [[ $# -eq 2 ]] || usage
  check_dbs "$1"
  check_target_arg "$2"
  local db=$1 target=$2 reason id down=()
  setup rollback "$db"
  echo "[migrate] precheck"
  precheck_db "$db"
  grep -qxF -- "$target" <<<"${APPLIED[$db]}" \
    || { echo "[migrate] rollback refused: $target is not applied to $db"; failed "$db" precheck - 2; }
  reason=$(check_target "$db" "$target") || { echo "[migrate] rollback refused: $reason"; failed "$db" precheck - 2; }
  while read -r id; do
    grep -qxF -- "$id" <<<"${APPLIED[$db]}" && down=("$id" "${down[@]}")
  done < <(awk -v t="$target" 'found { print } $0 == t { found = 1 }' "$BUNDLES/$db.migrations.txt")
  if ((${#down[@]} == 0)); then
    echo "[migrate] OK: $db is already at $target, nothing to revert"
    return 0
  fi
  echo "[migrate] Down runs, in this order: ${down[*]}"
  run_bundle "$db" rollback "$target"
  echo "[migrate] $db at $(db_version "$db")"
  echo "[migrate] OK: rollback $db to $target"
}

# launch <run|run-rollback> <args...>: starts the detached body once per run-id
launch() {
  local body=$1
  shift
  mkdir -p "$STATE" && chmod 700 "$STATE" || exit 1
  if [[ -e $LOG ]]; then echo "[migrate] run $run_id already started"; exit 0; fi
  # keep the newest logs; a run still in progress has no status yet and is never removed
  ls -1t "$STATE"/*.status 2>/dev/null | tail -n +$((KEEP_LOGS + 1)) | while read -r old; do
    rm -f "${old%.status}".{log,status,result,pid}
  done
  setsid nohup bash "$SELF" "$body" "$env_name" "$run_id" "$@" >"$LOG" 2>&1 </dev/null &
  (umask 077 && write_file "$PIDFILE" "$!")
  echo "[migrate] started ${body#run-} $run_id ($env_name): $*"
}

case $cmd in
  start)
    check_dbs "$@"
    launch run "$@"
    ;;
  rollback)
    [[ $# -eq 2 ]] || usage
    check_dbs "$1"
    check_target_arg "$2"
    reason=$(check_target "$1" "$2") || { echo "[migrate] rollback refused: $reason" >&2; exit 2; }
    launch run-rollback "$@"
    ;;
  run)
    do_run "$@"
    ;;
  run-rollback)
    do_rollback "$@"
    ;;
  wait)
    [[ $# -eq 0 ]] || usage
    [[ -f $LOG ]] || { echo "[migrate] unknown run $run_id" >&2; exit 1; }
    tail -n +1 -F "$LOG" 2>/dev/null &
    tail_pid=$!
    while [[ ! -f $STATUS ]]; do
      if ! run_alive; then
        # the run writes its status before it exits, so a status missing after it is gone will never come
        if [[ ! -f $STATUS ]]; then
          echo "[migrate] run $run_id is no longer running and left no exit status (killed?)"
          [[ -f $RESULT ]] || write_file "$RESULT" "db=- step=died version=unknown failed=-"
          write_file "$STATUS" 1
        fi
        break
      fi
      sleep 2
    done
    sleep 1
    kill "$tail_pid" 2>/dev/null
    wait "$tail_pid" 2>/dev/null
    [[ -f $RESULT ]] && echo "MIGRATE_RESULT $(cat "$RESULT")"
    exit "$(cat "$STATUS")"
    ;;
  *) usage ;;
esac
