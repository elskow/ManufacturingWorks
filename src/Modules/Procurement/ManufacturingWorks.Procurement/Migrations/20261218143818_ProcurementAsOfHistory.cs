using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Procurement.Migrations
{
    /// <inheritdoc />
    public partial class ProcurementAsOfHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "posted_at",
                schema: "procurement",
                table: "purchase_returns",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "cancelled_at",
                schema: "procurement",
                table: "purchase_order_lines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "waived_at",
                schema: "procurement",
                table: "purchase_order_lines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "purchase_order_invoice_lines",
                schema: "procurement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_order_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    effective_date = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_order_invoice_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_purchase_order_invoice_lines_purchase_order_lines_purchase_or~",
                        column: x => x.purchase_order_line_id,
                        principalSchema: "procurement",
                        principalTable: "purchase_order_lines",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_invoice_lines_purchase_order_line_id",
                schema: "procurement",
                table: "purchase_order_invoice_lines",
                column: "purchase_order_line_id");

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_invoice_lines_tenant_id_purchase_order_line_~",
                schema: "procurement",
                table: "purchase_order_invoice_lines",
                columns: new[] { "tenant_id", "purchase_order_line_id" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_order_invoice_lines_tenant_id_supplier_invoice_id",
                schema: "procurement",
                table: "purchase_order_invoice_lines",
                columns: new[] { "tenant_id", "supplier_invoice_id" });

            migrationBuilder.Sql(
                """
                UPDATE procurement.purchase_returns
                SET posted_at = created_at
                WHERE status = 'completed' AND posted_at IS NULL;
                """);

            migrationBuilder.Sql(
                """
                UPDATE procurement.purchase_order_lines pol
                SET cancelled_at = po.updated_at
                FROM procurement.purchase_orders po
                WHERE po.id = pol.purchase_order_id
                  AND pol.cancelled_quantity > 0
                  AND pol.cancelled_at IS NULL;
                """);

            migrationBuilder.Sql(
                """
                UPDATE procurement.purchase_order_lines pol
                SET waived_at = po.updated_at
                FROM procurement.purchase_orders po
                WHERE po.id = pol.purchase_order_id
                  AND pol.waived_quantity > 0
                  AND pol.waived_at IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "purchase_order_invoice_lines",
                schema: "procurement");

            migrationBuilder.DropColumn(
                name: "posted_at",
                schema: "procurement",
                table: "purchase_returns");

            migrationBuilder.DropColumn(
                name: "cancelled_at",
                schema: "procurement",
                table: "purchase_order_lines");

            migrationBuilder.DropColumn(
                name: "waived_at",
                schema: "procurement",
                table: "purchase_order_lines");
        }
    }
}
