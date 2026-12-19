using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PlanningInvestment.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDebtLifecycleAndPaymentHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "creditor",
                table: "debts",
                newName: "counterparty");

            migrationBuilder.AddColumn<int>(
                name: "direction",
                table: "debts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "disbursement_origin",
                table: "debts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "disbursement_transaction_id",
                table: "debts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "initial_balance",
                table: "debts",
                type: "numeric(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "labels_sync_pending",
                table: "debts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "pending_disbursement_request",
                table: "debts",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "pending_operation",
                table: "debts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "pending_schedule_request",
                table: "debts",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "schedule_method",
                table: "debts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "schedule_version",
                table: "debts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateOnly>(
                name: "start_date",
                table: "debts",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.AddColumn<int>(
                name: "status",
                table: "debts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Existing debts are borrowed money. The balance on record becomes the initial balance, the start date is the
            // creation day in UTC+7, and the status follows is_active. Rows without a user_id stay in the table but are no
            // longer visible to anyone, because every read is filtered by owner.
            migrationBuilder.Sql(
                """
                UPDATE debts
                SET initial_balance = current_balance,
                    start_date = (COALESCE(created_at, now()) AT TIME ZONE INTERVAL '7 hours')::date,
                    status = CASE WHEN is_active THEN 1 ELSE 3 END;
                ALTER TABLE debts
                    ALTER COLUMN direction DROP DEFAULT,
                    ALTER COLUMN initial_balance DROP DEFAULT,
                    ALTER COLUMN pending_operation DROP DEFAULT,
                    ALTER COLUMN schedule_version DROP DEFAULT,
                    ALTER COLUMN start_date DROP DEFAULT,
                    ALTER COLUMN status DROP DEFAULT;
                """);

            migrationBuilder.CreateTable(
                name: "debt_payments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    debt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    principal = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    interest = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    payment_date = table.Column<DateOnly>(type: "date", nullable: true),
                    status = table.Column<int>(type: "integer", nullable: false),
                    counted_in_initial_balance = table.Column<bool>(type: "boolean", nullable: false),
                    transaction_id = table.Column<Guid>(type: "uuid", nullable: true),
                    expected_transaction_id = table.Column<Guid>(type: "uuid", nullable: true),
                    account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    client_idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                    pending_operation = table.Column<int>(type: "integer", nullable: true),
                    cancelled_from_status = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    create_by = table.Column<string>(type: "text", nullable: true),
                    update_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<string>(type: "text", nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_debt_payments", x => x.id);
                    table.ForeignKey(
                        name: "fk_debt_payments_debts_debt_id",
                        column: x => x.debt_id,
                        principalTable: "debts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_debt_payments_debt_status",
                table: "debt_payments",
                columns: new[] { "debt_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_debt_payments_id",
                table: "debt_payments",
                column: "id");

            migrationBuilder.CreateIndex(
                name: "ux_debt_payments_user_client_key",
                table: "debt_payments",
                columns: new[] { "user_id", "client_idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_debt_payments_user_expected_transaction",
                table: "debt_payments",
                columns: new[] { "user_id", "expected_transaction_id" },
                unique: true,
                filter: "status <> 3");

            migrationBuilder.CreateIndex(
                name: "ux_debt_payments_user_transaction",
                table: "debt_payments",
                columns: new[] { "user_id", "transaction_id" },
                unique: true,
                filter: "status <> 3");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "debt_payments");

            migrationBuilder.DropColumn(
                name: "direction",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "disbursement_origin",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "disbursement_transaction_id",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "initial_balance",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "labels_sync_pending",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "pending_disbursement_request",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "pending_operation",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "pending_schedule_request",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "schedule_method",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "schedule_version",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "start_date",
                table: "debts");

            migrationBuilder.DropColumn(
                name: "status",
                table: "debts");

            migrationBuilder.RenameColumn(
                name: "counterparty",
                table: "debts",
                newName: "creditor");
        }
    }
}
