#!/usr/bin/env bash
# One-time switch of a live database from EF Core migrations to Flyway. Safe to run on every deploy.
# Usage: cutover.sh <db-key>    (same inputs as migrate.sh: <KEY>_DB_CONNECTION_STRING, TIHOMO_DB_NETWORK;
#                               unset ones are read from <be-root>/.env, see lib/dotenv.sh)
#   flyway_schema_history exists          -> "already cut over", exit 0
#   public schema has no table            -> "empty schema, migrate will apply V1", exit 0
#   tables but no flyway_schema_history   -> precheck, expected DB from V1, drift check, seed check
#                                            (identity), then flyway baseline at version 1
# Exit: 0 ok; 1 a check failed or a connection/Docker error (nothing written to the live DB); 2 bad db-key.
set -uo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=lib/flyway.sh
source "$HERE/lib/flyway.sh"
# shellcheck source=lib/psql.sh
source "$HERE/lib/psql.sh"
# shellcheck source=lib/dotenv.sh
source "$HERE/lib/dotenv.sh"

db=${1:-}
if ! var=$(db_conn_var "$db"); then echo "usage: cutover.sh <identity|corefinance|moneymanagement|planninginvestment>" >&2; exit 2; fi

# Last EF Core migration of each database; the live history must end exactly here before cutover.
case $db in
  identity) last_ef=20261005142618_UpgradeOpenIddictTokenType ;;
  corefinance) last_ef=20261106090000_AddDebtLinkageToTransactionsAndExpectedTransactions ;;
  moneymanagement) last_ef=20250623002246_UpdatePendingChanges ;;
  planninginvestment) last_ef=20261106100000_AddDebtLifecycleAndPaymentHistory ;;
esac

load_db_env "$db"
NET=${TIHOMO_DB_NETWORK:-host}
# Extensions the live DB may have that V1 does not (space-separated names). uuid-ossp comes from the DB
# provisioning script. Adding a name here is a schema change: review it like one.
readonly TOLERATED_LIVE_EXTENSIONS="uuid-ossp"
log() { echo "[cutover:$db] $*"; }
fail() { log "$2"; log "CUTOVER FAILED at step $1"; exit 1; }

cname=''
work=''
cleanup() {
  [[ -n $cname ]] && docker rm -f "$cname" >/dev/null 2>&1
  [[ -n $work ]] && rm -rf "$work"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
trap 'exit 129' HUP

# Remove temp containers left by an earlier run that was killed before its trap ran.
# A loop, so each removal goes through the current docker command (pipeline-migrate.sh wraps it in sudo -n).
for id in $(docker ps -aq --filter "name=^thm25-cutover-$db-"); do docker rm -f "$id" >/dev/null 2>&1; done

if [[ -z ${!var:-} ]]; then echo "missing environment variable: $var" >&2; exit 1; fi
parse_npgsql "${!var}" || { echo "invalid $var" >&2; exit 1; }
work=$(umask 077 && mktemp -d)
live_env="$work/live.pgenv"
write_pg_env "$live_env"

# --- state -----------------------------------------------------------------------------------------
state=$(run_psql "$live_env" -c "SELECT (to_regclass('public.flyway_schema_history') IS NOT NULL)::text || '|' ||
  (SELECT count(*) FROM pg_tables WHERE schemaname = 'public')::text") || fail 0 "cannot read live database state"
case $state in
  true\|*) log "already cut over"; exit 0 ;;
  false\|0) log "empty schema, migrate will apply V1"; exit 0 ;;
  false\|*) log "EF-managed schema (${state#*|} tables), starting cutover" ;;
  *) fail 0 "unexpected state reply" ;;
esac

# --- step 1: precheck EF history --------------------------------------------------------------------
actual_ef=$(run_psql "$live_env" -c 'SELECT max(migration_id) FROM public."__EFMigrationsHistory"' 2>/dev/null) ||
  fail 1 "cannot read __EFMigrationsHistory"
[[ $actual_ef == "$last_ef" ]] || fail 1 "last EF migration is '$actual_ef', expected '$last_ef'"
log "step 1 ok: EF history ends at $last_ef"

# --- step 2: expected database from V1 -------------------------------------------------------------
ver=$(run_psql "$live_env" -c 'SHOW server_version_num') || fail 2 "cannot read server version"
[[ $ver =~ ^[0-9]+$ ]] || fail 2 "unexpected server version"
major=$((ver / 10000))
image="postgres:$major-alpine"
docker image inspect "$image" >/dev/null 2>&1 || docker pull -q "$image" >/dev/null || fail 2 "cannot pull $image"

