# Schema change conventions

Rules for every EF Core migration in `<Service>/<Service>.Migrations/Migrations`. The deploy migrates a database **before**
it replaces the APIs (`deploy-backend-apis.yml` step [8b2/10]), so every migration must run while the previous API
version is still serving traffic. Commands, the CI gate, the deploy and the rollback workflow: [README.md](README.md).

## Files

- Add a migration with `bash database/new-migration.sh <db-key> <PascalCaseName>`: it sets the output folder and the
  namespace (`<Service>.Infrastructure.Migrations`) and writes `database/<db>/<MigrationId>.up.sql` and `.down.sql`.
- One migration per change. The model change, the migration, its `.Designer.cs`, the model snapshot and the SQL pair go
  in **one commit**.
- A migration merged into `develop` is never edited, renamed or deleted (`*ModelSnapshot.cs` excepted): EF Core has no
  checksum, so check (4) of `check-migrations.sh` enforces it in CI. Fix a mistake with a new migration.
- The `.up.sql`/`.down.sql` files are generated, never hand-edited; check (3) compares them with a fresh
  `dotnet ef migrations script`. They exist so a reviewer reads the SQL that will run.
- Use `migrationBuilder.Sql(...)` only for what the model cannot express (for example the expression index
  `ux_expected_template_day`), and give it a Down that removes exactly what it created.

## Expand / contract

A change that would break the running API is split across at least two deploys:

| Change | Deploy 1 (expand) | Deploy 2+ (contract) |
|---|---|---|
| Add a column | nullable, or `NOT NULL` with a `DEFAULT` | make it `NOT NULL` only after every row has a value |
| Rename a column | add the new column; the API writes both and reads the new one; backfill in a migration | drop the old column once no deployed API version reads it |
| Change a type | new column of the new type, as for a rename | drop the old column |
| Drop a column or table | stop using it in the API first | drop it in a later deploy (a contract migration, see Down rules) |
| Add a unique index, FK or `CHECK` | check live data first (read-only query); hand violations to the data owner | add the constraint |

Rollback of the API (deploying the previous commit) must keep working: the previous API version runs against the new
schema without any Down being run. Down is a separate, approved operation (below), never part of a deploy.

## Down rules

- Every new migration has a Down, and that Down removes only what its own Up created (the column, table or index it
  added; the definition it changed, put back). It never touches other data.
- A **contract** migration (drops a column or table) has a Down that refuses to run, so the migration cannot be reversed;
  to move on, write a new migration. Write it as SQL, not as a C# `throw`:

  ```csharp
  protected override void Down(MigrationBuilder migrationBuilder)
  {
      migrationBuilder.Sql("DO $$ BEGIN RAISE EXCEPTION 'irreversible: <MigrationId>'; END $$;");
  }
  ```

  `dotnet ef migrations script` calls `Down()` to write `.down.sql`, so a `throw` breaks the generation and check (5)
  fails the PR. The `irreversible:` marker in `.down.sql` puts the MigrationId in `<db>.irreversible.txt`
  (`build-bundles.sh`), and `pipeline-migrate.sh rollback` refuses any rollback whose range crosses it.
- Down runs only through the manual, approved workflow `rollback-database.yml` of the root repository: never in a
  deploy, never by hand on a deployed database.
- **Exemption:** the 18 migrations restored from be `develop` `7f40c1e` (thm-25) keep the Down EF Core generated for
  them; they are not rewritten to these rules. Any migration added after them follows the rules.

  | db-key | Restored migrations |
  |---|---|
  | identity (5) | `20250622090100_InitialCreate`, `20250622153945_ConsolidateDbContextAndAddUserLogin`, `20250706044938_FixPendingModelChanges`, `20250706135843_EnhancedApiKeyManagement`, `20261005142618_UpgradeOpenIddictTokenType` |
  | corefinance (7) | `20250622083626_InitialCreate`, `20250813034500_FixUserIdMappingAndPendingChanges`, `20250813053354_RemoveUserIdFromEntities`, `20251011085703_AddCodeToAccount`, `20251011145528_AddNoAndLastSyncTransactionId`, `20261007120000_EnforceExpectedTransactionIntegrity`, `20261106090000_AddDebtLinkageToTransactionsAndExpectedTransactions` |
  | moneymanagement (2) | `20250622083643_InitialCreate`, `20250623002246_UpdatePendingChanges` |
  | planninginvestment (4) | `20250622084217_InitialCreate`, `20250623004615_UpdatePendingChanges`, `20250623004833_AddSnakeCaseNamingConvention`, `20261106100000_AddDebtLifecycleAndPaymentHistory` |

## Constraints and data

- A migration that adds a unique index, FK or `CHECK` never dedupes, rewrites or deletes data to make it fit. Data that
  violates it is a blocker for the data owner, not a reason to relax or drop the constraint.

## Binding rules (core-finance)

- Keep PostgreSQL `xmin` as the concurrency token; never add a version column in its place.
- Keep `ux_expected_template_day` (template + calendar day of `expected_date`, soft-deleted rows included) and
  `ux_expected_actual_transaction` (non-null `actual_transaction_id`). A failed unique creation on live data is a
  blocker to hand to the data owner, never a reason to drop or relax the index.
