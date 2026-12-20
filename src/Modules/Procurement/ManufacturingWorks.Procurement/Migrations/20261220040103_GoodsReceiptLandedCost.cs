using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Procurement.Migrations
{
    /// <inheritdoc />
    public partial class GoodsReceiptLandedCost : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "landed_cost_amount",
                schema: "procurement",
                table: "goods_receipt_lines",
                type: "numeric",
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "landed_cost_amount",
                schema: "procurement",
                table: "goods_receipt_lines");
        }
    }
}
