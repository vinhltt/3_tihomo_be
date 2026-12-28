using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreFinance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionBalanceColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "balance",
                table: "transactions",
                type: "numeric(18,2)",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,2)");

            migrationBuilder.AddColumn<decimal>(
                name: "balance_bank",
                table: "transactions",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "balance_manual",
                table: "transactions",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "account_balance_states",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    recalculate_from = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    due_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: false),
                    failure_count = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp without time zone", nullable: true),
                    create_by = table.Column<string>(type: "text", nullable: true),
                    update_by = table.Column<string>(type: "text", nullable: true),
                    is_deleted = table.Column<string>(type: "text", nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_account_balance_states", x => x.id);
                    table.ForeignKey(
                        name: "fk_account_balance_states_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_account_balance_states_account_id",
                table: "account_balance_states",
                column: "account_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_account_balance_states_id",
                table: "account_balance_states",
                column: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "account_balance_states");

            migrationBuilder.DropColumn(
                name: "balance_bank",
                table: "transactions");

            migrationBuilder.DropColumn(
                name: "balance_manual",
                table: "transactions");

            // Written by hand: the generated AlterColumn fills every empty balance with 0, an invented number. PostgreSQL
            // refuses this statement while a balance is empty, so the whole Down is rolled back.
            migrationBuilder.Sql("ALTER TABLE transactions ALTER COLUMN balance SET NOT NULL;");
        }
    }
}
