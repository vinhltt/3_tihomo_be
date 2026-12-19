#!/usr/bin/env bash
# Tests for check-migrations.sh. No Docker, no database, no real dotnet: each case runs on a copy of a seed git repo
# under mktemp -d (never the be repo) with a dotnet shim that lists Migrations/*.cs and writes "-- <from> <to>" scripts.
# Cases: (a) edit, (b) delete, (f) rename a migration on the base -> fail; (c) snapshot edit, (d) new migration -> pass;
# (e) missing or extra SQL file -> fail; (g) throw in Down() -> fail.
# Run: bash database/tests/check-migrations.test.sh
set -u
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
DB_DIR=$(cd "$HERE/.." && pwd)
T=$(mktemp -d)
trap 'rm -rf "$T"' EXIT
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
g() { git -C "$1" -c user.name=test -c user.email=test@example.invalid -c commit.gpgsign=false "${@:2}"; }

mkdir -p "$T/shim"
cat >"$T/shim/dotnet" <<'EOF'
#!/usr/bin/env bash
# build: no-op. ef migrations list: Migrations/*.cs of --project (cwd is the be root), Designer/snapshot excluded.
# ef migrations script <from> <to> -o <file>: writes "-- <from> <to>". has-pending-model-changes: clean.
shopt -s nullglob
[[ $1 == build ]] && exit 0
[[ $1 == ef ]] || { echo "unexpected: dotnet $*" >&2; exit 3; }
cmd="$2 $3"
shift 3
pos=() project= out=
while (($#)); do
  case $1 in
    --project) project=$2; shift 2 ;;
    -o) out=$2; shift 2 ;;
    --startup-project | --context) shift 2 ;;
    --*) shift ;;
    *) pos+=("$1"); shift ;;
  esac
done
case $cmd in
  "migrations list")
    for f in "$project"/Migrations/*.cs; do
      n=${f##*/}; n=${n%.cs}
      [[ $n == *.Designer || $n == *ModelSnapshot ]] || echo "data:    $n"
    done | sort ;;
  "migrations has-pending-model-changes") echo "info:    No changes have been made to the model since the last migration." ;;
  "migrations script") printf -- '-- %s %s\n' "${pos[0]}" "${pos[1]}" >"$out" ;;
  *) echo "unexpected: dotnet ef $cmd" >&2; exit 3 ;;
esac
EOF
chmod +x "$T/shim/dotnet"
export PATH="$T/shim:$PATH"

M=CoreFinance/CoreFinance.Migrations/Migrations
# migration <repo> <id> [down body line]: writes <id>.cs (+ Designer) with a Down() body
migration() {
  local down=${3:-"migrationBuilder.DropTable(name: \"t\");"}
  cat >"$1/$M/$2.cs" <<EOF
namespace CoreFinance.Infrastructure.Migrations
{
    public partial class X : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("select 1"); // a comment saying throw is ignored
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            $down
        }
    }
}
EOF
  echo "// designer $2" >"$1/$M/$2.Designer.cs"
}

# seed repo: one corefinance migration with its SQL pair, committed and tagged "base"
S="$T/seed"
mkdir -p "$S/database"
cp "$DB_DIR/check-migrations.sh" "$S/database/"
cp -r "$DB_DIR/lib" "$S/database/"
for svc in Identity CoreFinance MoneyManagement PlanningInvestment; do mkdir -p "$S/$svc/$svc.Migrations/Migrations"; done
migration "$S" 20250101000000_Init
echo "// snapshot" >"$S/$M/CoreFinanceDbContextModelSnapshot.cs"
bash "$S/database/check-migrations.sh" --write >/dev/null 2>&1 || { echo "seed --write failed"; exit 1; }
g "$S" init -q
g "$S" add -A
g "$S" commit -qm base
g "$S" tag base

PASS=0 FAIL=0
# run_case <name> <expected rc> <expected text or ""> : runs the check on $C with BASE_REF=base
run_case() {
  local out rc
  out=$(cd / && BASE_REF=base bash "$C/database/check-migrations.sh" 2>&1)
  rc=$?
  if [[ $rc == "$2" && ( -z $3 || $out == *"$3"* ) ]]; then
    PASS=$((PASS + 1)); echo "ok   - $1"
  else
    FAIL=$((FAIL + 1)); echo "FAIL - $1 (rc=$rc)"; printf '%s\n' "$out" | sed 's/^/       /'
  fi
}
fresh() { C="$T/$1"; cp -a "$S" "$C"; }
commit() { g "$C" add -A && g "$C" commit -qm "$1"; }

fresh seed-clean
run_case "seed is clean" 0 "check-migrations: OK"

fresh a
echo "// edited" >>"$C/$M/20250101000000_Init.cs"
commit edit
run_case "a edited migration on base fails and names the file" 1 "(4) $M/20250101000000_Init.cs: modified"

fresh b
rm "$C/$M/20250101000000_Init.cs" "$C/$M/20250101000000_Init.Designer.cs"
commit delete
run_case "b deleted migration on base fails and names the file" 1 "(4) $M/20250101000000_Init.cs: deleted"

fresh c
echo "// model changed" >>"$C/$M/CoreFinanceDbContextModelSnapshot.cs"
commit snapshot
run_case "c snapshot edit passes" 0 "check-migrations: OK"

fresh d
migration "$C" 20250201000000_Next
bash "$C/database/check-migrations.sh" --write >/dev/null 2>&1
commit next
run_case "d new migration with its SQL pair passes" 0 "check-migrations: OK"

fresh e1
rm "$C/database/corefinance/20250101000000_Init.up.sql"
run_case "e missing .up.sql fails" 1 "(2) database/corefinance/20250101000000_Init.up.sql is missing"

fresh e2
echo "-- orphan" >"$C/database/corefinance/20990101000000_Ghost.down.sql"
run_case "e extra .down.sql fails" 1 "(2) database/corefinance/20990101000000_Ghost.down.sql: no migration"

fresh f
g "$C" mv "$M/20250101000000_Init.cs" "$M/20250101000000_InitRenamed.cs"
commit rename
run_case "f renamed migration on base fails and names the file" 1 "(4) $M/20250101000000_Init.cs: renamed"

fresh g
migration "$C" 20250301000000_Contract 'throw new NotSupportedException("irreversible");'
bash "$C/database/check-migrations.sh" --write >/dev/null 2>&1
commit contract
run_case "g throw in Down() fails and names the file" 1 "(5) $M/20250301000000_Contract.cs:12: Down() throws"

echo "passed: $PASS, failed: $FAIL"
((FAIL == 0))
