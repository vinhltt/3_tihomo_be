#!/usr/bin/env bash
# Integration tests for cutover.sh. Needs Docker; starts a throwaway postgres:17.6 on loopback and removes it.
# "EF fixture" = V1 applied with psql plus a __EFMigrationsHistory table holding the last EF migration.
# Run: bash database/tests/cutover.test.sh
set -u
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
DB_DIR=$(cd "$HERE/.." && pwd)

PG=thm25-cuttest-pg
SENT='Snt9Q;k=v $HOME x  Y7'   # live password sentinel: ; = $ and spaces
TEST_TMP=$(mktemp -d)
mkdir -p "$TEST_TMP/tmp" "$TEST_TMP/shim"
export TMPDIR="$TEST_TMP/tmp"
export TIHOMO_DB_NETWORK=host
REAL_DOCKER=$(command -v docker)
cat >"$TEST_TMP/shim/docker" <<EOF
#!/usr/bin/env bash
printf '%s ' "\$@" >>"$TEST_TMP/argv.log"; printf '\n' >>"$TEST_TMP/argv.log"
exec "$REAL_DOCKER" "\$@"
EOF
chmod +x "$TEST_TMP/shim/docker"

cleanup() {
  docker rm -f "$PG" >/dev/null 2>&1
  docker ps -aq --filter 'name=^thm25-cutover-' | xargs -r docker rm -f >/dev/null 2>&1
  rm -rf "$TEST_TMP"
}
trap cleanup EXIT

PASS=0 FAIL=0
check() {  # check <name> <command...>
  local name=$1; shift
  if "$@"; then PASS=$((PASS + 1)); echo "ok   - $name"; else FAIL=$((FAIL + 1)); echo "FAIL - $name"; fi
}

admin_pass=$(head -c 12 /dev/urandom | od -An -tx1 | tr -d ' \n')
docker run -d --name "$PG" -e POSTGRES_PASSWORD="$admin_pass" -p 127.0.0.1::5432 postgres:17.6 >/dev/null
for _ in $(seq 1 60); do docker exec "$PG" pg_isready -q -h 127.0.0.1 -U postgres && break; sleep 1; done
PORT=$(docker port "$PG" 5432/tcp | head -n1); PORT=${PORT##*:}

psql_admin() { docker exec -i "$PG" psql -X -q -At -v ON_ERROR_STOP=1 -U postgres "$@"; }
printf "CREATE ROLE thm25_live LOGIN SUPERUSER PASSWORD '%s';\n" "$SENT" | psql_admin >/dev/null

last_ef() {
  case $1 in
    identity) echo 20261005142618_UpgradeOpenIddictTokenType ;;
    corefinance) echo 20261106090000_AddDebtLinkageToTransactionsAndExpectedTransactions ;;
  esac
}
new_db() { psql_admin -c "CREATE DATABASE $1 OWNER thm25_live" >/dev/null; }
ef_fixture() {  # ef_fixture <db-key> <dbname> [last-migration]
  local key=$1 name=$2 last=${3:-$(last_ef "$1")}
  new_db "$name"
  psql_admin -d "$name" <"$DB_DIR/$key/V1__baseline.sql" >/dev/null
  psql_admin -d "$name" >/dev/null <<SQL
CREATE TABLE "__EFMigrationsHistory" (migration_id character varying(150) PRIMARY KEY, product_version character varying(32) NOT NULL);
INSERT INTO "__EFMigrationsHistory" VALUES ('20250101000000_Earlier', '10.0.0'), ('$last', '10.0.0');
SQL
}
conn() { printf 'Host=127.0.0.1;Port=%s;Database=%s;Username=thm25_live;Password="%s"' "$PORT" "$1" "$SENT"; }
var_of() { case $1 in identity) echo IDENTITY_DB_CONNECTION_STRING ;; corefinance) echo COREFINANCE_DB_CONNECTION_STRING ;; esac; }

