using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class ReservationExpiryAndLedgerIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_stock_ledger_entries_tenant_id_legal_entity_id_posted_at_id",
                schema: "inventory",
                table: "stock_ledger_entries",
                columns: new[] { "tenant_id", "legal_entity_id", "posted_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_released_at_expires_at",
                schema: "inventory",
                table: "reservations",
                columns: new[] { "released_at", "expires_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_ledger_entries_tenant_id_legal_entity_id_posted_at_id",
                schema: "inventory",
                table: "stock_ledger_entries");

            migrationBuilder.DropIndex(
                name: "ix_reservations_released_at_expires_at",
                schema: "inventory",
                table: "reservations");
        }
    }
}
