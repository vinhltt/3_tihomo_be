# database/ — SQL schema scripts (Flyway)

Versioned SQL scripts in this folder are the only source of the PostgreSQL schema for the four backend
databases. They are applied by Flyway OSS, never by the APIs. EF Core stays the runtime ORM only.
No .NET project references this folder. Before writing a script, read [CONVENTIONS.md](CONVENTIONS.md).
Local dev databases: `cp .env.example .env`, `docker compose -f docker-compose.infrastructure.yml up -d`, then
`bash database/migrate.sh migrate identity corefinance moneymanagement planninginvestment`, all from the root of the be repository.

## Layout

```text
database/
├── migrate.sh                    # entry point: migrate|info|validate <db-key>...
├── cutover.sh                    # one-time EF -> Flyway switch: precheck, drift, seed, baseline
├── pipeline-migrate.sh           # deploy step on the server: detached run, per-environment lock, 3 passes
├── CONVENTIONS.md                # how to write a schema change: naming, expand/contract, break-glass, PR checklist
├── lib/
│   ├── npgsql-connection.sh      # parse_npgsql: Npgsql connection string -> PG_* (never prints values)
│   ├── flyway.sh                 # run_flyway: the only place that runs the Flyway image
│   ├── psql.sh                   # write_pg_env, run_psql: pinned psql client image
│   └── dotenv.sh                 # load_db_env: fill unset variables from the be .env (dev machines)
├── tools/
│   ├── schema-listing.sql        # canonical catalog listing, one line per object
│   ├── schema-diff.sh            # compare two databases by listing
│   └── seed-listing.sql          # identity seed keys checked by cutover.sh
├── tests/
│   ├── npgsql-connection.test.sh # bash tests for parse_npgsql
│   ├── cutover.test.sh           # cutover scenarios against a throwaway PostgreSQL
│   ├── pipeline-migrate.test.sh  # pipeline-migrate.sh with fake cutover/migrate (no Docker)
│   └── dotenv.test.sh            # load_db_env and the be .env fallback (no Docker)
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

On a dev machine, put the variables in `.env` at the root of the be repository (`cp .env.example .env`, the file
`docker-compose.infrastructure.yml` also reads; gitignored) and run without `export`:

```bash
bash database/migrate.sh info corefinance
```

Or export them; a variable set in the environment always wins over `.env`:

```bash
export COREFINANCE_DB_CONNECTION_STRING='Host=db.internal;Port=5432;Database=corefinance;Username=corefinance_user;Password=…'
export TIHOMO_DB_NETWORK=host            # docker network for the Flyway/psql containers (default: host)
bash database/migrate.sh info corefinance
bash database/migrate.sh validate corefinance
bash database/migrate.sh migrate corefinance identity
```

- Only `migrate`, `info` and `validate` are allowed; anything else exits 2 (`command not allowed`).
  An unknown db-key exits 2. A missing connection-string variable exits 1 and names the variable.
- `.env` is read as data, never sourced (`lib/dotenv.sh`): only `<KEY>_DB_CONNECTION_STRING` of the requested
  db-keys and `TIHOMO_DB_NETWORK`, and only when unset or empty; the last line wins and one outer single quote is
  removed. `cutover.sh` does the same. On the server `pipeline-migrate.sh` exports every variable, so this file is not used.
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
   The one exception is `EXTRA in live: extension <name>` where `<name>` is in `TOLERATED_LIVE_EXTENSIONS` at the top
   of `cutover.sh` (today only `uuid-ossp`, created by `postgres/init-unified-db.sql` in `identity`): provisioning,
   not app schema. Any other extra extension stops the cutover too. To get past it, drop the extension on live, or add
   its name to `TOLERATED_LIVE_EXTENSIONS` in a PR reviewed like any schema change.
4. **Seed (identity only):** `tools/seed-listing.sql` checks that every seed role (id, name) and OAuth client
   (id, client_id) exists on live. Configuration columns and extra rows on live are not compared.
5. **Baseline:** `flyway baseline -baselineVersion=1 -baselineDescription=cutover-from-efcore` writes one history row;
   V1 does not run. `info` must then show the Baseline row.

A failed step writes nothing to the live database. Env-files and listings live in a mode-700 temp dir; the temp
container and the dir are removed on exit, INT, TERM and HUP, and containers left by a killed run are removed at
the next start. `cutover.sh` is the only caller of `baseline`.

What to do when it fails:

- **Step 1** (EF history behind): first deploy a root commit that sets `src/be` to `7f40c1e` and keeps the workflow from before this release (its APIs migrate EF at start-up). The new workflow cannot deploy that be commit: `[8b2]` stops on the missing `pipeline-migrate.sh`. Then deploy the new release again.
- **Step 3/4** (drift, missing seed): read each reported line, fix the live database or open an issue.
  Never edit V1 to match one drifted environment.
- A managed database may show `EXTRA` objects owned by the provider; add an explicit allowlist in `cutover.sh`
  only after seeing them on development, reviewed in a PR.

Tests: `bash database/tests/cutover.test.sh` (Docker; 10 scenarios plus secret, leftover and TERM checks).

## Pipeline (deploy-backend-apis.yml, step [8b2/10])

The deploy job migrates the databases of the services it deploys (`identity-api` → `identity`,
`corefinance-api` → `corefinance`) after infrastructure readiness ([8b]) and before any API is built or replaced
([8c]). A failed migration fails the job: [8c] does not run, the running APIs stay as they are, and Discord reports
`Database migration failed: <db>, <step>`.

The step only starts and follows a run of `pipeline-migrate.sh` on the server:

1. `pipeline-migrate.sh start <env> <run-id> <db-key>...` starts the run with `setsid nohup` and returns. A cancelled
   workflow or a dropped SSH session does not stop it.
2. `pipeline-migrate.sh wait <env> <run-id>` prints the run log until the run ends and exits with its exit code. The step
   reconnects up to 5 times when SSH drops (exit 255).

The run takes the lock of its environment (a second run waits up to 10 minutes), reads `COMPOSE_PROJECT_NAME` and the
`<KEY>_DB_CONNECTION_STRING` values from the deploy `.env`, runs Flyway on the compose network
`<COMPOSE_PROJECT_NAME>_tihomo-network`, pulls an image only when it is missing, and then:

| Pass | Command | For |
|---|---|---|
| 1 | `cutover.sh <db>` | every DB, before anything is migrated |
| 2 | `migrate.sh validate <db>`, `migrate.sh info <db>` | every DB; `info` lists the `Pending` scripts of this run |
| 3 | `migrate.sh migrate <db>`, then `info` | each DB in turn |

Passes 1 and 2 must pass for every DB before any DB is migrated. Pass 3 is one transaction per DB (`FLYWAY_GROUP`), not
across DBs: if the second DB fails, the first one stays on its new version, which the expand/contract rule keeps safe for
the old APIs. Fix it with a new script and deploy again.

State lives next to the per-branch deploy folders, in `<DEPLOY_PATH>/.migrate/<environment>/` (mode 700). The script
derives `<DEPLOY_PATH>` by removing `/deploy_<DEPLOY_BRANCH>` (from `.env`) from its deploy folder, so every branch
deploying to one environment shares one lock:

| File | Content |
|---|---|
| `lock` | flock of the environment |
| `<run-id>.log` | full run log (`<run-id>` = `<GITHUB_RUN_ID>-<GITHUB_RUN_ATTEMPT>`); the newest 20 are kept |
| `<run-id>.status` | exit code, written when the run ends |
| `<run-id>.result` | `db=<db> step=<step> version=<version>`, only when the run failed; `version=none` means the DB has no Flyway version yet (still EF-managed) |

First deploy of this pipeline to an environment: the EF history of each DB must end at the last EF migration that V1
was built from (identity `20261005142618_UpgradeOpenIddictTokenType`, corefinance
`20261106090000_AddDebtLinkageToTransactionsAndExpectedTransactions`, i.e. be `develop` at `7f40c1e`). An older history
stops the cutover at step 1 and no API is replaced. Deploy a root commit that sets `src/be` to `7f40c1e` and keeps the workflow from before this release (its APIs migrate EF at start-up). The new workflow cannot deploy that be commit: `[8b2]` stops on the missing `pipeline-migrate.sh`. Then deploy the new release again.

When the job lost its connection or timed out, look on the server:

```bash
bash <deploy-dir>/src/be/database/pipeline-migrate.sh wait <environment> <run-id>   # log + final exit code
cat <DEPLOY_PATH>/.migrate/<environment>/<run-id>.result
# current versions (connection strings from the deploy .env, network <COMPOSE_PROJECT_NAME>_tihomo-network)
bash <deploy-dir>/src/be/database/migrate.sh info identity corefinance
```

Tests: `bash database/tests/pipeline-migrate.test.sh` (no Docker; start/wait, re-attach after a killed wait, lock
ordering, failure on the second DB at migrate and at cutover, input and secret checks).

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