OUT="$TEST_TMP/out"
RC=0
run_cutover() {  # run_cutover <db-key> <dbname> [extra env...]
  local key=$1 name=$2; shift 2
  : >"$TEST_TMP/argv.log"
  env "$@" "$(var_of "$key")=$(conn "$name")" PATH="$TEST_TMP/shim:$PATH" bash "$DB_DIR/cutover.sh" "$key" >"$OUT" 2>&1
  RC=$?
}
run_migrate() {  # run_migrate <cmd> <db-key> <dbname>
  env "$(var_of "$2")=$(conn "$3")" bash "$DB_DIR/migrate.sh" "$1" "$2" >"$OUT.m" 2>&1
}
has_history() { [[ $(psql_admin -d "$1" -c "SELECT to_regclass('public.flyway_schema_history') IS NOT NULL") == t ]]; }
ef_rows() { psql_admin -d "$1" -c 'SELECT count(*) FROM "__EFMigrationsHistory"'; }
out_has() { grep -qF -- "$1" "$OUT"; }
no_leftover() { [[ -z $(docker ps -aq --filter 'name=^thm25-cutover-') && -z $(ls -A "$TMPDIR") ]]; }
no_leak() { [[ -s $TEST_TMP/argv.log ]] && ! grep -qF -- "$SENT" "$OUT" && ! grep -qF -- 'Snt9Q' "$TEST_TMP/argv.log"; }

echo "# 1 empty schema"
new_db c1
run_cutover identity c1
check "1 empty: exit 0 and message" eval '((RC == 0)) && out_has "empty schema, migrate will apply V1"'
check "1 empty: migrate applies V1 afterwards" eval 'run_migrate migrate identity c1 && has_history c1'
check "1 no leftovers" no_leftover

echo "# 2 EF fixture -> CUTOVER OK"
ef_fixture corefinance c2
docker create --name thm25-cutover-corefinance-old postgres:17.6 >/dev/null
before=$(ef_rows c2)
run_cutover corefinance c2
check "2 exit 0 and CUTOVER OK" eval '((RC == 0)) && out_has "CUTOVER OK"'
check "2 info shows Baseline v1" eval 'run_migrate info corefinance c2 && grep -Eq "cutover-from-efcore.*Baseline" "$OUT.m"'
check "2 migrate afterwards is up to date" eval 'run_migrate migrate corefinance c2 && grep -q "is up to date" "$OUT.m"'
check "2 __EFMigrationsHistory unchanged" eval '[[ $(ef_rows c2) == "$before" ]]'
check "2 leftover container from an earlier run removed" eval '[[ -z $(docker ps -aq --filter name=^thm25-cutover-corefinance-old$) ]]'
check "2 no secret in output or docker argv" no_leak
check "2 no leftovers" no_leftover

echo "# 3 rerun"
run_cutover corefinance c2
check "3 already cut over, exit 0" eval '((RC == 0)) && out_has "already cut over"'

echo "# 4 EF history behind"
ef_fixture corefinance c4 20261007120000_EnforceExpectedTransactionIntegrity
run_cutover corefinance c4
check "4 fails at step 1" eval '((RC == 1)) && out_has "CUTOVER FAILED at step 1"'
check "4 nothing written" eval '! has_history c4'

echo "# 5 drift"
ef_fixture corefinance c5
psql_admin -d c5 -c 'DROP INDEX public.ux_expected_template_day' -c 'ALTER TABLE public.accounts ADD COLUMN extra_col text' >/dev/null
run_cutover corefinance c5
check "5 fails at step 3" eval '((RC == 1)) && out_has "CUTOVER FAILED at step 3"'
check "5 exactly 2 drift lines" eval '[[ $(grep -cE "(MISSING|EXTRA) in live:" "$OUT") == 2 ]] && out_has "MISSING in live: index public.ux_expected_template_day" && out_has "EXTRA in live: column public.accounts.extra_col text"'
check "5 nothing written" eval '! has_history c5'
check "5 no secret in output or docker argv" no_leak
check "5 no leftovers" no_leftover

echo "# 5b extra extension only (DB provisioning, e.g. uuid-ossp)"
ef_fixture identity c5b
psql_admin -d c5b -c 'CREATE EXTENSION "uuid-ossp"' >/dev/null
run_cutover identity c5b
check "5b extra extension tolerated, CUTOVER OK" eval '((RC == 0)) && out_has "EXTRA in live: extension uuid-ossp" && out_has "CUTOVER OK" && has_history c5b'

