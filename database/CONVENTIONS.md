# Schema change conventions

Rules for every SQL script under `database/<db-key>/`. The deploy pipeline migrates a database **before** it replaces
the APIs (`deploy-backend-apis.yml` step [8b2/10]), so every script must run while the previous API version is still
serving traffic. See [README.md](README.md) for the scripts and the pipeline.

## Files and versions

- Name: `V<yyyyMMddHHmm>__<snake_case_description>.sql` in the folder of its database, for example
  `database/corefinance/V202612101530__add_account_note.sql`. The timestamp is the version, an integer ordered
  numerically: it must be greater than every script already merged (README, *Script naming and versions*).
- One script per change. A script merged into `develop` is never edited, renamed or deleted: Flyway validates
  checksums, and an edited script fails every later deploy. Fix a mistake with a new script.
- The EF Core model change and its script go in the **same PR**. `SchemaModelGuardTests` (one per service) builds a
  database from the scripts and fails when the model holds a table, column, type, nullability or index that the scripts
  do not create.
- `dotnet ef dbcontext script` may produce a draft. Read the draft line by line and keep only what the change needs:
  it prints the whole schema, and it knows nothing of the binding rules below.

## Expand / contract

A change that would break the running API is split across at least two deploys:

| Change | Deploy 1 (expand) | Deploy 2+ (contract) |
|---|---|---|
| Add a column | nullable, or `NOT NULL` with a `DEFAULT` | make it `NOT NULL` only after every row has a value |
| Rename a column | add the new column; the API writes both and reads the new one; backfill in a script | drop the old column once no deployed API version reads it |
| Change a type | new column of the new type, as for a rename | drop the old column |
| Drop a column or table | stop using it in the API first | drop it in a later deploy |
| Add a unique index or `CHECK` | check live data first (read-only query); clean up in a reviewed script | add the constraint |

Rollback of the API (deploying the previous commit) must keep working: the previous API version runs against the new
schema without any script being undone. Flyway never runs a down script.

## Binding rules (core-finance)

- Keep PostgreSQL `xmin` as the concurrency token; never add a version column in its place.
- Keep `ux_expected_template_day` (template + calendar day of `expected_date`, soft-deleted rows included) and
  `ux_expected_actual_transaction` (non-null `actual_transaction_id`). A failed unique creation on live data is a
  blocker to hand to the data owner, never a reason to drop or relax the index.
- Never rewrite generated ExpectedTransaction periods in a script.
- Never add a `CHECK` that existing live rows would violate.

## Transactions and `CREATE INDEX CONCURRENTLY`

`FLYWAY_GROUP=true`: all pending scripts of one database run in one transaction. If any of them fails, that database
stays on its previous version. There is no transaction across databases: when the second database fails, the first one
keeps its new version, which expand/contract keeps safe for the old API.

`CREATE INDEX CONCURRENTLY` cannot run inside a transaction, so it is not allowed in a normal deploy. For a table too
large for a plain `CREATE INDEX`, use the break-glass procedure below in a planned window.

## When a migration fails

1. The job stops at [8b2]: no API is rebuilt or replaced, Discord reports `Database migration failed: <db>, <step>`,
   and the orchestrator does not deploy the frontend or the tunnel.
2. The failed database is back on its previous version (`MIGRATE_RESULT ... version=<v>` in the step log).
3. Fix it with a **new** script (never edit the merged one), merge, and deploy again.
4. A cutover failure (`step=cutover`) changes nothing in the database. Follow the cutover section of
   [README.md](README.md); on a failure at step 1 deploy the previous release first.

Parallel deploys to one environment need no coordination: a second run waits for the environment lock (up to
10 minutes) and then runs.

## Break-glass: `repair`

`migrate.sh` refuses `repair` on purpose. Only an operator runs it, over SSH on the server, when Flyway reports a failed
row in `flyway_schema_history` (for example after a `CREATE INDEX CONCURRENTLY` script stopped halfway):

```bash
cd <DEPLOY_PATH>/deploy_<branch>
# 1. remove what the failed script left behind, e.g. an INVALID index
#    SELECT indexrelid::regclass FROM pg_index WHERE NOT indisvalid;   then   DROP INDEX <name>;
# 2. repair the history of that database only
export COREFINANCE_DB_CONNECTION_STRING="$(grep '^COREFINANCE_DB_CONNECTION_STRING=' .env | cut -d= -f2- | sed "s/^'//; s/'$//")"
export TIHOMO_DB_NETWORK="$(grep '^COMPOSE_PROJECT_NAME=' .env | cut -d= -f2-)_tihomo-network"
bash -c 'source src/be/database/lib/flyway.sh && run_flyway corefinance repair'
# 3. deploy again from GitHub Actions
```

`run_flyway` calls `docker` directly (no `sudo` fallback, unlike `pipeline-migrate.sh`): run it as a user that can use
Docker, or as `sudo -E bash -c '…'` so the exported variables reach it.

Record every manual step (run id or issue link, what was dropped, the `repair` output) in the issue of the failed deploy.

## Review checklist (paste into the PR)

```markdown
- [ ] New scripts: <list every database/<db>/V*.sql added by this PR>
- [ ] Each script runs against the previous API version (expand/contract); nothing is dropped or renamed in the same deploy that stops using it
- [ ] No merged script was edited, renamed or deleted
- [ ] EF model and script change together; SchemaModelGuardTests pass
- [ ] New NOT NULL columns have a DEFAULT or a backfill; new unique indexes/CHECKs were checked against live data
- [ ] No CREATE INDEX CONCURRENTLY (or a break-glass plan is attached)
- [ ] Core-finance binding rules kept (xmin, ux_expected_template_day, ux_expected_actual_transaction, generated periods)
- [ ] bash database/migrate.sh validate <db> and a local migrate (bash database/migrate.sh migrate <db> against the dev compose) pass
```

The `develop` → `master` PR is the review gate for production: before approving the production deploy, read
`git diff <production sha>..<new sha> -- src/be/database` (from the root repository).
