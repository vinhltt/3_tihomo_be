# database/ — SQL schema scripts (Flyway)

Versioned SQL scripts in this folder are the only source of the PostgreSQL schema for the four backend
databases. They are applied by Flyway OSS, never by the APIs. EF Core stays the runtime ORM only.
No .NET project references this folder.

## Layout

```text
database/
├── migrate.sh                    # entry point: migrate|info|validate <db-key>...
├── cutover.sh                    # one-time EF -> Flyway switch: precheck, drift, seed, baseline
├── lib/
│   ├── npgsql-connection.sh      # parse_npgsql: Npgsql connection string -> PG_* (never prints values)
│   ├── flyway.sh                 # run_flyway: the only place that runs the Flyway image
│   └── psql.sh                   # write_pg_env, run_psql: pinned psql client image
├── tools/
│   ├── schema-listing.sql        # canonical catalog listing, one line per object
│   ├── schema-diff.sh            # compare two databases by listing
│   └── seed-listing.sql          # identity seed keys checked by cutover.sh
├── tests/
│   ├── npgsql-connection.test.sh # bash tests for parse_npgsql
│   └── cutover.test.sh           # cutover scenarios against a throwaway PostgreSQL
├── identity/V1__baseline.sql     # schema + seed rows (roles, o_auth_clients)
├── corefinance/V1__baseline.sql
├── moneymanagement/V1__baseline.sql
└── planninginvestment/V1__baseline.sql
```

| db-key | Connection string variable | Database name (deploy) |
|---|---|---|
| `identity` | `IDENTITY_DB_CONNECTION_STRING` | `identity` |
| `corefinance` | `COREFINANCE_DB_CONNECTION_STRING` | `corefinance` |
| `moneymanagement` | `MONEYMANAGEMENT_DB_CONNECTION_STRING` | `db_money` |
| `planninginvestment` | `PLANNINGINVESTMENT_DB_CONNECTION_STRING` | `db_planning` |

## Running

```bash
export COREFINANCE_DB_CONNECTION_STRING='Host=db.internal;Port=5432;Database=corefinance;Username=corefinance_user;Password=…'
export TIHOMO_DB_NETWORK=host            # docker network for the Flyway/psql containers (default: host)
bash database/migrate.sh info corefinance
bash database/migrate.sh validate corefinance
bash database/migrate.sh migrate corefinance identity
```

- Only `migrate`, `info` and `validate` are allowed; anything else exits 2 (`command not allowed`).
  An unknown db-key exits 2. A missing connection-string variable exits 1 and names the variable.
- DBs run one after another; the first failure stops the run with Flyway's exit code (1).
- Running `migrate` again with no new script changes nothing (`Schema "public" is up to date`).
  Two concurrent runs on one database are serialized by Flyway's PostgreSQL advisory lock
  (`FLYWAY_LOCK_RETRY_COUNT=300`, about 5 minutes).
- `validate` ignores pending scripts (`FLYWAY_IGNORE_MIGRATION_PATTERNS=*:future,*:pending`), so it checks
  the checksums of applied scripts before a `migrate`. An edited applied script fails `validate` and `migrate`.
- `baseline` is used only by `cutover.sh`. `repair` is manual break-glass over SSH through
  `lib/flyway.sh`; `migrate.sh` never runs either. `clean` is blocked everywhere (`FLYWAY_CLEAN_DISABLED=true`).

### Secrets

The connection string is parsed by `parse_npgsql` (fail-closed). Accepted keys: Host/Server, Port,
Database/DB, Username/User Name/UserId/User Id/UID, Password/PSW/PWD. Every other key fails, including pool
and timeout keys and `SSL Mode`; the error names the key only when it is a known Npgsql keyword, never a value.
Host and Database must match `[A-Za-z0-9._-]+`, Port is 1–65535, and control characters are rejected.

The password reaches Flyway and psql only through a mode-600 `--env-file` that is deleted on exit.
It is never on the command line, in the JDBC URL or in the log.

### Pinned images

