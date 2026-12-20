using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class StorageLocationPriorities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "capacity_quantity",
                schema: "platform",
                table: "storage_locations",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "pick_priority",
                schema: "platform",
                table: "storage_locations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "putaway_priority",
                schema: "platform",
                table: "storage_locations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "zone",
                schema: "platform",
                table: "storage_locations",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "capacity_quantity",
                schema: "platform",
                table: "storage_locations");

            migrationBuilder.DropColumn(
                name: "pick_priority",
                schema: "platform",
                table: "storage_locations");

            migrationBuilder.DropColumn(
                name: "putaway_priority",
                schema: "platform",
                table: "storage_locations");

            migrationBuilder.DropColumn(
                name: "zone",
                schema: "platform",
                table: "storage_locations");
        }
    }
}
