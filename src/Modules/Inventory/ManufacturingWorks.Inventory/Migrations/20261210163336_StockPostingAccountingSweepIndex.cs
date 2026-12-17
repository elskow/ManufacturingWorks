using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Inventory.Migrations
{
    /// <inheritdoc />
    public partial class StockPostingAccountingSweepIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_stock_postings_accounting_pending",
                schema: "inventory",
                table: "stock_postings",
                column: "posted_at",
                filter: "accounting_status IN ('pending', 'failed') AND accounting_event_type <> ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_postings_accounting_pending",
                schema: "inventory",
                table: "stock_postings");
        }
    }
}
