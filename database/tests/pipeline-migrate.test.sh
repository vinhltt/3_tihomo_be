#!/usr/bin/env bash
# Tests for pipeline-migrate.sh with fake cutover.sh/migrate.sh and a docker shim; no Docker or database needed.
# Run: bash database/tests/pipeline-migrate.test.sh
set -u
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
DB_DIR=$(cd "$HERE/.." && pwd)
T=$(mktemp -d)
trap 'pkill -f "$T/" 2>/dev/null; rm -rf "$T"' EXIT
SENT='Sent1nel;Password=p4ss $HOME'

D="$T/deploy_x/src/be/database"
mkdir -p "$D" "$T/shim"
cp "$DB_DIR/pipeline-migrate.sh" "$D/"
cp -r "$DB_DIR/lib" "$D/"
cat >"$T/deploy_x/.env" <<EOF
COMPOSE_PROJECT_NAME=tihomo_test
DEPLOY_BRANCH="x"
IDENTITY_DB_CONNECTION_STRING='Host=db;Database=i;Username=u;Password=$SENT'
COREFINANCE_DB_CONNECTION_STRING='Host=db;Database=c;Username=u;Password=$SENT'
EOF
# fakes record "<tag> <command> <db>" and fail on request; info prints a Flyway-like version line
cat >"$D/cutover.sh" <<'EOF'
#!/usr/bin/env bash
echo "${FAKE_TAG:-x} cutover $1" >>"$FAKE_CALLS"
sleep "${FAKE_SLEEP:-0}"
[[ ${FAKE_CUTOVER_FAIL:-} == "$1" ]] && { echo "CUTOVER FAILED"; exit 1; }
exit 0
EOF
cat >"$D/migrate.sh" <<'EOF'
#!/usr/bin/env bash
echo "${FAKE_TAG:-x} $1 $2" >>"$FAKE_CALLS"
[[ $1 == info ]] && echo "Schema version: ${FAKE_VERSION:-1}"
[[ $1 == migrate && ${FAKE_MIGRATE_FAIL:-} == "$2" ]] && exit 1
exit 0
EOF
cat >"$T/shim/docker" <<'EOF'
#!/usr/bin/env bash
exit 0
EOF
chmod +x "$T/shim/docker"
export PATH="$T/shim:$PATH" FAKE_CALLS="$T/calls"
STATE="$T/.migrate/test"
PM="$D/pipeline-migrate.sh"

PASS=0 FAIL=0
check() { if eval "$2"; then PASS=$((PASS + 1)); echo "ok   $1"; else FAIL=$((FAIL + 1)); echo "FAIL $1"; fi; }

# 1. start returns at once; wait prints the log and exits 0
: >"$FAKE_CALLS"
t0=$SECONDS
FAKE_SLEEP=2 bash "$PM" start test r1 identity corefinance >/dev/null
check "1 start returns immediately" "(( SECONDS - t0 <= 1 ))"
out=$(bash "$PM" wait test r1); rc=$?
check "1 wait exits 0" "[[ $rc -eq 0 ]]"
check "1 wait prints the run log" "grep -q 'OK: identity corefinance' <<<\"\$out\""
check "1 info before migrate" "grep -n . \"$FAKE_CALLS\" | grep -q 'info identity' && awk '/info corefinance/&&!i{i=NR} / migrate identity/&&!m{m=NR} END{exit !(i&&m&&i<m)}' \"$FAKE_CALLS\""

# 2. a killed wait is re-attached and still gets the final exit code
FAKE_SLEEP=2 FAKE_MIGRATE_FAIL=corefinance bash "$PM" start test r2 identity corefinance >/dev/null
bash "$PM" wait test r2 >/dev/null 2>&1 &
wpid=$!
sleep 1; kill "$wpid" 2>/dev/null; wait "$wpid" 2>/dev/null
bash "$PM" wait test r2 >/dev/null; rc=$?
check "2 re-attached wait gets exit 1" "[[ $rc -eq 1 ]]"

# 3. a second run waits for the lock of the first one
: >"$FAKE_CALLS"
FAKE_TAG=A FAKE_SLEEP=2 bash "$PM" start test r3a identity >/dev/null
FAKE_TAG=B bash "$PM" start test r3b identity >/dev/null
bash "$PM" wait test r3a >/dev/null; bash "$PM" wait test r3b >/dev/null
check "3 runs do not overlap" "awk '/^A /{a=NR} /^B /&&!b{b=NR} END{exit !(a<b)}' \"$FAKE_CALLS\""

