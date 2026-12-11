#!/usr/bin/env bash
# Unit tests for load_db_env (lib/dotenv.sh). No Docker: a temp dir with copies of lib/ and migrate.sh is the be root.
# Run: bash database/tests/dotenv.test.sh
set -u
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
DB_DIR=$(cd "$HERE/.." && pwd)

T=$(mktemp -d)
trap 'rm -rf "$T"' EXIT
BE="$T/be"
mkdir -p "$BE/database/lib" "$BE/database/identity"
cp "$DB_DIR"/lib/*.sh "$BE/database/lib/"
cp "$DB_DIR/migrate.sh" "$BE/database/"
ENVF="$BE/.env"

PASS=0 FAIL=0
ok() { PASS=$((PASS + 1)); echo "ok   - $1"; }
ko() { FAIL=$((FAIL + 1)); echo "FAIL - $1"; }

SCRUB=(-u TIHOMO_DB_NETWORK -u IDENTITY_DB_CONNECTION_STRING -u COREFINANCE_DB_CONNECTION_STRING
  -u MONEYMANAGEMENT_DB_CONNECTION_STRING -u PLANNINGINVESTMENT_DB_CONNECTION_STRING)

# load <db-key>... (extra env in LOAD_ENV): runs load_db_env in a clean bash, prints VAR=<value|unset> for the five
# whitelisted variables and EVIL_X; its own output (stdout + stderr) goes to $T/load.out
load() {
  env "${SCRUB[@]}" -u EVIL_X "${LOAD_ENV[@]}" bash -c '
    set -euo pipefail
    source "$1/database/lib/flyway.sh"; source "$1/database/lib/dotenv.sh"
    shift
    load_db_env "$@" >"$0" 2>&1
    for v in TIHOMO_DB_NETWORK IDENTITY_DB_CONNECTION_STRING COREFINANCE_DB_CONNECTION_STRING EVIL_X; do
      printf "%s=%s\n" "$v" "${!v-unset}"
    done' "$T/load.out" "$BE" "$@"
}
LOAD_ENV=()

echo "# a: environment wins over the file"
printf '%s\n' "IDENTITY_DB_CONNECTION_STRING='Host=file;Database=d;Username=u;Password=FileSnt1'" 'TIHOMO_DB_NETWORK=filenet' >"$ENVF"
LOAD_ENV=(IDENTITY_DB_CONNECTION_STRING=Host=envhost TIHOMO_DB_NETWORK=envnet)
out=$(load identity)
[[ $out == *"IDENTITY_DB_CONNECTION_STRING=Host=envhost"* && $out == *"TIHOMO_DB_NETWORK=envnet"* ]] &&
  ok "a env value kept" || ko "a env value kept ($out)"
LOAD_ENV=()

echo "# b: empty environment takes the file"
LOAD_ENV=(TIHOMO_DB_NETWORK=)
out=$(load identity)
[[ $out == *"IDENTITY_DB_CONNECTION_STRING=Host=file;Database=d;Username=u;Password=FileSnt1"$'\n'* &&
  $out == *"TIHOMO_DB_NETWORK=filenet"* ]] && ok "b file value used (unset and empty vars)" || ko "b file value used ($out)"
LOAD_ENV=()

echo "# c: no file"
rm -f "$ENVF"
out=$(load identity)
[[ $out == *"IDENTITY_DB_CONNECTION_STRING=unset"* && $out == *"TIHOMO_DB_NETWORK=unset"* ]] &&
  ok "c variables stay unset" || ko "c variables stay unset ($out)"

echo "# d: repeated line, last wins; one pair of outer single quotes removed"
printf '%s\n' 'IDENTITY_DB_CONNECTION_STRING=first' "IDENTITY_DB_CONNECTION_STRING='Host=h;Password=last'" \
  '# IDENTITY_DB_CONNECTION_STRING=comment' 'XIDENTITY_DB_CONNECTION_STRING=prefixed' >"$ENVF"
out=$(load identity)
[[ $out == *"IDENTITY_DB_CONNECTION_STRING=Host=h;Password=last"$'\n'* ]] && ok "d last line wins, quotes removed" ||
  ko "d last line wins ($out)"

echo "# e: shell syntax in a value is data"
# shellcheck disable=SC2016
VAL='Host=h;Password=a$(touch '"$T"'/pwned)`touch '"$T"'/pwned2`;x=$HOME\'
printf '%s\n' "IDENTITY_DB_CONNECTION_STRING=$VAL" >"$ENVF"
out=$(load identity)
[[ $out == *"IDENTITY_DB_CONNECTION_STRING=$VAL"$'\n'* && ! -e $T/pwned && ! -e $T/pwned2 ]] &&
  ok "e value loaded verbatim, nothing executed" || ko "e value loaded verbatim ($out)"

echo "# f: only the whitelist of the requested db-keys is exported"
printf '%s\n' 'IDENTITY_DB_CONNECTION_STRING=Host=i' 'COREFINANCE_DB_CONNECTION_STRING=Host=c' 'EVIL_X=1' \
  'PATH=/nowhere' >"$ENVF"
out=$(load identity)
[[ $out == *"IDENTITY_DB_CONNECTION_STRING=Host=i"* && $out == *"COREFINANCE_DB_CONNECTION_STRING=unset"* &&
  $out == *"EVIL_X=unset"* ]] && ok "f other keys and other db-keys not exported" || ko "f whitelist ($out)"

echo "# g: no value is printed"
printf '%s\n' "IDENTITY_DB_CONNECTION_STRING='Host=h;Password=Snt7Gq'" 'TIHOMO_DB_NETWORK=NetSnt7' >"$ENVF"
load identity >/dev/null
[[ ! -s $T/load.out ]] && ok "g load_db_env prints nothing" || ko "g load_db_env printed: $(wc -c <"$T/load.out") bytes"

echo "# h: migrate.sh still exits 1 and names the variable (no file, and file without the variable)"
for setup in nofile novar; do
  if [[ $setup == nofile ]]; then rm -f "$ENVF"; else printf '%s\n' 'TIHOMO_DB_NETWORK=host' 'OTHER=x' >"$ENVF"; fi
  out=$(env "${SCRUB[@]}" bash "$BE/database/migrate.sh" info identity 2>&1)
  rc=$?
  [[ $rc == 1 && $out == *"missing environment variable: IDENTITY_DB_CONNECTION_STRING"* ]] &&
    ok "h $setup: exit 1, variable named" || ko "h $setup: rc=$rc out=$out"
done

echo "passed: $PASS, failed: $FAIL"
((FAIL == 0))