echo "# 5c extra extension plus real drift"
ef_fixture corefinance c5c
psql_admin -d c5c -c 'CREATE EXTENSION "uuid-ossp"' -c 'ALTER TABLE public.accounts ADD COLUMN extra_col text' >/dev/null
run_cutover corefinance c5c
check "5c still fails at step 3" eval '((RC == 1)) && out_has "CUTOVER FAILED at step 3" && ! has_history c5c'

echo "# 5d drift listing larger than a pipe buffer"
ef_fixture corefinance c5d
psql_admin -d c5d -c 'CREATE EXTENSION "uuid-ossp"' -c 'DROP INDEX public.ux_expected_template_day' \
  -c 'DO $$ BEGIN FOR i IN 1..3000 LOOP EXECUTE format($f$CREATE TABLE public.pad_%s (padding_column_with_a_long_name text)$f$, i); END LOOP; END $$' >/dev/null
run_cutover corefinance c5d
check "5d diff exceeds 64 KB" eval '(( $(grep -E "^\[cutover:corefinance\] (MISSING|EXTRA) in live:" "$OUT" | wc -c) > 65536 ))'
check "5d fails at step 3, nothing written" eval '((RC == 1)) && out_has "CUTOVER FAILED at step 3" && ! out_has "tolerated" && ! has_history c5d'

echo "# 5e extra extension outside the allowlist"
ef_fixture identity c5e
psql_admin -d c5e -c 'CREATE EXTENSION pgcrypto' >/dev/null
run_cutover identity c5e
check "5e fails at step 3, nothing written" eval '((RC == 1)) && out_has "EXTRA in live: extension pgcrypto" && out_has "CUTOVER FAILED at step 3" && ! has_history c5e'

echo "# 6 seed row missing"
ef_fixture identity c6
psql_admin -d c6 -c "DELETE FROM public.roles WHERE id = '22222222-2222-2222-2222-222222222222'" >/dev/null
run_cutover identity c6
check "6 fails at step 4 with SEED MISSING" eval '((RC == 1)) && out_has "CUTOVER FAILED at step 4" && out_has "SEED MISSING in live: roles|22222222-2222-2222-2222-222222222222|Admin"'
check "6 nothing written" eval '! has_history c6'

echo "# 7 seed config changed, extra role"
ef_fixture identity c7
psql_admin -d c7 -c "UPDATE public.o_auth_clients SET redirect_uris = 'https://example.invalid/cb' WHERE id = '33333333-3333-3333-3333-333333333333'" \
  -c "INSERT INTO public.roles (id, name, description, permissions, created_at, updated_at) VALUES ('66666666-6666-6666-6666-666666666666', 'Extra', 'x', '[]', now(), now())" >/dev/null
run_cutover identity c7
check "7 CUTOVER OK" eval '((RC == 0)) && out_has "CUTOVER OK"'

echo "# 8 psql client unavailable"
ef_fixture corefinance c8
run_cutover corefinance c8 PG_CLIENT_IMAGE=thm25-no-such-image:0
check "8 non-zero exit, no CUTOVER OK" eval '((RC != 0)) && ! out_has "CUTOVER OK"'
check "8 nothing written" eval '! has_history c8'
check "8 no leftovers" no_leftover

echo "# TERM during step 2"
ef_fixture corefinance c9
env COREFINANCE_DB_CONNECTION_STRING="$(conn c9)" bash "$DB_DIR/cutover.sh" corefinance >"$OUT" 2>&1 &
pid=$!
for _ in $(seq 1 120); do [[ -n $(docker ps -q --filter 'name=^thm25-cutover-corefinance-') ]] && break; sleep 0.5; done
kill -TERM "$pid"
wait "$pid"
check "TERM: container and temp dir removed" no_leftover
check "TERM: nothing written" eval '! has_history c9'

echo "passed: $PASS, failed: $FAIL"
((FAIL == 0))