# 4. migrate fails on the second DB
FAKE_MIGRATE_FAIL=corefinance bash "$PM" start test r4 identity corefinance >/dev/null
out=$(bash "$PM" wait test r4); rc=$?
check "4 status 1" "[[ $rc -eq 1 && \$(cat \"$STATE/r4.status\") == 1 ]]"
check "4 result names db and step" "grep -qx 'db=corefinance step=migrate version=1' \"$STATE/r4.result\""
check "4 wait prints the result" "grep -q 'MIGRATE_RESULT db=corefinance step=migrate' <<<\"\$out\""

# 5. cutover fails on the second DB: no migrate at all
: >"$FAKE_CALLS"
FAKE_CUTOVER_FAIL=corefinance bash "$PM" start test r5 identity corefinance >/dev/null
bash "$PM" wait test r5 >/dev/null; rc=$?
check "5 status 1" "[[ $rc -eq 1 ]]"
check "5 no migrate call" "! grep -q ' migrate ' \"$FAKE_CALLS\""
check "5 result step cutover" "grep -q 'db=corefinance step=cutover' \"$STATE/r5.result\""

# 5b. a DB still on EF has no Flyway version: the result keeps one token per field
FAKE_CUTOVER_FAIL=corefinance FAKE_VERSION='<< Empty Schema >>' bash "$PM" start test r5b identity corefinance >/dev/null
bash "$PM" wait test r5b >/dev/null
check "5b empty schema reported as version=none" "grep -qx 'db=corefinance step=cutover version=none' \"$STATE/r5b.result\""

# input checks and secrets
bash "$PM" start test 'r;x' identity >/dev/null 2>&1; rc=$?
check "bad run-id rejected" "[[ $rc -eq 2 ]]"
bash "$PM" start test r6 'identity;id' >/dev/null 2>&1; rc=$?
check "bad db-key rejected" "[[ $rc -eq 2 && ! -e \"$STATE/r6.log\" ]]"
check "no secret in any log" "! grep -rqF 'Sent1nel' \"$STATE\""
check "state dir mode 700" "[[ \$(stat -c %a \"$STATE\") == 700 ]]"

# a branch with "/" (deploy_feature/thm-25) shares the state root of the other branches
B="$T/deploy_feature/thm-25"
mkdir -p "$B/src/be"
cp -r "$T/deploy_x/src/be/database" "$B/src/be/"
sed 's|^DEPLOY_BRANCH=.*|DEPLOY_BRANCH="feature/thm-25"|' "$T/deploy_x/.env" >"$B/.env"
bash "$B/src/be/database/pipeline-migrate.sh" start test r7 identity >/dev/null
bash "$B/src/be/database/pipeline-migrate.sh" wait test r7 >/dev/null; rc=$?
check "slash branch uses the shared state root" "[[ $rc -eq 0 && -f \"$STATE/r7.status\" && ! -d \"$T/deploy_feature/.migrate\" ]]"
sed -i 's|^DEPLOY_BRANCH=.*|DEPLOY_BRANCH="other"|' "$B/.env"
bash "$B/src/be/database/pipeline-migrate.sh" start test r8 identity >/dev/null 2>&1; rc=$?
check "deploy dir not matching DEPLOY_BRANCH is refused" "[[ $rc -eq 1 ]]"

# 9. the detached run is killed (-9) before its EXIT trap runs: wait must not hang
FAKE_SLEEP=30 bash "$PM" start test r9 identity >/dev/null
sleep 1
pid9=$(cat "$STATE/r9.pid" 2>/dev/null)
check "9 start records the pid of the detached run" "[[ -n \"$pid9\" ]] && tr '\\0' ' ' </proc/$pid9/cmdline | grep -q ' run test r9 '"
[[ -n $pid9 ]] && kill -9 "$pid9"
t0=$SECONDS
out=$(timeout 30 bash "$PM" wait test r9); rc=$?
check "9 wait exits 1 within 10 s" "[[ $rc -eq 1 ]] && (( SECONDS - t0 < 10 ))"
check "9 status 1 and result step=died" "[[ \$(cat \"$STATE/r9.status\" 2>/dev/null) == 1 ]] && grep -qx 'db=- step=died version=unknown' \"$STATE/r9.result\""
check "9 wait prints the died result" "grep -q 'MIGRATE_RESULT db=- step=died' <<<\"\$out\""

# 9b. starting the same run again keeps its pid file
before=$(cat "$STATE/r9.pid" 2>/dev/null)
bash "$PM" start test r9 identity >/dev/null
check "9b repeated start keeps the pid file" "[[ -n \"$before\" && \$(cat \"$STATE/r9.pid\") == \"$before\" ]]"

echo "pass=$PASS fail=$FAIL"
[[ $FAIL -eq 0 ]]
