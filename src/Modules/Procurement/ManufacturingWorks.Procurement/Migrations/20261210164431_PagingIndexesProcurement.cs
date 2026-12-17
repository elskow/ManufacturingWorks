using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Procurement.Migrations
{
    /// <inheritdoc />
    public partial class PagingIndexesProcurement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_rfqs_tenant_id_id",
                schema: "procurement",
                table: "rfqs",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_returns_tenant_id_id",
                schema: "procurement",
                table: "purchase_returns",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_requisitions_tenant_id_id",
                schema: "procurement",
                table: "purchase_requisitions",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_orders_tenant_id_id",
                schema: "procurement",
                table: "purchase_orders",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_goods_receipts_tenant_id_id",
                schema: "procurement",
                table: "goods_receipts",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_rfqs_tenant_id_id",
                schema: "procurement",
                table: "rfqs");

            migrationBuilder.DropIndex(
                name: "ix_purchase_returns_tenant_id_id",
                schema: "procurement",
                table: "purchase_returns");

            migrationBuilder.DropIndex(
                name: "ix_purchase_requisitions_tenant_id_id",
                schema: "procurement",
                table: "purchase_requisitions");

            migrationBuilder.DropIndex(
                name: "ix_purchase_orders_tenant_id_id",
                schema: "procurement",
                table: "purchase_orders");

            migrationBuilder.DropIndex(
                name: "ix_goods_receipts_tenant_id_id",
                schema: "procurement",
                table: "goods_receipts");
        }
    }
}
