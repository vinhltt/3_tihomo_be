#!/usr/bin/env bash
# Deploy-time schema migration on the server, detached from the SSH session that starts it.
# Usage (from any cwd; the script lives in <deploy-dir>/src/be/database/):
#   pipeline-migrate.sh start <environment> <run-id> <db-key>...  start a detached run, return at once
#   pipeline-migrate.sh wait  <environment> <run-id>              print the run log until it ends; exit with its code
#                                                                 (exit 1, step=died, when the run died without one)
#   pipeline-migrate.sh run   <environment> <run-id> <db-key>...  the detached body (started by "start")
# Inputs: <deploy-dir>/.env with COMPOSE_PROJECT_NAME and <KEY>_DB_CONNECTION_STRING='...' (one pair of single quotes).
# State:  <DEPLOY_PATH>/.migrate/<environment>/ shared by every branch deploying to that environment, where
#         <deploy-dir> = <DEPLOY_PATH>/deploy_<DEPLOY_BRANCH> (DEPLOY_BRANCH from .env; it may contain "/"):
#         lock, <run-id>.log, <run-id>.status (exit code), <run-id>.result (db= step= version=, on failure only),
#         <run-id>.pid (pid of the detached run).
# A run waits for the previous run of the same environment (flock), then: pass 1 cutover.sh for every DB,
# pass 2 migrate.sh validate + info for every DB, pass 3 migrate.sh migrate per DB, then info.
# Never prints connection strings; no set -x.
set -uo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
SELF="$HERE/$(basename "${BASH_SOURCE[0]}")"
DEPLOY_DIR=$(cd "$HERE/../../.." && pwd)
KEEP_LOGS=20

usage() { echo "usage: pipeline-migrate.sh <start|run> <environment> <run-id> <db-key>... | wait <environment> <run-id>" >&2; exit 2; }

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
    case $db in
      identity | corefinance | moneymanagement | planninginvestment) ;;
      *) echo "unknown db-key: $db" >&2; exit 2 ;;
    esac
  done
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
  [[ $args == *" run $env_name $run_id "* ]]
}

# value of KEY in .env, without one outer pair of single quotes; empty when absent
env_value() {
  local line
  line=$(grep -m1 "^$1=" "$DEPLOY_DIR/.env" 2>/dev/null) || return 0
  line=${line#*=}
  if [[ $line == \'*\' && ${#line} -ge 2 ]]; then line=${line:1:${#line}-2}; fi
  printf '%s' "$line"
}

# current Flyway version of one DB as one token: "none" before the first Flyway version, "unknown" when unreadable
db_version() {
  local v
  v=$(bash "$HERE/migrate.sh" info "$1" 2>/dev/null | sed -n 's/^Schema version: *//p' | tail -n1)
  case $v in
    '<< Empty Schema >>') v=none ;;
    '' | *[!0-9.]*) v=unknown ;;
  esac
  printf '%s' "$v"
}

failed() { # failed <db> <step>
  echo "[migrate] FAILED: db=$1 step=$2"
  local version=unknown
  [[ $1 != - ]] && version=$(db_version "$1")
  write_file "$RESULT" "db=$1 step=$2 version=$version"
  exit 1
}

do_run() {
  check_dbs "$@"
  trap 'rc=$?; [[ -f $STATUS ]] || write_file "$STATUS" "$rc"' EXIT
  exec 9>"$STATE/lock"
  echo "[migrate] run $run_id ($env_name): $*; waiting for the environment lock"
  flock -w 600 9 || failed - lock
  echo "[migrate] lock acquired"

  if ! docker ps >/dev/null 2>&1; then
    if sudo -n docker ps >/dev/null 2>&1; then
      docker() { sudo -n docker "$@"; }
      export -f docker
    else
      echo "[migrate] docker is not usable by this user (with or without sudo -n)"
      failed - docker
    fi
  fi

  local project db var value
  project=$(env_value COMPOSE_PROJECT_NAME)
  [[ $project =~ ^[a-z0-9_-]+$ ]] || { echo "[migrate] COMPOSE_PROJECT_NAME missing or invalid in .env"; failed - env; }
  export TIHOMO_DB_NETWORK="${project}_tihomo-network"
  docker network inspect "$TIHOMO_DB_NETWORK" >/dev/null 2>&1 \
    || { echo "[migrate] docker network $TIHOMO_DB_NETWORK not found"; failed - network; }
  for db in "$@"; do
    var="$(printf '%s' "$db" | tr '[:lower:]' '[:upper:]')_DB_CONNECTION_STRING"
    value=$(env_value "$var")
    [[ -n $value ]] || { echo "[migrate] $var missing in .env"; failed "$db" env; }
    export "$var=$value"
  done

  # shellcheck source=lib/flyway.sh
  source "$HERE/lib/flyway.sh"
  # shellcheck source=lib/psql.sh
  source "$HERE/lib/psql.sh"
  local image
  for image in "$FLYWAY_IMAGE" "$PG_CLIENT_IMAGE"; do
    docker image inspect "$image" >/dev/null 2>&1 && continue
    echo "[migrate] pulling $image"
    docker pull -q "$image" >/dev/null || { echo "[migrate] cannot pull $image"; failed - pull; }
  done

  echo "[migrate] pass 1/3: cutover"
  for db in "$@"; do bash "$HERE/cutover.sh" "$db" || failed "$db" cutover; done
  echo "[migrate] pass 2/3: validate + info (Pending = scripts this run applies)"
  for db in "$@"; do
    bash "$HERE/migrate.sh" validate "$db" || failed "$db" validate
    bash "$HERE/migrate.sh" info "$db" || failed "$db" info
  done
  echo "[migrate] pass 3/3: migrate"
  for db in "$@"; do bash "$HERE/migrate.sh" migrate "$db" || failed "$db" migrate; done
  for db in "$@"; do bash "$HERE/migrate.sh" info "$db" || failed "$db" info; done
  echo "[migrate] OK: $*"
}

case $cmd in
  start)
    check_dbs "$@"
    mkdir -p "$STATE" && chmod 700 "$STATE" || exit 1
    if [[ -e $LOG ]]; then echo "[migrate] run $run_id already started"; exit 0; fi
    # keep the newest logs; a run still in progress has no status yet and is never removed
    ls -1t "$STATE"/*.status 2>/dev/null | tail -n +$((KEEP_LOGS + 1)) | while read -r old; do
      rm -f "${old%.status}".{log,status,result,pid}
    done
    setsid nohup bash "$SELF" run "$env_name" "$run_id" "$@" >"$LOG" 2>&1 </dev/null &
    (umask 077 && write_file "$PIDFILE" "$!")
    echo "[migrate] started run $run_id ($env_name): $*"
    ;;
  run)
    do_run "$@"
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
          [[ -f $RESULT ]] || write_file "$RESULT" "db=- step=died version=unknown"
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
