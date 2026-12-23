using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class MeasurementEquipment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "equipment_id",
                schema: "quality",
                table: "inspection_results",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "calibration_records",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    equipment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    performed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    performed_by = table.Column<Guid>(type: "uuid", nullable: false),
                    result = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    certificate_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    notes = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    next_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_calibration_records", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "measurement_equipment",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    serial_number = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    location = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    calibration_interval_days = table.Column<int>(type: "integer", nullable: false),
                    last_calibrated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    next_calibration_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_measurement_equipment", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_results_equipment",
                schema: "quality",
                table: "inspection_results",
                columns: new[] { "tenant_id", "equipment_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_results_tenant_id_id",
                schema: "quality",
                table: "inspection_results",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_calibration_records_equipment",
                schema: "quality",
                table: "calibration_records",
                columns: new[] { "tenant_id", "equipment_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_calibration_records_identity",
                schema: "quality",
                table: "calibration_records",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_measurement_equipment_due",
                schema: "quality",
                table: "measurement_equipment",
                columns: new[] { "tenant_id", "legal_entity_id", "next_calibration_due_at" });

            migrationBuilder.CreateIndex(
                name: "ix_measurement_equipment_identity",
                schema: "quality",
                table: "measurement_equipment",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_measurement_equipment_legal_entity_code",
                schema: "quality",
                table: "measurement_equipment",
                columns: new[] { "tenant_id", "legal_entity_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_measurement_equipment_scope",
                schema: "quality",
                table: "measurement_equipment",
                columns: new[] { "tenant_id", "legal_entity_id", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "calibration_records",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "measurement_equipment",
                schema: "quality");

            migrationBuilder.DropIndex(
                name: "ix_inspection_results_equipment",
                schema: "quality",
                table: "inspection_results");

            migrationBuilder.DropIndex(
                name: "ix_inspection_results_tenant_id_id",
                schema: "quality",
                table: "inspection_results");

            migrationBuilder.DropColumn(
                name: "equipment_id",
                schema: "quality",
                table: "inspection_results");
        }
    }
}
