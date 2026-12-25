using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class CompositePagingIndexesAccounting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_tax_invoices_tenant_id_legal_entity_id_issued_at_id",
                schema: "accounting",
                table: "tax_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "issued_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_payments_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "supplier_payments",
                columns: new[] { "tenant_id", "legal_entity_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoices_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "supplier_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_journal_entries_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "journal_entries",
                columns: new[] { "tenant_id", "legal_entity_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_receipts_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "customer_receipts",
                columns: new[] { "tenant_id", "legal_entity_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_invoices_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "customer_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_credit_notes_tenant_id_legal_entity_id_created_at_~",
                schema: "accounting",
                table: "customer_credit_notes",
                columns: new[] { "tenant_id", "legal_entity_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_statements_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "bank_statements",
                columns: new[] { "tenant_id", "legal_entity_id", "created_at", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_tax_invoices_tenant_id_legal_entity_id_issued_at_id",
                schema: "accounting",
                table: "tax_invoices");

            migrationBuilder.DropIndex(
                name: "ix_supplier_payments_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "supplier_payments");

            migrationBuilder.DropIndex(
                name: "ix_supplier_invoices_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "supplier_invoices");

            migrationBuilder.DropIndex(
                name: "ix_journal_entries_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "journal_entries");

            migrationBuilder.DropIndex(
                name: "ix_customer_receipts_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "customer_receipts");

            migrationBuilder.DropIndex(
                name: "ix_customer_invoices_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "customer_invoices");

            migrationBuilder.DropIndex(
                name: "ix_customer_credit_notes_tenant_id_legal_entity_id_created_at_~",
                schema: "accounting",
                table: "customer_credit_notes");

            migrationBuilder.DropIndex(
                name: "ix_bank_statements_tenant_id_legal_entity_id_created_at_id",
                schema: "accounting",
                table: "bank_statements");
        }
    }
}
