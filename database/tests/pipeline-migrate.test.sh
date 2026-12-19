#!/usr/bin/env bash
# Tests for pipeline-migrate.sh with a docker shim (psql answers from fake history files, fake bundle runs); no Docker,
# dotnet or database needed. The fake deploy dir holds only pipeline-migrate.sh, lib/ and migration-bundles/.
# Phase cases: (a) history in the bundle list -> bundles run; (b) unknown history id -> step=precheck, no bundle;
# (c) bundle fails -> step=migrate; (d) rollback to a target not in the list, to 0, or corefinance before the integrity
# migration without ALLOW_INTEGRITY_DOWN=1 -> exit 2, no run; (e) no connection string in output, argv or state;
# (f) one DB fails pass 1 -> no DB applied; (g) rollback across an irreversible migration -> exit 2, no run;
# (h) empty connection string -> step=precheck, no bundle; (i) bundle fails mid-way -> failed=<MigrationId>.
# Run: bash database/tests/pipeline-migrate.test.sh
set -u
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
DB_DIR=$(cd "$HERE/.." && pwd)
T=$(mktemp -d)
trap 'pkill -f "$T/" 2>/dev/null; rm -rf "$T"' EXIT
SENT='Sent1nel;Password=p4ss $HOME'

D="$T/deploy_x/src/be/database"
B="$T/deploy_x/migration-bundles"
mkdir -p "$D" "$B" "$T/shim" "$T/fake" "$T/tmp"
cp "$DB_DIR/pipeline-migrate.sh" "$D/"
cp -r "$DB_DIR/lib" "$D/"
cat >"$T/deploy_x/.env" <<EOF
COMPOSE_PROJECT_NAME=tihomo_test
DEPLOY_BRANCH="x"
IDENTITY_DB_CONNECTION_STRING='Host=db;Database=i;Username=u;Password=$SENT'
COREFINANCE_DB_CONNECTION_STRING='Host=db;Database=c;Username=u;Password=$SENT'
MONEYMANAGEMENT_DB_CONNECTION_STRING=''
EOF
I1=20250101000000_IdInit I2=20250201000000_IdContract I3=20250301000000_IdNext
C1=20250622083626_InitialCreate C2=20261007120000_EnforceExpectedTransactionIntegrity C3=20261106090000_AddDebtLinkage
printf '%s\n' "$I1" "$I2" "$I3" >"$B/identity.migrations.txt"
printf '%s\n' "$I2" >"$B/identity.irreversible.txt"
printf '%s\n' "$C1" "$C2" "$C3" >"$B/corefinance.migrations.txt"
: >"$B/corefinance.irreversible.txt"
for db in identity corefinance; do printf '#!/bin/sh\n' >"$B/$db.efbundle"; chmod +x "$B/$db.efbundle"; done

# docker shim: records argv; psql answers from $FAKE/history.<PGDATABASE> (absent: no history table, tables.<db> holds
# the table count); a bundle run records "<tag> bundle <db> [target] envmode=<mode> hasvar=<n>", then fails on request
# (FAKE_BUNDLE_FAIL=<db>, after printing FAKE_PROGRESS ids) or rewrites the history like the real bundle would.
cat >"$T/shim/docker" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$FAKE_ARGV"
[[ $1 == run ]] || exit 0
args=("$@") envf='' src='' bundle=''
for ((i = 1; i < $#; i++)); do
  case ${args[i]} in
    --env-file) envf=${args[i + 1]} ;;
    -v) src=${args[i + 1]%%:*} ;;
    /bundles/*.efbundle) bundle=${args[i]} ;;
  esac
done
if [[ " $* " == *" psql "* ]]; then
  db=$(sed -n 's/^PGDATABASE=//p' "$envf")
  [[ ${FAKE_PSQL_FAIL:-} == "$db" ]] && { echo "psql: connection refused" >&2; exit 2; }
  case ${args[-1]} in
    *to_regclass*) if [[ -f $FAKE/history.$db ]]; then echo "1 9"; else echo "0 $(cat "$FAKE/tables.$db" 2>/dev/null || echo 0)"; fi ;;
    *migration_id*) cat "$FAKE/history.$db" ;;
  esac
  exit 0
fi
db=${bundle#/bundles/}
db=${db%.efbundle}
target=${args[-1]}
[[ $target == "$bundle" ]] && target=''
pgdb=$(sed -n 's/.*Database=\([^;]*\);.*/\1/p' "$envf")
echo "${FAKE_TAG:-x} bundle $db $target envmode=$(stat -c %a "$envf") hasvar=$(grep -c '^[A-Z]*_DB_CONNECTION_STRING=' "$envf")" >>"$FAKE_CALLS"
sleep "${FAKE_SLEEP:-0}"
if [[ ${FAKE_BUNDLE_FAIL:-} == "$db" ]]; then
  word=Applying
  [[ -n $target ]] && word=Reverting
  for id in ${FAKE_PROGRESS:-}; do echo "info: $word migration '$id'."; done
  echo "fail: 42P07: relation already exists"
  exit 1
