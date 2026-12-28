using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreFinance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountInitDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "init_date",
                table: "accounts",
                type: "date",
                nullable: true);

            // Abort before touching data when a live transaction has lost its owner. Nothing is repaired here, and the
            // message carries the row count only. Soft-deleted transactions cannot be read back, so they do not block.
            migrationBuilder.Sql(
                """
                DO $$
                DECLARE
                    offending_rows bigint;
                BEGIN
                    SELECT count(*) INTO offending_rows
                    FROM transactions AS t
                    LEFT JOIN accounts AS a ON a.id = t.account_id
                    WHERE t.is_deleted IS NULL
                      AND (t.user_id IS NULL OR a.id IS NULL OR a.user_id IS DISTINCT FROM t.user_id);

                    IF offending_rows > 0 THEN
                        RAISE EXCEPTION 'AddAccountInitDate aborted: % live transaction row(s) have a missing owner, a missing account or an owner other than the account owner', offending_rows;
                    END IF;
                END $$;
                """);

            // Number the rows without "no", soft-deleted ones included: they continue after the largest whole "no" of
            // the same account and UTC+7 date. Existing values are kept.
            migrationBuilder.Sql(
                """
                UPDATE transactions AS t
                SET no = numbered.new_no
                FROM (
                    SELECT id,
                           coalesce(floor(max(no) OVER (PARTITION BY account_id, (transaction_date + interval '7 hours')::date)), 0)
                           + row_number() OVER (PARTITION BY account_id, (transaction_date + interval '7 hours')::date, no IS NULL
                                                ORDER BY transaction_date, created_at, id) AS new_no
                    FROM transactions
                ) AS numbered
                WHERE numbered.id = t.id AND t.no IS NULL;
                """);

            // Every account, soft-deleted ones included: the earlier UTC+7 date of its first live transaction and its
            // creation (least ignores a missing side), or the upgrade date when both are missing.
            migrationBuilder.Sql(
                """
                UPDATE accounts AS a
                SET init_date = coalesce(
                    least(
                        (SELECT (min(t.transaction_date) + interval '7 hours')::date
                         FROM transactions AS t
                         WHERE t.account_id = a.id AND t.is_deleted IS NULL),
                        (a.created_at + interval '7 hours')::date),
                    (now() AT TIME ZONE 'UTC' + interval '7 hours')::date);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Only the column is removed; the backfilled "no" values stay.
            migrationBuilder.DropColumn(
                name: "init_date",
                table: "accounts");
        }
    }
}
