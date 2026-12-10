#!/usr/bin/env bash
# Unit tests for parse_npgsql. Run: bash database/tests/npgsql-connection.test.sh
set -u
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=../lib/npgsql-connection.sh
source "$HERE/../lib/npgsql-connection.sh"

PASS=0 FAIL=0
ok() { PASS=$((PASS + 1)); echo "ok   - $1"; }
ko() { FAIL=$((FAIL + 1)); echo "FAIL - $1"; }

# expect_ok <name> <conn> <host> <port> <db> <user> <pass>
expect_ok() {
  local name=$1 conn=$2 err
  if err=$(parse_npgsql "$conn" 2>&1 >/dev/null) && parse_npgsql "$conn" 2>/dev/null &&
    [[ $PG_HOST == "$3" && $PG_PORT == "$4" && $PG_DB == "$5" && $PG_USER == "$6" && $PG_PASS == "$7" ]]; then
    ok "$name"
  else
    ko "$name (err: $err)"
  fi
}

# expect_fail <name> <conn> [must-contain] [must-not-contain...]
expect_fail() {
  local name=$1 conn=$2 must=${3:-} out bad=0 s
  shift 3 2>/dev/null || shift $#
  if out=$(parse_npgsql "$conn" 2>&1); then ko "$name (accepted)"; return; fi
  if [[ -n $must && $out != *"$must"* ]]; then ko "$name (output lacks '$must')"; return; fi
  for s in "$@"; do [[ $out == *"$s"* ]] && bad=1; done
  if ((bad)); then ko "$name (output leaks a value)"; else ok "$name"; fi
}

# --- research cases ---
expect_ok "aliases Server/DB/User Id/PWD" \
  'Server=db.example;Port=6543;DB=identity;User Id=identity_user;PWD=s3cret' \
  db.example 6543 identity identity_user s3cret
expect_ok "password with = ; and doubled quote" \
  'Host=h;Database=d;Username=u;Password="a=b;c""d"' h 5432 d u 'a=b;c"d'
expect_fail "single 'User' is not an Npgsql alias" 'Host=h;Database=d;User=uZq;Password=PwZq' 'segment #3' 'uZq' 'PwZq'
expect_fail "multi-host rejected" 'Host=h1,h2;Database=d;Username=u;Password=p' 'Host'
expect_fail "SSL Mode rejected and named" 'Host=h;Database=d;Username=u;Password=topsecret;SSL Mode=Require' 'SSL Mode' 'topsecret'
expect_fail "unknown key rejected" 'Host=h;Database=d;Username=u;Password=p;Foo=bar' 'segment #5' 'Foo' 'bar'
expect_fail "unbalanced quote" 'Host=h;Database=d;Username=u;Password="abc' 'unbalanced quote' 'abc'
expect_ok "case-insensitive keys and whitespace" \
  '  host = h ; PORT=5432; database=d ;USERNAME=u; password = p ' h 5432 d u p

# --- FR-009 additions ---
expect_fail "Pooling rejected" 'Host=h;Database=d;Username=u;Password=p;Pooling=true' 'Pooling'
expect_fail "unquoted password with ;x=y does not leak x" 'Host=h;Database=d;Username=u;Password=abcQ;xKeyZ=yValZ' 'segment #5' 'abcQ' 'xKeyZ' 'yValZ'
expect_fail "newline in Host" $'Host=h\nevil;Database=d;Username=u;Password=p' 'control character'
expect_fail "newline in Username" $'Host=h;Database=d;Username=u\nFLYWAY_X=1;Password=p' 'control character' 'FLYWAY_X'
expect_fail "carriage return in Password" $'Host=h;Database=d;Username=u;Password=p\rq' 'control character'
expect_fail "Host with /" 'Host=h/x;Database=d;Username=u;Password=p' 'Host'
expect_fail "Host with ?" 'Host=h?x;Database=d;Username=u;Password=p' 'Host'
expect_fail "Host with &" 'Host=h&x;Database=d;Username=u;Password=p' 'Host'
expect_fail "Port 0" 'Host=h;Port=0;Database=d;Username=u;Password=p' 'Port'
expect_fail "Port 65536" 'Host=h;Port=65536;Database=d;Username=u;Password=p' 'Port'
expect_fail "Port not a number" 'Host=h;Port=54a;Database=d;Username=u;Password=p' 'Port'
expect_fail "Database with space" 'Host=h;Database=d x;Username=u;Password=p' 'Database'
expect_fail "missing Password" 'Host=h;Database=d;Username=u' 'Password'
expect_ok "default port, Port 65535 boundary" 'Host=h;Port=65535;Database=d;Username=u;Password=p' h 65535 d u p
expect_ok "sentinel password with ; = \$ and spaces" \
  'Host=h;Database=d;Username=u;Password="S3nt;n=l $x y"' h 5432 d u 'S3nt;n=l $x y'

echo "passed: $PASS, failed: $FAIL"
((FAIL == 0))