fi
if [[ -z $target ]]; then cp "$src/$db.migrations.txt" "$FAKE/history.$pgdb"; else sed "/^$target\$/q" "$src/$db.migrations.txt" >"$FAKE/history.$pgdb"; fi
exit 0
EOF
chmod +x "$T/shim/docker"
export PATH="$T/shim:$PATH" FAKE="$T/fake" FAKE_CALLS="$T/calls" FAKE_ARGV="$T/argv" TMPDIR="$T/tmp"
STATE="$T/.migrate/test"
PM="$D/pipeline-migrate.sh"
hist() { local db=$1; shift; rm -f "$FAKE/tables.$db"; printf '%s\n' "$@" | sed '/^$/d' >"$FAKE/history.$db"; }
nohist() { rm -f "$FAKE/history.$1"; echo "$2" >"$FAKE/tables.$1"; }
reset() { : >"$FAKE_CALLS"; : >"$FAKE_ARGV"; hist i "$I1"; hist c "$C1"; }

PASS=0 FAIL=0
check() { if eval "$2"; then PASS=$((PASS + 1)); echo "ok   $1"; else FAIL=$((FAIL + 1)); echo "FAIL $1"; fi; }

# 1 / (a). start returns at once; pass 1 reads both histories before any bundle runs; wait prints the log and exits 0
reset
t0=$SECONDS
FAKE_SLEEP=2 bash "$PM" start test r1 identity corefinance >/dev/null
check "1 start returns immediately" "(( SECONDS - t0 <= 1 ))"
out=$(bash "$PM" wait test r1); rc=$?
check "1 wait exits 0" "[[ $rc -eq 0 ]]"
check "1 wait prints the run log" "grep -q 'OK: identity corefinance' <<<\"\$out\""
check "a history in the list: both bundles run, without a target" "grep -qx 'x bundle identity  envmode=600 hasvar=1' \"$FAKE_CALLS\" && grep -qx 'x bundle corefinance  envmode=600 hasvar=1' \"$FAKE_CALLS\""
check "a pass 1 reads both histories before the first bundle" "awk '/migration_id/{h++} /efbundle/&&!b{b=NR; exit !(h==2)} END{exit !b}' \"$FAKE_ARGV\""
check "a pending migrations listed" "grep -q 'identity: 1 applied, 2 pending: $I2 $I3' <<<\"\$out\" && grep -q 'corefinance at $C3' <<<\"\$out\""

# (e) the bundle container: read-only, DB network, bundle folder read-only, connection string only in a removed env-file
check "e bundle container is --read-only on the DB network with a read-only bundle mount" "grep efbundle \"$FAKE_ARGV\" | grep -q -- '--rm --read-only --network tihomo_test_tihomo-network --env-file .* -v $B:/bundles:ro mcr.microsoft.com/dotnet/runtime-deps:10.0@sha256:'"
check "e env-files removed after the run" "[[ -z \$(ls -A \"$T/tmp\") ]]"

# 2. a killed wait is re-attached and still gets the final exit code
reset
FAKE_SLEEP=2 FAKE_BUNDLE_FAIL=corefinance bash "$PM" start test r2 identity corefinance >/dev/null
bash "$PM" wait test r2 >/dev/null 2>&1 &
wpid=$!
sleep 1; kill "$wpid" 2>/dev/null; wait "$wpid" 2>/dev/null
bash "$PM" wait test r2 >/dev/null; rc=$?
check "2 re-attached wait gets exit 1" "[[ $rc -eq 1 ]]"