- Flyway: `flyway/flyway:13.13.0-alpine` pinned by index digest in `lib/flyway.sh`.
- psql client: `postgres:17-alpine` (17.12 on 2026-12-10) pinned by index digest in `lib/psql.sh`.
  psql 17 reads older servers. The database server version is not pinned: databases are external endpoints.

## Script naming and versions

- `V1__baseline.sql` is the baseline of every database.
- Later scripts: `V<yyyyMMddHHmm>__<snake_case_description>.sql`, for example `V202612101530__add_account_note.sql`.
  The version is an integer, ordered numerically (Flyway and the test helper sort the same way).
- Only files matching `^V[0-9]+__[a-z0-9_]+\.sql$` may sit in a DB folder. `lib/flyway.sh` exits 2 on any
  other file, because callbacks (`beforeMigrate.sql`, …) and `R__*.sql` would run without a history row
  or a checksum.
- **Never edit a script once it has been applied anywhere.** Write a new script instead. Scripts keep LF line
  endings (`.gitattributes`), so the Flyway checksum is the same on every OS.
- No `${…}` placeholders (`FLYWAY_PLACEHOLDER_REPLACEMENT=false`).

## Transactions (`FLYWAY_GROUP=true`)

All pending scripts of one database run in **one** transaction. If one script fails, every pending script of
that run is rolled back, the database stays at its previous version and `flyway_schema_history` gets no row.
Verified: V2 (valid) + V3 (syntax error) on a V1 database → exit 1, `Changes successfully rolled back`,
`info` still shows version 1 with V2 and V3 `Pending`, the V2 table does not exist.

`CREATE INDEX CONCURRENTLY` cannot run inside a transaction. Observed with Flyway 13.13.0 and group=true:

- a CIC script that is the **only** pending script runs as `[non-transactional]` and succeeds;
- a CIC script pending **together with** a transactional script fails before anything is applied:
  `Detected both transactional and non-transactional migrations within the same migration group`, exit 1,
  both stay `Pending`.

Not observed here, but documented by Flyway (research for THM-25): a failed non-transactional script is
recorded as failed and needs manual cleanup plus `repair`. Keep CIC out of normal deploys (see CONVENTIONS).

## Safety guard on databases without history

`FLYWAY_BASELINE_ON_MIGRATE=false`: `migrate` on a non-empty `public` schema without
`flyway_schema_history` fails (`Found non-empty schema(s) "public" but no schema history table`).
V1 therefore never runs on a live database that was created by EF; such databases are baselined at version 1
by `cutover.sh` after a drift check. Never enable `baselineOnMigrate`.

## Cutover (EF-managed database → Flyway)

`cutover.sh <db-key>` runs before `migrate.sh` on every deploy and is safe to repeat. Same inputs as `migrate.sh`.

| Live state | Result |
|---|---|
| `flyway_schema_history` exists | `already cut over`, exit 0 |
| `public` has no table | `empty schema, migrate will apply V1`, exit 0 |
| tables, no `flyway_schema_history` | steps 1–5 below; `CUTOVER OK` (exit 0) or `CUTOVER FAILED at step <n>` (exit 1) |

1. **Precheck:** the last row of `__EFMigrationsHistory` must be the last EF migration of the database (table in
   *How the baselines were generated*). Only `SELECT` touches that table; it is kept as is.
2. **Expected database:** a temporary `postgres:<live major>-alpine` container (`thm25-cutover-<db>-<random>`,
   random password, image pulled only when missing) gets V1 through Flyway. Same major as live, because
   `pg_get_indexdef`/`format_type` run server-side.
3. **Drift:** `tools/schema-diff.sh` expected vs live; any `MISSING in live` / `EXTRA in live` line stops the cutover.
4. **Seed (identity only):** `tools/seed-listing.sql` checks that every seed role (id, name) and OAuth client
   (id, client_id) exists on live. Configuration columns and extra rows on live are not compared.