- Never rewrite generated ExpectedTransaction periods in a migration.
- Never add a `CHECK` that existing live rows would violate.
- Once a row of `transactions` is locked (`is_balance_locked`), the trigger `balance_lock_update` refuses an `UPDATE` that
  changes any of its columns outside the allow-list, a new column included (SQLSTATE `BL001`), and the deploy stops. The
  setting `corefinance.balance_lock` does not lift this. A migration that backfills such a column turns the trigger off
  and on again inside the same migration, so both happen in one transaction:

  ```csharp
  migrationBuilder.Sql("""
      ALTER TABLE transactions DISABLE TRIGGER balance_lock_update;
      UPDATE transactions SET <new column> = <value>;
      ALTER TABLE transactions ENABLE TRIGGER balance_lock_update;
      """);
  ```

  Such a backfill never changes the amounts, balances, date, `no` or account of a locked row. Writes to `transactions`
  wait until the migration commits, so keep it short. `ADD COLUMN ... DEFAULT` needs none of this.
- The allow-list of `guard_transaction_balance_lock()` holds column names: a migration that renames or replaces one of
  those columns also replaces the function.

## Transactions and `CREATE INDEX CONCURRENTLY`

EF Core takes an exclusive lock on the PostgreSQL side before applying migrations, so two runs never apply a migration
twice. The pending migrations of a run are not applied as one unit: when one fails, the database may stay at an
intermediate MigrationId (`version=` in the result line says which), and there is no transaction across databases
either. Expand/contract keeps both cases safe for the running API.

`CREATE INDEX CONCURRENTLY` cannot run inside a transaction, so it is not allowed in a normal deploy. An index on a table
too large for a plain `CREATE INDEX` needs its own reviewed plan; there is no tested procedure for it yet.

## When a migration fails in a deploy

1. The job stops at [8b2]: no API is rebuilt or replaced, Discord reports
   `Database migration failed: <db>, <step>, migration <MigrationId>`, and the orchestrator does not deploy the frontend
   or the tunnel.
2. The step log ends with `MIGRATE_RESULT db=<db> step=<step> version=<last applied> failed=<MigrationId>`. With
   `step=migrate` `version` is where the database stopped; with `step=precheck` nothing ran (the log says why: missing
   connection string, missing bundle, history ahead of the code, tables without `__EFMigrationsHistory`).
3. Fix it with a **new** migration (never edit the merged one), merge, and deploy again. Do not run Down to "undo" a
   failed deploy: the previous API version already runs on the expanded schema.

Parallel deploys to one environment need no coordination: a second run waits for the environment lock (up to 10 minutes).

## Review checklist (paste into the PR)

```markdown
- [ ] New migrations: <MigrationIds>, created with database/new-migration.sh; their .up.sql and .down.sql were read
- [ ] Each migration runs against the previous API version (expand/contract); nothing is dropped or renamed in the deploy that stops using it
- [ ] No merged migration was edited, renamed or deleted
- [ ] Model change and migration in one commit; BASE_REF=origin/develop bash database/check-migrations.sh passes
- [ ] New NOT NULL columns have a DEFAULT or a backfill; new unique indexes/FKs/CHECKs were checked against live data (read-only); no dedupe
- [ ] No CREATE INDEX CONCURRENTLY
- [ ] Core-finance binding rules kept (xmin, ux_expected_template_day, ux_expected_actual_transaction, generated periods)
- [ ] A backfill of transactions works with locked rows (core-finance binding rules: balance_lock_update)
- [ ] Each Down removes only what its Up created; a contract migration has the irreversible Down
- [ ] "Down loses data" lines below filled in
- [ ] bash database/migrate.sh update <db-key> passes on a local database
```

## "Down loses data" checklist

Add one line per new migration to the PR, so whoever approves a rollback later can see what its Down destroys:

```markdown
- [ ] <MigrationId>: Down loses data: no | yes, <what: the column/table it drops and the values written to it since Up>
- [ ] Irreversible (contract) migrations in this PR: <MigrationIds with the irreversible marker> | none
```

Before approving a run of `rollback-database.yml` (environment `database-rollback-<environment>`), the reviewer reads the
list of migrations whose Down will run (summary of the `plan` job, newest first) and, for each, its "Down loses data"
line. Rules the workflow and `pipeline-migrate.sh` enforce:

- Target `0` (revert every migration) is refused by the workflow input and by the server.
- A range that crosses an irreversible migration is refused.
- **corefinance** before `20261007120000_EnforceExpectedTransactionIntegrity` needs `allow_integrity_down` (server side:
  `ALLOW_INTEGRITY_DOWN=1`). Its Down drops `ux_expected_template_day` and `ux_expected_actual_transaction`, the unique
  indexes that stop duplicate expected transactions and double-linked actuals. Until the migration is applied again,
  duplicates can be written, and then the Up fails on them (it does not dedupe): a blocker for the data owner. Tick the box
  only after reading the Down list.

The `develop` → `master` PR is the review gate for production: before approving the production deploy, read
`git diff <production sha>..<new sha> -- src/be/database` (from the root repository).
