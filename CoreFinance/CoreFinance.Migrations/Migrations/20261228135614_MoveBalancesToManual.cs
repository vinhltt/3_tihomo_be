using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreFinance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MoveBalancesToManual : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Release 2 of the balance split, data only. EF runs these statements in one transaction. The previous release
            // is still writing: without the lock, a mark it has already read could be saved over the marks below and lose
            // their position. Its running writes finish first; transactions goes first, as they read it before the marks.
            migrationBuilder.Sql("LOCK TABLE transactions, account_balance_states IN ACCESS EXCLUSIVE MODE;");

            // The old numbers are kept in BalanceManual and BalanceBank, soft-deleted rows included; a value already
            // stored there wins.
            migrationBuilder.Sql(
                """
                UPDATE transactions
                SET balance_manual = coalesce(balance_manual, balance),
                    balance_bank = coalesce(balance_bank, balance_compare),
                    balance = NULL;
                """);

            // Every account is recalculated from its first row. An account without owner (null or the empty id) gets no
            // mark: the job runs per owner and could never finish it. due_at holds UTC.
            migrationBuilder.Sql(
                """
                INSERT INTO account_balance_states (id, account_id, user_id, status, recalculate_from, due_at, failure_count)
                SELECT gen_random_uuid(), id, user_id, 1, NULL, now() AT TIME ZONE 'UTC', 0
                FROM accounts
                WHERE user_id IS NOT NULL AND user_id <> '00000000-0000-0000-0000-000000000000'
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
            // Irreversible: after Up the system writes Balance, so the old numbers cannot be put back safely.
            migrationBuilder.Sql(
                "DO $$ BEGIN RAISE EXCEPTION 'irreversible: 20261228135614_MoveBalancesToManual'; END $$;");
        }
    }
}
