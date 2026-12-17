using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class PagingIndexesQuality : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_tenant_id_id",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspections_tenant_id_id",
                schema: "quality",
                table: "inspections",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_plans_tenant_id_id",
                schema: "quality",
                table: "inspection_plans",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_corrective_actions_tenant_id_id",
                schema: "quality",
                table: "corrective_actions",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_nonconformances_tenant_id_id",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropIndex(
                name: "ix_inspections_tenant_id_id",
                schema: "quality",
                table: "inspections");

            migrationBuilder.DropIndex(
                name: "ix_inspection_plans_tenant_id_id",
                schema: "quality",
                table: "inspection_plans");

            migrationBuilder.DropIndex(
                name: "ix_corrective_actions_tenant_id_id",
                schema: "quality",
                table: "corrective_actions");
        }
    }
}