tmp_pass=$(head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n')
printf 'POSTGRES_PASSWORD=%s\nPOSTGRES_DB=expected\n' "$tmp_pass" >"$work/tmp.env"
cname="thm25-cutover-$db-$(head -c 4 /dev/urandom | od -An -tx1 | tr -d ' \n')"
if [[ $NET == host ]]; then
  docker run -d --name "$cname" --env-file "$work/tmp.env" -p 127.0.0.1::5432 "$image" >/dev/null || fail 2 "cannot start expected database"
  exp_host=127.0.0.1
  exp_port=$(docker port "$cname" 5432/tcp | head -n1) && exp_port=${exp_port##*:}
else
  docker run -d --name "$cname" --network "$NET" --env-file "$work/tmp.env" "$image" >/dev/null || fail 2 "cannot start expected database"
  exp_host=$cname
  exp_port=5432
fi
for _ in $(seq 1 60); do
  docker exec "$cname" pg_isready -q -h 127.0.0.1 -U postgres 2>/dev/null && break
  sleep 1
done
docker exec "$cname" pg_isready -q -h 127.0.0.1 -U postgres 2>/dev/null || fail 2 "expected database did not start"

(
  export "$var=Host=$exp_host;Port=$exp_port;Database=expected;Username=postgres;Password=$tmp_pass"
  run_flyway "$db" migrate >"$work/flyway-expected.log" 2>&1
) || { cat "$work/flyway-expected.log" >&2; fail 2 "V1 does not apply to an empty database"; }
log "step 2 ok: expected database built from V1 on $image"

PG_HOST=$exp_host PG_PORT=$exp_port PG_DB=expected PG_USER=postgres PG_PASS=$tmp_pass write_pg_env "$work/expected.pgenv"

# --- step 3: drift ---------------------------------------------------------------------------------
# The only tolerated drift is an extension in TOLERATED_LIVE_EXTENSIONS that only the live DB has. awk reads the
# whole diff before deciding, so the result does not depend on its length.
bash "$HERE/tools/schema-diff.sh" "$work/expected.pgenv" "$live_env" >"$work/diff.out"
rc=$?
sed "s/^/[cutover:$db] /" "$work/diff.out"
if ((rc == 1)) && awk -v allow="$TOLERATED_LIVE_EXTENSIONS" '
  BEGIN { n = split(allow, names, " "); for (i = 1; i <= n; i++) ok["EXTRA in live: extension " names[i]] = 1 }
  /^(MISSING|EXTRA) in live: / { if ($0 in ok) seen = 1; else other = 1 }
  END { exit !(seen && !other) }' "$work/diff.out"; then
  log "only allowlisted extensions extra in live; tolerated"
  rc=0
fi
case $rc in
  0) log "step 3 ok: live schema matches V1" ;;
  1) fail 3 "live schema differs from V1" ;;
  *) fail 3 "schema listing failed" ;;
esac

# --- step 4: seed (identity only) ------------------------------------------------------------------
if [[ $db == identity ]]; then
  run_psql "$work/expected.pgenv" -f /tools/seed-listing.sql >"$work/seed.exp" || fail 4 "cannot read expected seed"
  run_psql "$live_env" -f /tools/seed-listing.sql >"$work/seed.live" || fail 4 "cannot read live seed"
  [[ -s $work/seed.exp ]] || fail 4 "expected seed listing is empty"
  LC_ALL=C sort -u "$work/seed.exp" -o "$work/seed.exp"
  LC_ALL=C sort -u "$work/seed.live" -o "$work/seed.live"
  missing=$(LC_ALL=C comm -23 "$work/seed.exp" "$work/seed.live")
  if [[ -n $missing ]]; then
    while IFS= read -r line; do log "SEED MISSING in live: $line"; done <<<"$missing"
    fail 4 "seed rows missing in live"
  fi
  log "step 4 ok: $(wc -l <"$work/seed.exp") seed rows present"
fi

# --- step 5: baseline ------------------------------------------------------------------------------
run_flyway "$db" baseline -baselineVersion=1 -baselineDescription=cutover-from-efcore >"$work/baseline.log" 2>&1 ||
  { cat "$work/baseline.log" >&2; fail 5 "flyway baseline failed"; }
run_flyway "$db" info >"$work/info.log" 2>&1 || { cat "$work/info.log" >&2; fail 5 "flyway info failed"; }
grep -Eq '\|[[:space:]]*1[[:space:]]*\|[[:space:]]*cutover-from-efcore.*\|[[:space:]]*Baseline[[:space:]]*\|' "$work/info.log" ||
  { cat "$work/info.log" >&2; fail 5 "baseline row not found in flyway info"; }
log "step 5 ok: baselined at version 1"
log "CUTOVER OK"
