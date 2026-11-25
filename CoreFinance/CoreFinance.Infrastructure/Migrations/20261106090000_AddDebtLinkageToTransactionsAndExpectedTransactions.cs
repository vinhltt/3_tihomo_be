using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CoreFinance.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDebtLinkageToTransactionsAndExpectedTransactions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // (EN) xmin is a PostgreSQL system column mapped as row version in the model only: no column is added.
            //      Every new column is nullable or defaulted, so existing rows are not backfilled.
            // (VI) xmin là cột hệ thống PostgreSQL, chỉ ánh xạ row version trong model: không thêm cột.
            //      Mọi cột mới đều nullable hoặc có default nên không backfill row hiện có.
            migrationBuilder.AddColumn<Guid>(
                name: "debt_creation_ref",
                table: "transactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "debt_id",
                table: "transactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "debt_link_id",
                table: "transactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "debt_link_kind",
                table: "transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "debt_link_permanent",
                table: "transactions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "cancelled_by_settlement",
                table: "expected_transactions",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "debt_counterparty",
                table: "expected_transactions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "debt_id",
                table: "expected_transactions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "debt_installment_no",
                table: "expected_transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "debt_name",
                table: "expected_transactions",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "debt_schedule_version",
                table: "expected_transactions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "interest_amount",
                table: "expected_transactions",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "original_interest_amount",
                table: "expected_transactions",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "original_principal_amount",
                table: "expected_transactions",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "principal_amount",
                table: "expected_transactions",
                type: "numeric(18,2)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_transactions_user_debt",
                table: "transactions",
                columns: new[] { "user_id", "debt_id" },
                filter: "debt_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_transactions_user_debt_creation_ref",
                table: "transactions",
                columns: new[] { "user_id", "debt_creation_ref" },
                unique: true,
                filter: "debt_creation_ref IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_transactions_user_debt_link",
                table: "transactions",
                columns: new[] { "user_id", "debt_link_id" },
                unique: true,
                filter: "debt_link_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_expected_user_debt_version_installment",
                table: "expected_transactions",
                columns: new[] { "user_id", "debt_id", "debt_schedule_version", "debt_installment_no" },
                unique: true,
                filter: "debt_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_transactions_user_debt",
                table: "transactions");

            migrationBuilder.DropIndex(
                name: "ux_transactions_user_debt_creation_ref",
                table: "transactions");

            migrationBuilder.DropIndex(
                name: "ux_transactions_user_debt_link",
                table: "transactions");

            migrationBuilder.DropIndex(
                name: "ux_expected_user_debt_version_installment",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "debt_creation_ref",
                table: "transactions");

            migrationBuilder.DropColumn(
                name: "debt_id",
                table: "transactions");

            migrationBuilder.DropColumn(
                name: "debt_link_id",
                table: "transactions");

            migrationBuilder.DropColumn(
                name: "debt_link_kind",
                table: "transactions");

            migrationBuilder.DropColumn(
                name: "debt_link_permanent",
                table: "transactions");

            migrationBuilder.DropColumn(
                name: "cancelled_by_settlement",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "debt_counterparty",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "debt_id",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "debt_installment_no",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "debt_name",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "debt_schedule_version",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "interest_amount",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "original_interest_amount",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "original_principal_amount",
                table: "expected_transactions");

            migrationBuilder.DropColumn(
                name: "principal_amount",
                table: "expected_transactions");
        }
    }
}
