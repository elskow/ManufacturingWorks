using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Platform.Migrations
{
    /// <inheritdoc />
    public partial class DefaultLocationCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE platform.storage_locations AS location
                SET code = warehouse.code || '-DEFAULT'
                FROM platform.warehouses AS warehouse
                WHERE location.warehouse_id = warehouse.id
                  AND location.is_default
                  AND location.code = 'DEFAULT'
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE platform.storage_locations AS location
                SET code = 'DEFAULT'
                FROM platform.warehouses AS warehouse
                WHERE location.warehouse_id = warehouse.id
                  AND location.is_default
                  AND location.code = warehouse.code || '-DEFAULT'
                """);
        }
    }
}
