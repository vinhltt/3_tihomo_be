#!/usr/bin/env bash
# Compare the schema of two databases by catalog listing.
# Usage: schema-diff.sh <expected.pgenv> <actual.pgenv>   (env-files written by write_pg_env, mode 600)
# Exit: 0 match; 1 drift (prints MISSING in live / EXTRA in live lines); 2 usage error or listing failure.
# Fail-closed: never prints OK unless both listings were read and the expected listing is non-empty.
set -uo pipefail
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
# shellcheck source=../lib/psql.sh
source "$HERE/../lib/psql.sh"

if [[ $# -ne 2 || ! -f $1 || ! -r $1 || ! -f $2 || ! -r $2 ]]; then
  echo "usage: schema-diff.sh <expected.pgenv> <actual.pgenv> (readable env-files)" >&2
  exit 2
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

if ! run_psql "$1" -f /tools/schema-listing.sql >"$work/expected.raw"; then
  echo "ERROR: cannot read expected schema listing" >&2; exit 2
fi
if ! run_psql "$2" -f /tools/schema-listing.sql >"$work/actual.raw"; then
  echo "ERROR: cannot read live schema listing" >&2; exit 2
fi
LC_ALL=C sort -u "$work/expected.raw" >"$work/expected"
LC_ALL=C sort -u "$work/actual.raw" >"$work/actual"
if [[ ! -s $work/expected ]]; then
  echo "ERROR: expected schema listing is empty" >&2; exit 2
fi

LC_ALL=C comm -23 "$work/expected" "$work/actual" | sed 's/^/MISSING in live: /' >"$work/diff"
LC_ALL=C comm -13 "$work/expected" "$work/actual" | sed 's/^/EXTRA in live: /' >>"$work/diff"
count=$(wc -l <"$work/diff")
if ((count == 0)); then
  echo "OK: 0 differences ($(wc -l <"$work/expected") objects)"
  exit 0
fi
cat "$work/diff"
echo "DRIFT: $count difference(s)"
exit 1