# 3. a second run waits for the lock of the first one
reset
FAKE_TAG=A FAKE_SLEEP=2 bash "$PM" start test r3a identity >/dev/null
FAKE_TAG=B bash "$PM" start test r3b identity >/dev/null
bash "$PM" wait test r3a >/dev/null; bash "$PM" wait test r3b >/dev/null
check "3 runs do not overlap" "awk '/^A /{a=NR} /^B /&&!b{b=NR} END{exit !(a<b)}' \"$FAKE_CALLS\""

# (c) the bundle fails on the second DB before applying anything
reset
FAKE_BUNDLE_FAIL=corefinance bash "$PM" start test r4 identity corefinance >/dev/null
out=$(bash "$PM" wait test r4); rc=$?
check "c status 1" "[[ $rc -eq 1 && \$(cat \"$STATE/r4.status\") == 1 ]]"
check "c result names db, step, version and failed=-" "grep -qx 'db=corefinance step=migrate version=$C1 failed=-' \"$STATE/r4.result\""
check "c wait prints the result" "grep -q 'MIGRATE_RESULT db=corefinance step=migrate' <<<\"\$out\""

# (i) the bundle fails mid-way: failed= names the last migration it was applying
reset
FAKE_BUNDLE_FAIL=corefinance FAKE_PROGRESS="$C2 $C3" bash "$PM" start test r4i corefinance >/dev/null
bash "$PM" wait test r4i >/dev/null; rc=$?
check "i failed=<MigrationId> of the last Applying line" "[[ $rc -eq 1 ]] && grep -qx 'db=corefinance step=migrate version=$C1 failed=$C3' \"$STATE/r4i.result\""

# (b) unknown id in the history (database ahead of the code): stop before any bundle
reset
hist c "$C1" 20990101000000_Ghost
out=$(bash "$PM" start test r5 identity corefinance >/dev/null; bash "$PM" wait test r5); rc=$?
check "b status 1, no bundle ran" "[[ $rc -eq 1 && ! -s \"$FAKE_CALLS\" ]]"
check "b result step=precheck" "grep -qx 'db=corefinance step=precheck version=20990101000000_Ghost failed=-' \"$STATE/r5.result\""
check "b the unknown id is named" "grep -q 'does not know .*: 20990101000000_Ghost' <<<\"\$out\""

# (f) the second DB fails pass 1 (tables but no __EFMigrationsHistory): no DB is applied, not even the first
reset
nohist c 12
bash "$PM" start test r5f identity corefinance >/dev/null
out=$(bash "$PM" wait test r5f); rc=$?
check "f status 1, no bundle ran" "[[ $rc -eq 1 && ! -s \"$FAKE_CALLS\" ]]"
check "f result step=precheck, version=none" "grep -qx 'db=corefinance step=precheck version=none failed=-' \"$STATE/r5f.result\""
check "f tables without history is named" "grep -q 'has tables but no __EFMigrationsHistory' <<<\"\$out\""

# pass 1: the database cannot be read, or a bundle file is missing
reset
FAKE_PSQL_FAIL=c bash "$PM" start test r5p identity corefinance >/dev/null
bash "$PM" wait test r5p >/dev/null; rc=$?
check "unreadable database: step=precheck, version=unknown, no bundle" "[[ $rc -eq 1 && ! -s \"$FAKE_CALLS\" ]] && grep -qx 'db=corefinance step=precheck version=unknown failed=-' \"$STATE/r5p.result\""
reset
mv "$B/corefinance.efbundle" "$T/cf.bak"
bash "$PM" start test r5m identity corefinance >/dev/null
bash "$PM" wait test r5m >/dev/null; rc=$?
mv "$T/cf.bak" "$B/corefinance.efbundle"
check "missing bundle: step=precheck, no bundle" "[[ $rc -eq 1 && ! -s \"$FAKE_CALLS\" ]] && grep -q 'db=corefinance step=precheck' \"$STATE/r5m.result\""

# (h) an empty connection string stops before anything runs
reset
bash "$PM" start test r5h identity moneymanagement >/dev/null
out=$(bash "$PM" wait test r5h); rc=$?
check "h status 1, no psql or bundle call" "[[ $rc -eq 1 && ! -s \"$FAKE_CALLS\" ]] && ! grep -q ' psql ' \"$FAKE_ARGV\""
check "h result step=precheck" "grep -qx 'db=moneymanagement step=precheck version=unknown failed=-' \"$STATE/r5h.result\""
check "h the variable is named" "grep -q 'MONEYMANAGEMENT_DB_CONNECTION_STRING missing or empty in .env' <<<\"\$out\""

