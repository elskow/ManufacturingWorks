using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Accounting.Migrations
{
    /// <inheritdoc />
    public partial class TaxInvoices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tax_invoice_lines",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tax_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    customer_invoice_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    tax_rate = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    gross_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_invoice_lines", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tax_invoices",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_invoice_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                    transaction_code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    seller_legal_entity_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    seller_tax_registration_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    seller_is_vat_registered = table.Column<bool>(type: "boolean", nullable: false),
                    seller_tax_office_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    seller_registered_address = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    buyer_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    buyer_tax_registration_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    net_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    gross_amount = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    replaces_tax_invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    replaced_by_tax_invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                    replacement_reason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    cancellation_reason = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    replaced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    replaced_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    issued_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_invoices", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoice_lines_tenant_id_item_id",
                schema: "accounting",
                table: "tax_invoice_lines",
                columns: new[] { "tenant_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoice_lines_tenant_id_tax_invoice_id_line_no",
                schema: "accounting",
                table: "tax_invoice_lines",
                columns: new[] { "tenant_id", "tax_invoice_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoices_tenant_id_customer_invoice_id",
                schema: "accounting",
                table: "tax_invoices",
                columns: new[] { "tenant_id", "customer_invoice_id" },
                unique: true,
                filter: "status = 'issued'");

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoices_tenant_id_customer_invoice_id_status",
                schema: "accounting",
                table: "tax_invoices",
                columns: new[] { "tenant_id", "customer_invoice_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoices_tenant_id_id",
                schema: "accounting",
                table: "tax_invoices",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoices_tenant_id_issued_at_id",
                schema: "accounting",
                table: "tax_invoices",
                columns: new[] { "tenant_id", "issued_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoices_tenant_id_legal_entity_id_customer_id_status",
                schema: "accounting",
                table: "tax_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "customer_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoices_tenant_id_legal_entity_id_number",
                schema: "accounting",
                table: "tax_invoices",
                columns: new[] { "tenant_id", "legal_entity_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tax_invoices_tenant_id_replaces_tax_invoice_id",
                schema: "accounting",
                table: "tax_invoices",
                columns: new[] { "tenant_id", "replaces_tax_invoice_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tax_invoice_lines",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "tax_invoices",
                schema: "accounting");
        }
    }
}
