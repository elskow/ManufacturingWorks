using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class InspectionAmendmentAndReinspection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_inspections_source_event",
                schema: "quality",
                table: "inspections");

            migrationBuilder.AddColumn<Guid>(
                name: "reinspection_of_inspection_id",
                schema: "quality",
                table: "inspections",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rework_production_order_id",
                schema: "quality",
                table: "dispositions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rework_production_order_number",
                schema: "quality",
                table: "dispositions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "inspection_result_amendments",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inspection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inspection_result_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    previous_measured_value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    previous_observation = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    previous_passed = table.Column<bool>(type: "boolean", nullable: false),
                    new_measured_value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    new_observation = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    new_passed = table.Column<bool>(type: "boolean", nullable: false),
                    amended_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inspection_result_amendments", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_inspections_reinspection_of",
                schema: "quality",
                table: "inspections",
                columns: new[] { "tenant_id", "reinspection_of_inspection_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspections_source_event",
                schema: "quality",
                table: "inspections",
                columns: new[] { "tenant_id", "source_type", "source_event_id" },
                unique: true,
                filter: "reinspection_of_inspection_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_inspection_result_amendments_inspection",
                schema: "quality",
                table: "inspection_result_amendments",
                columns: new[] { "tenant_id", "inspection_id", "amended_at" });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_result_amendments_result",
                schema: "quality",
                table: "inspection_result_amendments",
                columns: new[] { "tenant_id", "inspection_result_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_result_amendments_tenant_id_id",
                schema: "quality",
                table: "inspection_result_amendments",
                columns: new[] { "tenant_id", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inspection_result_amendments",
                schema: "quality");

            migrationBuilder.DropIndex(
                name: "ix_inspections_reinspection_of",
                schema: "quality",
                table: "inspections");

            migrationBuilder.DropIndex(
                name: "ix_inspections_source_event",
                schema: "quality",
                table: "inspections");

            migrationBuilder.DropColumn(
                name: "reinspection_of_inspection_id",
                schema: "quality",
                table: "inspections");

            migrationBuilder.DropColumn(
                name: "rework_production_order_id",
                schema: "quality",
                table: "dispositions");

            migrationBuilder.DropColumn(
                name: "rework_production_order_number",
                schema: "quality",
                table: "dispositions");

            migrationBuilder.CreateIndex(
                name: "ix_inspections_source_event",
                schema: "quality",
                table: "inspections",
                columns: new[] { "tenant_id", "source_type", "source_event_id" },
                unique: true);
        }
    }
}
