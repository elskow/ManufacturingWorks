using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.MasterData.Migrations
{
    /// <inheritdoc />
    public partial class ItemPlanningSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "lot_multiple_quantity",
                schema: "masterdata",
                table: "item_company_settings",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "minimum_order_quantity",
                schema: "masterdata",
                table: "item_company_settings",
                type: "numeric",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "safety_stock_quantity",
                schema: "masterdata",
                table: "item_company_settings",
                type: "numeric",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "lot_multiple_quantity",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "minimum_order_quantity",
                schema: "masterdata",
                table: "item_company_settings");

            migrationBuilder.DropColumn(
                name: "safety_stock_quantity",
                schema: "masterdata",
                table: "item_company_settings");
        }
    }
}
