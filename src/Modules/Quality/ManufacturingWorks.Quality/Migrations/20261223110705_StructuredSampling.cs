using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class StructuredSampling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_nonconformances_inspection_characteristic",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropIndex(
                name: "ix_inspection_results_inspection_characteristic",
                schema: "quality",
                table: "inspection_results");

            migrationBuilder.AddColumn<int>(
                name: "sample_number",
                schema: "quality",
                table: "nonconformances",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "sample_count",
                schema: "quality",
                table: "inspections",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "sample_number",
                schema: "quality",
                table: "inspection_results",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "sample_size",
                schema: "quality",
                table: "inspection_plan_revisions",
                type: "integer",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE quality.inspections SET sample_count = 1;
                UPDATE quality.inspection_results SET sample_number = 1;
                UPDATE quality.nonconformances SET sample_number = 1;
                """);

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_inspection_characteristic_sample",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "inspection_id", "characteristic_id", "sample_number" },
                unique: true,
                filter: "characteristic_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_inspection_results_inspection_characteristic_sample",
                schema: "quality",
                table: "inspection_results",
                columns: new[] { "tenant_id", "inspection_id", "characteristic_id", "sample_number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_nonconformances_inspection_characteristic_sample",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropIndex(
                name: "ix_inspection_results_inspection_characteristic_sample",
                schema: "quality",
                table: "inspection_results");

            migrationBuilder.DropColumn(
                name: "sample_number",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "sample_count",
                schema: "quality",
                table: "inspections");

            migrationBuilder.DropColumn(
                name: "sample_number",
                schema: "quality",
                table: "inspection_results");

            migrationBuilder.DropColumn(
                name: "sample_size",
                schema: "quality",
                table: "inspection_plan_revisions");

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_inspection_characteristic",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "inspection_id", "characteristic_id" },
                unique: true,
                filter: "characteristic_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_inspection_results_inspection_characteristic",
                schema: "quality",
                table: "inspection_results",
                columns: new[] { "tenant_id", "inspection_id", "characteristic_id" },
                unique: true);
        }
    }
}