# (d) and (g) rollback refusals need no database: exit 2, no run, no docker call
reset
n=0
for t in "corefinance 20990101000000_Ghost" "corefinance 0" "corefinance $C1" "identity $I1"; do
  n=$((n + 1))
  # shellcheck disable=SC2086
  bash "$PM" rollback test rd$n $t >"$T/rd.out" 2>&1; rc=$?
  check "d/g rollback $t refused with exit 2, no run" "[[ $rc -eq 2 && ! -e \"$STATE/rd$n.log\" && ! -s \"$FAKE_ARGV\" ]]"
done
bash "$PM" rollback test rd5 corefinance 'x;id' >/dev/null 2>&1; rc=$?
check "rollback target that is not a MigrationId is a usage error" "[[ $rc -eq 2 && ! -e \"$STATE/rd5.log\" ]]"
bash "$PM" rollback test rd4 identity "$I1" 2>&1 | grep -q "crosses $I2, an irreversible"
check "g the irreversible migration is named" "[[ \$? -eq 0 ]]"
bash "$PM" rollback test rd3 corefinance "$C1" 2>&1 | grep -q 'needs ALLOW_INTEGRITY_DOWN=1'
check "d the integrity guard is named" "[[ \$? -eq 0 ]]"

# rollback to the integrity migration itself: allowed; the Down list is printed before the bundle runs with the target
reset
hist c "$C1" "$C2" "$C3"
FAKE_SLEEP=3 bash "$PM" rollback test rr1 corefinance "$C2" >/dev/null; rc=$?
out=$(bash "$PM" wait test rr1); rc2=$?
check "rollback corefinance to the integrity migration: started, wait exits 0 (a live run-rollback is not taken for dead)" "[[ $rc -eq 0 && $rc2 -eq 0 ]]"
check "rollback lists the Down range, then runs the bundle with the target" "grep -q 'Down runs, in this order: $C3' <<<\"\$out\" && grep -qx 'x bundle corefinance $C2 envmode=600 hasvar=1' \"$FAKE_CALLS\""
check "rollback ends at the target" "grep -q 'corefinance at $C2' <<<\"\$out\" && grep -q 'OK: rollback corefinance to $C2' <<<\"\$out\""

# ALLOW_INTEGRITY_DOWN=1 lets corefinance go back before the integrity migration
reset
hist c "$C1" "$C2" "$C3"
ALLOW_INTEGRITY_DOWN=1 bash "$PM" rollback test rr2 corefinance "$C1" >/dev/null; rc=$?
out=$(bash "$PM" wait test rr2); rc2=$?
check "rollback before the integrity migration with ALLOW_INTEGRITY_DOWN=1 runs" "[[ $rc -eq 0 && $rc2 -eq 0 ]] && grep -q 'Down runs, in this order: $C3 $C2' <<<\"\$out\""

# a target that is not applied is refused after the history check: step=precheck, exit 2, no bundle
reset
bash "$PM" rollback test rr3 corefinance "$C2" >/dev/null
bash "$PM" wait test rr3 >/dev/null; rc=$?
check "rollback to a target not applied: exit 2, step=precheck, no bundle" "[[ $rc -eq 2 && ! -s \"$FAKE_CALLS\" ]] && grep -qx 'db=corefinance step=precheck version=$C1 failed=-' \"$STATE/rr3.result\""

# the bundle fails while reverting: step=rollback, failed= names the last Reverting line
reset
hist c "$C1" "$C2" "$C3"
FAKE_BUNDLE_FAIL=corefinance FAKE_PROGRESS="$C3" bash "$PM" rollback test rr4 corefinance "$C2" >/dev/null
bash "$PM" wait test rr4 >/dev/null; rc=$?
check "rollback bundle failure: step=rollback failed=<MigrationId>" "[[ $rc -eq 1 ]] && grep -qx 'db=corefinance step=rollback version=$C3 failed=$C3' \"$STATE/rr4.result\""

