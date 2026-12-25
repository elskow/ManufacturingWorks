using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class CompositePagingIndexesInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_stock_transfers_tenant_id_status_id",
                schema: "inventory",
                table: "stock_transfers",
                columns: new[] { "tenant_id", "status", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_postings_tenant_id_legal_entity_id_document_number",
                schema: "inventory",
                table: "stock_postings",
                columns: new[] { "tenant_id", "legal_entity_id", "document_number" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_balances_tenant_id_legal_entity_id_id",
                schema: "inventory",
                table: "stock_balances",
                columns: new[] { "tenant_id", "legal_entity_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_serial_numbers_tenant_id_id",
                schema: "inventory",
                table: "serial_numbers",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_lots_tenant_id_id",
                schema: "inventory",
                table: "lots",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_transfers_tenant_id_status_id",
                schema: "inventory",
                table: "stock_transfers");

            migrationBuilder.DropIndex(
                name: "ix_stock_postings_tenant_id_legal_entity_id_document_number",
                schema: "inventory",
                table: "stock_postings");

            migrationBuilder.DropIndex(
                name: "ix_stock_balances_tenant_id_legal_entity_id_id",
                schema: "inventory",
                table: "stock_balances");

            migrationBuilder.DropIndex(
                name: "ix_serial_numbers_tenant_id_id",
                schema: "inventory",
                table: "serial_numbers");

            migrationBuilder.DropIndex(
                name: "ix_lots_tenant_id_id",
                schema: "inventory",
                table: "lots");
        }
    }
}
