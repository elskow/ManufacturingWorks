using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Manufacturing.Migrations
{
    /// <inheritdoc />
    public partial class PagingIndexesManufacturing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_work_centers_tenant_id_id",
                schema: "manufacturing",
                table: "work_centers",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_id",
                schema: "manufacturing",
                table: "production_orders",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_definitions_tenant_id_id",
                schema: "manufacturing",
                table: "production_definitions",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_work_centers_tenant_id_id",
                schema: "manufacturing",
                table: "work_centers");

            migrationBuilder.DropIndex(
                name: "ix_production_orders_tenant_id_id",
                schema: "manufacturing",
                table: "production_orders");

            migrationBuilder.DropIndex(
                name: "ix_production_definitions_tenant_id_id",
                schema: "manufacturing",
                table: "production_definitions");
        }
    }
}