# input checks and secrets
bash "$PM" start test 'r;x' identity >/dev/null 2>&1; rc=$?
check "bad run-id rejected" "[[ $rc -eq 2 ]]"
bash "$PM" start test r6 'identity;id' >/dev/null 2>&1; rc=$?
check "bad db-key rejected" "[[ $rc -eq 2 && ! -e \"$STATE/r6.log\" ]]"
check "e no secret in any log or state file" "! grep -rqF 'Sent1nel' \"$STATE\""
check "e no secret on any docker command line" "! grep -qF 'Sent1nel' \"$FAKE_ARGV\""
check "e no env-file left behind" "[[ -z \$(ls -A \"$T/tmp\") ]]"
check "state dir mode 700" "[[ \$(stat -c %a \"$STATE\") == 700 ]]"

# a branch with "/" (deploy_feature/thm-25) shares the state root of the other branches
reset
BR="$T/deploy_feature/thm-25"
mkdir -p "$BR/src/be"
cp -r "$T/deploy_x/src/be/database" "$BR/src/be/"
cp -r "$B" "$BR/"
sed 's|^DEPLOY_BRANCH=.*|DEPLOY_BRANCH="feature/thm-25"|' "$T/deploy_x/.env" >"$BR/.env"
bash "$BR/src/be/database/pipeline-migrate.sh" start test r7 identity >/dev/null
bash "$BR/src/be/database/pipeline-migrate.sh" wait test r7 >/dev/null; rc=$?
check "slash branch uses the shared state root" "[[ $rc -eq 0 && -f \"$STATE/r7.status\" && ! -d \"$T/deploy_feature/.migrate\" ]]"
sed -i 's|^DEPLOY_BRANCH=.*|DEPLOY_BRANCH="other"|' "$BR/.env"
bash "$BR/src/be/database/pipeline-migrate.sh" start test r8 identity >/dev/null 2>&1; rc=$?
check "deploy dir not matching DEPLOY_BRANCH is refused" "[[ $rc -eq 1 ]]"

# 9. the detached run is killed (-9) before its EXIT trap runs: wait must not hang
reset
FAKE_SLEEP=30 bash "$PM" start test r9 identity >/dev/null
sleep 1
pid9=$(cat "$STATE/r9.pid" 2>/dev/null)
check "9 start records the pid of the detached run" "[[ -n \"$pid9\" ]] && tr '\\0' ' ' </proc/$pid9/cmdline | grep -q ' run test r9 '"
[[ -n $pid9 ]] && kill -9 "$pid9"
t0=$SECONDS
out=$(timeout 30 bash "$PM" wait test r9); rc=$?
check "9 wait exits 1 within 10 s" "[[ $rc -eq 1 ]] && (( SECONDS - t0 < 10 ))"
check "9 status 1 and result step=died" "[[ \$(cat \"$STATE/r9.status\" 2>/dev/null) == 1 ]] && grep -qx 'db=- step=died version=unknown failed=-' \"$STATE/r9.result\""
check "9 wait prints the died result" "grep -q 'MIGRATE_RESULT db=- step=died' <<<\"\$out\""

# 9b. starting the same run again keeps its pid file
before=$(cat "$STATE/r9.pid" 2>/dev/null)
bash "$PM" start test r9 identity >/dev/null
check "9b repeated start keeps the pid file" "[[ -n \"$before\" && \$(cat \"$STATE/r9.pid\") == \"$before\" ]]"

# 9c. a killed rollback is detected the same way
reset
hist c "$C1" "$C2" "$C3"
FAKE_SLEEP=30 bash "$PM" rollback test r9r corefinance "$C2" >/dev/null
sleep 2
pid9r=$(cat "$STATE/r9r.pid" 2>/dev/null)
check "9c the pid file names the run-rollback body" "[[ -n \"$pid9r\" ]] && tr '\\0' ' ' </proc/$pid9r/cmdline | grep -q ' run-rollback test r9r '"
[[ -n $pid9r ]] && kill -9 "$pid9r"
timeout 30 bash "$PM" wait test r9r >/dev/null; rc=$?
check "9c wait of a killed rollback exits 1 with step=died" "[[ $rc -eq 1 ]] && grep -qx 'db=- step=died version=unknown failed=-' \"$STATE/r9r.result\""

echo "pass=$PASS fail=$FAIL"
[[ $FAIL -eq 0 ]]