5. **Baseline:** `flyway baseline -baselineVersion=1 -baselineDescription=cutover-from-efcore` writes one history row;
   V1 does not run. `info` must then show the Baseline row.

A failed step writes nothing to the live database. Env-files and listings live in a mode-700 temp dir; the temp
container and the dir are removed on exit, INT, TERM and HUP, and containers left by a killed run are removed at
the next start. `cutover.sh` is the only caller of `baseline`.

What to do when it fails:

- **Step 1** (EF history behind): redeploy the commit before this release for that service so the old API migrates
  EF to its last migration, then deploy the new release again.
- **Step 3/4** (drift, missing seed): read each reported line, fix the live database or open an issue.
  Never edit V1 to match one drifted environment.
- A managed database may show `EXTRA` objects owned by the provider; add an explicit allowlist in `cutover.sh`
  only after seeing them on development, reviewed in a PR.

Tests: `bash database/tests/cutover.test.sh` (Docker; 8 scenarios plus secret, leftover and TERM checks).

## Comparing schemas

```bash
source database/lib/npgsql-connection.sh; source database/lib/psql.sh
parse_npgsql "$EXPECTED_CONN" && write_pg_env /tmp/expected.pgenv   # mode 600
parse_npgsql "$LIVE_CONN" && write_pg_env /tmp/live.pgenv
bash database/tools/schema-diff.sh /tmp/expected.pgenv /tmp/live.pgenv
```

Output is `OK: 0 differences (N objects)` (exit 0) or one `MISSING in live:` / `EXTRA in live:` line per
difference plus `DRIFT: n difference(s)` (exit 1). The listing covers extensions, relations, columns (type,
NOT NULL, identity, default), constraints, indexes (with predicate and expression), triggers, functions and
enums; it ignores column order, `__EFMigrationsHistory`, `flyway_schema_history` and extension-owned objects.
It is fail-closed: a listing error on either side, an empty expected listing, or an argument that is not a
readable file exits 2 and never prints `OK`.

## How the baselines were generated (one-time, for reference)

Done on 2026-12-10; the EF migrations they came from are removed afterwards.

1. `docker run -d --name thm25-a -p 127.0.0.1:55432:5432 -e POSTGRES_PASSWORD=<tmp> postgres:17.6`,
   create `<db>_a` for the four databases.
2. Build the four `*.Api` projects, then per service
   `dnx -y dotnet-ef@10.0.12 database update --no-build --project <Svc>/<Svc>.Infrastructure --startup-project <Svc>/<Svc>.Api --connection "Host=127.0.0.1;Port=55432;Database=<db>_a;…"`
   with dummy `JwtSettings__SecretKey/Issuer/Audience`. Last migration per database:

   | db-key | Last EF migration |
   |---|---|
   | identity | `20261005142618_UpgradeOpenIddictTokenType` |
   | corefinance | `20261106090000_AddDebtLinkageToTransactionsAndExpectedTransactions` |
   | moneymanagement | `20250623002246_UpdatePendingChanges` |
   | planninginvestment | `20261106100000_AddDebtLifecycleAndPaymentHistory` |

3. `docker exec thm25-a pg_dump -U postgres -d <db>_a --schema-only --no-owner --no-privileges --no-comments -T 'public."__EFMigrationsHistory"'`,
   then removed `\restrict`/`\unrestrict`, `SET …`, `set_config('search_path', …)` and the version header.
   For identity, appended the `INSERT` lines of
   `pg_dump --data-only --column-inserts -t public.roles -t public.o_auth_clients` (EF `HasData` seed).
4. Verified: Flyway `migrate` of each V1 into an empty `<db>_b`, then `schema-diff.sh` A vs B →
   `OK` for 4/4 databases (identity 250, corefinance 138, moneymanagement 93, planninginvestment 64 objects).

`dotnet ef migrations script` was not used (it replays history and writes `__EFMigrationsHistory`), nor
`dbcontext script` (it misses the raw-SQL index `ux_expected_template_day`). Data backfills of old migrations
are not in V1: V1 only runs on empty databases.
