using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Manufacturing.Migrations
{
    /// <inheritdoc />
    public partial class ManufacturingHoldAndReworkScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "hold_reason",
                schema: "manufacturing",
                table: "production_orders",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int[]>(
                name: "rework_operation_sequences",
                schema: "manufacturing",
                table: "production_orders",
                type: "integer[]",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "hold_reason",
                schema: "manufacturing",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "rework_operation_sequences",
                schema: "manufacturing",
                table: "production_orders");
        }
    }
}
