using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Sales.Migrations
{
    /// <inheritdoc />
    public partial class AddPriceBreakSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "price_break_minimum_quantity",
                schema: "sales",
                table: "sales_order_lines",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_list_code",
                schema: "sales",
                table: "sales_order_lines",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "price_break_minimum_quantity",
                schema: "sales",
                table: "quotation_revision_lines",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_list_code",
                schema: "sales",
                table: "quotation_revision_lines",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "price_break_minimum_quantity",
                schema: "sales",
                table: "sales_order_lines");

            migrationBuilder.DropColumn(
                name: "price_list_code",
                schema: "sales",
                table: "sales_order_lines");

            migrationBuilder.DropColumn(
                name: "price_break_minimum_quantity",
                schema: "sales",
                table: "quotation_revision_lines");

            migrationBuilder.DropColumn(
                name: "price_list_code",
                schema: "sales",
                table: "quotation_revision_lines");
        }
    }
}
