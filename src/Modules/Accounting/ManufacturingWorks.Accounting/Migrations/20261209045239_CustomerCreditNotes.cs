using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class CustomerCreditNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "credited_amount",
                schema: "accounting",
                table: "customer_invoices",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "customer_credit_note_lines",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    credit_note_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    unit_price = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    gross_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_credit_note_lines", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "customer_credit_notes",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    corrects_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    credit_date = table.Column<DateOnly>(type: "date", nullable: false),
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
                    table.PrimaryKey("pk_customer_credit_notes", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_customer_credit_note_lines_tenant_id_credit_note_id_line_no",
                schema: "accounting",
                table: "customer_credit_note_lines",
                columns: new[] { "tenant_id", "credit_note_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_credit_note_lines_tenant_id_item_id",
                schema: "accounting",
                table: "customer_credit_note_lines",
                columns: new[] { "tenant_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_credit_notes_tenant_id_corrects_invoice_id",
                schema: "accounting",
                table: "customer_credit_notes",
                columns: new[] { "tenant_id", "corrects_invoice_id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_credit_notes_tenant_id_created_at_id",
                schema: "accounting",
                table: "customer_credit_notes",
                columns: new[] { "tenant_id", "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_credit_notes_tenant_id_legal_entity_id_customer_id~",
                schema: "accounting",
                table: "customer_credit_notes",
                columns: new[] { "tenant_id", "legal_entity_id", "customer_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_credit_notes_tenant_id_legal_entity_id_number",
                schema: "accounting",
                table: "customer_credit_notes",
                columns: new[] { "tenant_id", "legal_entity_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_credit_notes_tenant_id_legal_entity_id_status_cred~",
                schema: "accounting",
                table: "customer_credit_notes",
                columns: new[] { "tenant_id", "legal_entity_id", "status", "credit_date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "customer_credit_note_lines",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "customer_credit_notes",
                schema: "accounting");

            migrationBuilder.DropColumn(
                name: "credited_amount",
                schema: "accounting",
                table: "customer_invoices");
        }
    }
}
