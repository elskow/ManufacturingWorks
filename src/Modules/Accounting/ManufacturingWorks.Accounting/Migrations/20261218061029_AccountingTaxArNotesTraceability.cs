using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class AccountingTaxArNotesTraceability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_inclusive",
                schema: "accounting",
                table: "tax_codes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "match_reference_id",
                schema: "accounting",
                table: "journal_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "source_delivery_id",
                schema: "accounting",
                table: "journal_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_registration",
                schema: "accounting",
                table: "customer_invoices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "supplier_note_lines",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_note_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    unit_price = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    tax_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    account_role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    gross_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_note_lines", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "supplier_notes",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    corrects_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    note_date = table.Column<DateOnly>(type: "date", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    reason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    gross_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_notes", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tax_transactions",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    recoverable = table.Column<bool>(type: "boolean", nullable: false),
                    direction = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    taxable_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    source_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_line_no = table.Column<int>(type: "integer", nullable: false),
                    source_document_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source_document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    entry_date = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_transactions", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_journal_entries_tenant_id_legal_entity_id_source_delivery_id",
                schema: "accounting",
                table: "journal_entries",
                columns: new[] { "tenant_id", "legal_entity_id", "source_delivery_id" },
                filter: "source_delivery_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_note_lines_tenant_id_item_id",
                schema: "accounting",
                table: "supplier_note_lines",
                columns: new[] { "tenant_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_note_lines_tenant_id_supplier_note_id_line_no",
                schema: "accounting",
                table: "supplier_note_lines",
                columns: new[] { "tenant_id", "supplier_note_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_notes_tenant_id_corrects_invoice_id",
                schema: "accounting",
                table: "supplier_notes",
                columns: new[] { "tenant_id", "corrects_invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_notes_tenant_id_created_at_id",
                schema: "accounting",
                table: "supplier_notes",
                columns: new[] { "tenant_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_notes_tenant_id_id",
                schema: "accounting",
                table: "supplier_notes",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_notes_tenant_id_legal_entity_id_number",
                schema: "accounting",
                table: "supplier_notes",
                columns: new[] { "tenant_id", "legal_entity_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_notes_tenant_id_legal_entity_id_status_note_date",
                schema: "accounting",
                table: "supplier_notes",
                columns: new[] { "tenant_id", "legal_entity_id", "status", "note_date" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_notes_tenant_id_supplier_id_status",
                schema: "accounting",
                table: "supplier_notes",
                columns: new[] { "tenant_id", "supplier_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_transactions_tenant_id_id",
                schema: "accounting",
                table: "tax_transactions",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_transactions_tenant_id_journal_entry_id_tax_code_source~",
                schema: "accounting",
                table: "tax_transactions",
                columns: new[] { "tenant_id", "journal_entry_id", "tax_code", "source_line_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tax_transactions_tenant_id_legal_entity_id_entry_date",
                schema: "accounting",
                table: "tax_transactions",
                columns: new[] { "tenant_id", "legal_entity_id", "entry_date" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_transactions_tenant_id_source_document_type_source_docu~",
                schema: "accounting",
                table: "tax_transactions",
                columns: new[] { "tenant_id", "source_document_type", "source_document_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "supplier_note_lines",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "supplier_notes",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "tax_transactions",
                schema: "accounting");

            migrationBuilder.DropIndex(
                name: "ix_journal_entries_tenant_id_legal_entity_id_source_delivery_id",
                schema: "accounting",
                table: "journal_entries");

            migrationBuilder.DropColumn(
                name: "is_inclusive",
                schema: "accounting",
                table: "tax_codes");

            migrationBuilder.DropColumn(
                name: "match_reference_id",
                schema: "accounting",
                table: "journal_entries");

            migrationBuilder.DropColumn(
                name: "source_delivery_id",
                schema: "accounting",
                table: "journal_entries");

            migrationBuilder.DropColumn(
                name: "tax_registration",
                schema: "accounting",
                table: "customer_invoices");
        }
    }
}
