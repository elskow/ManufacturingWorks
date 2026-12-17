using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class PagingIndexesInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_stock_transfers_tenant_id_id",
                schema: "inventory",
                table: "stock_transfers",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_balances_tenant_id_id",
                schema: "inventory",
                table: "stock_balances",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_adjustments_tenant_id_id",
                schema: "inventory",
                table: "stock_adjustments",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_tenant_id_id",
                schema: "inventory",
                table: "reservations",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_cycle_counts_tenant_id_id",
                schema: "inventory",
                table: "cycle_counts",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_transfers_tenant_id_id",
                schema: "inventory",
                table: "stock_transfers");

            migrationBuilder.DropIndex(
                name: "ix_stock_balances_tenant_id_id",
                schema: "inventory",
                table: "stock_balances");

            migrationBuilder.DropIndex(
                name: "ix_stock_adjustments_tenant_id_id",
                schema: "inventory",
                table: "stock_adjustments");

            migrationBuilder.DropIndex(
                name: "ix_reservations_tenant_id_id",
                schema: "inventory",
                table: "reservations");

            migrationBuilder.DropIndex(
                name: "ix_cycle_counts_tenant_id_id",
                schema: "inventory",
                table: "cycle_counts");
        }
    }
}
