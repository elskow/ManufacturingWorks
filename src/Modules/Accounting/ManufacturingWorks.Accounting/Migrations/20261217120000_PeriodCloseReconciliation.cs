using System;
using ManufacturingWorks.Accounting;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    [DbContext(typeof(AccountingDbContext))]
    [Migration("20261217120000_PeriodCloseReconciliation")]
    public partial class PeriodCloseReconciliation : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reconciliation_discrepancies",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fiscal_period_id = table.Column<Guid>(type: "uuid", nullable: false),
                    control_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    control_account_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    control_balance = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    subledger_balance = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    difference = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reconciliation_discrepancies", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_reconciliation_discrepancies_tenant_id_fiscal_period_id",
                schema: "accounting",
                table: "reconciliation_discrepancies",
                columns: new[] { "tenant_id", "fiscal_period_id" });

            migrationBuilder.CreateIndex(
                name: "ix_reconciliation_discrepancies_tenant_id_legal_entity_id_cont~",
                schema: "accounting",
                table: "reconciliation_discrepancies",
                columns: new[] { "tenant_id", "legal_entity_id", "control_kind", "recorded_at" });

            migrationBuilder.Sql(
                "UPDATE accounting.journal_entries SET status = 'posted' WHERE status IN ('reversed', 'reversal');");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reconciliation_discrepancies",
                schema: "accounting");
        }
    }
}
