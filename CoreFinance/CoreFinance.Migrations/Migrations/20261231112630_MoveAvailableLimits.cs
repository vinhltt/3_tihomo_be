using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreFinance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MoveAvailableLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Moves the limit numbers a client had sent for cards, data only. EF runs these statements in one
            // transaction. The previous release is still writing: as in MoveBalancesToManual, a mark it has already
            // read could be saved over the marks below, so both tables also block reads. Its running writes finish
            // first; transactions goes first, as they change it before they read the marks.
            migrationBuilder.Sql("LOCK TABLE transactions, account_balance_states IN ACCESS EXCLUSIVE MODE;");

            // A card written between the statements below could be marked without being moved, or carry a negative
            // number past the check. This mode stops writes only: plain reads and the table lock of FOR UPDATE and FOR
            // SHARE pass, so a transaction write that has read accounts and goes on to transactions does not block it,
            // as a stronger mode would. A writer caught between its first lock on these rows and its next table can
            // still deadlock with the migration; PostgreSQL then aborts one side, and an aborted migration has changed
            // nothing.
            migrationBuilder.Sql("LOCK TABLE accounts IN SHARE ROW EXCLUSIVE MODE;");

            // A negative number cannot be a credit limit, and the migration does not correct amounts. A locked card row
            // with an old number cannot be written; its user unlocks it and the migration runs again. This check answers
            // first with a readable message, and the balance lock trigger stays on as the last guard. Each message holds
            // a count only.
            migrationBuilder.Sql(
                """
                DO $$
                DECLARE
                    negative bigint;
                    locked_rows bigint;
                BEGIN
                    SELECT count(*) INTO negative FROM accounts WHERE type = 2 AND available_limit < 0;
                    IF negative > 0 THEN
                        RAISE EXCEPTION 'credit card accounts with a negative available_limit: %', negative;
                    END IF;
                    SELECT count(*) INTO locked_rows
                    FROM transactions t
                    JOIN accounts a ON a.id = t.account_id
                    WHERE a.type = 2 AND t.is_balance_locked AND t.available_limit IS NOT NULL;
                    IF locked_rows > 0 THEN
                        RAISE EXCEPTION 'locked credit card transactions with an old available_limit: %', locked_rows;
                    END IF;
                END $$;
                """);

            // Cards only (type 2), soft-deleted ones included; a value already stored in the target wins. Rows without
            // an old number are not written, so a locked one does not stop the migration.
            migrationBuilder.Sql(
                """
                UPDATE accounts
                SET credit_limit = coalesce(credit_limit, available_limit),
                    available_limit = NULL
                WHERE type = 2 AND available_limit IS NOT NULL;

                UPDATE transactions t
                SET available_limit_manual = coalesce(t.available_limit_manual, t.available_limit),
                    available_limit = NULL
                FROM accounts a
                WHERE a.id = t.account_id AND a.type = 2 AND t.available_limit IS NOT NULL;
                """);

            // Every card with an owner is recalculated from its first row. The previous release is still running its
            // job, which would take a due mark and compute no limit, so the marks are due after the deploy has replaced
            // it. due_at holds UTC.
            migrationBuilder.Sql(
                """
                INSERT INTO account_balance_states (id, account_id, user_id, status, recalculate_from, due_at, failure_count)
                SELECT gen_random_uuid(), id, user_id, 1, NULL, now() AT TIME ZONE 'UTC' + interval '1 hour', 0
                FROM accounts
                WHERE type = 2 AND user_id IS NOT NULL AND user_id <> '00000000-0000-0000-0000-000000000000'
                ON CONFLICT (account_id) DO UPDATE
                SET user_id = excluded.user_id,
                    status = excluded.status,
                    recalculate_from = excluded.recalculate_from,
                    due_at = excluded.due_at,
                    failure_count = excluded.failure_count;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Irreversible: after Up the system writes AvailableLimit, so the old numbers cannot be put back safely.
            migrationBuilder.Sql(
                "DO $$ BEGIN RAISE EXCEPTION 'irreversible: 20261231112630_MoveAvailableLimits'; END $$;");
        }
    }
}
