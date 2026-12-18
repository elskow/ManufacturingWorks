using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Procurement.Migrations
{
    /// <inheritdoc />
    public partial class ProcurementReceiptMatchAndPricing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "match_overridden_at",
                schema: "procurement",
                table: "purchase_order_lines");

            migrationBuilder.DropColumn(
                name: "match_override_reason",
                schema: "procurement",
                table: "purchase_order_lines");

            migrationBuilder.DropColumn(
                name: "match_override_actor_user_id",
                schema: "procurement",
                table: "purchase_order_lines");

            migrationBuilder.AddColumn<Guid>(
                name: "price_reference_id",
                schema: "procurement",
                table: "purchase_order_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "approval_instance_number",
                schema: "procurement",
                table: "purchase_orders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AlterColumn<Guid>(
                name: "storage_location_id",
                schema: "procurement",
                table: "goods_receipts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "stock_posting_id",
                schema: "procurement",
                table: "goods_receipts",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "posted_at",
                schema: "procurement",
                table: "goods_receipts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                schema: "procurement",
                table: "goods_receipts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AlterColumn<Guid>(
                name: "storage_location_id",
                schema: "procurement",
                table: "goods_receipt_lines",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<decimal>(
                name: "rejected_quantity",
                schema: "procurement",
                table: "goods_receipt_lines",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.Sql(
                """
                UPDATE procurement.goods_receipts
                SET status = CASE WHEN stock_posting_id IS NOT NULL THEN 'posted' ELSE 'open' END
                WHERE status = '';
                """);

            migrationBuilder.CreateTable(
                name: "procurement_settings",
                schema: "procurement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_tolerance = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    quantity_tolerance = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_procurement_settings", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "supplier_invoice_matches",
                schema: "procurement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_invoice_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    goods_receipt_id = table.Column<Guid>(type: "uuid", nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    compared_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_invoice_matches", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "supplier_invoice_match_lines",
                schema: "procurement",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supplier_invoice_match_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    supplier_invoice_line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    purchase_order_line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ordered_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    received_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    invoiced_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    invoice_unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    order_unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    quantity_variance = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    price_variance = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    amount_variance = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    within_tolerance = table.Column<bool>(type: "boolean", nullable: false),
                    override_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    override_actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    overridden_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_supplier_invoice_match_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_supplier_invoice_match_lines_supplier_invoice_matches_suppl~",
                        column: x => x.supplier_invoice_match_id,
                        principalSchema: "procurement",
                        principalTable: "supplier_invoice_matches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_procurement_settings_tenant_id_legal_entity_id",
                schema: "procurement",
                table: "procurement_settings",
                columns: new[] { "tenant_id", "legal_entity_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoice_match_lines_supplier_invoice_match_id",
                schema: "procurement",
                table: "supplier_invoice_match_lines",
                column: "supplier_invoice_match_id");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoice_match_lines_tenant_id_item_id",
                schema: "procurement",
                table: "supplier_invoice_match_lines",
                columns: new[] { "tenant_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoice_match_lines_tenant_id_purchase_order_line_~",
                schema: "procurement",
                table: "supplier_invoice_match_lines",
                columns: new[] { "tenant_id", "purchase_order_line_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoice_match_lines_tenant_id_supplier_invoice_mat~",
                schema: "procurement",
                table: "supplier_invoice_match_lines",
                columns: new[] { "tenant_id", "supplier_invoice_match_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoice_matches_tenant_id_purchase_order_id",
                schema: "procurement",
                table: "supplier_invoice_matches",
                columns: new[] { "tenant_id", "purchase_order_id" });

            migrationBuilder.CreateIndex(
                name: "ix_supplier_invoice_matches_tenant_id_supplier_invoice_id",
                schema: "procurement",
                table: "supplier_invoice_matches",
                columns: new[] { "tenant_id", "supplier_invoice_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "procurement_settings",
                schema: "procurement");

            migrationBuilder.DropTable(
                name: "supplier_invoice_match_lines",
                schema: "procurement");

            migrationBuilder.DropTable(
                name: "supplier_invoice_matches",
                schema: "procurement");

            migrationBuilder.DropColumn(
                name: "approval_instance_number",
                schema: "procurement",
                table: "purchase_orders");

            migrationBuilder.DropColumn(
                name: "posted_at",
                schema: "procurement",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "status",
                schema: "procurement",
                table: "goods_receipts");

            migrationBuilder.DropColumn(
                name: "rejected_quantity",
                schema: "procurement",
                table: "goods_receipt_lines");

            migrationBuilder.DropColumn(
                name: "price_reference_id",
                schema: "procurement",
                table: "purchase_order_lines");

            migrationBuilder.AddColumn<Guid>(
                name: "match_override_actor_user_id",
                schema: "procurement",
                table: "purchase_order_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "match_overridden_at",
                schema: "procurement",
                table: "purchase_order_lines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "match_override_reason",
                schema: "procurement",
                table: "purchase_order_lines",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "storage_location_id",
                schema: "procurement",
                table: "goods_receipts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "stock_posting_id",
                schema: "procurement",
                table: "goods_receipts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "storage_location_id",
                schema: "procurement",
                table: "goods_receipt_lines",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
