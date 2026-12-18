using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class QualityLifecycleAndRelease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "correction_reason_code",
                schema: "quality",
                table: "nonconformances",
                type: "character varying(48)",
                maxLength: 48,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "successor_nonconformance_id",
                schema: "quality",
                table: "nonconformances",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "released_quantity",
                schema: "quality",
                table: "inspections",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "quality_reason_codes",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    description = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_quality_reason_codes", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_quality_reason_codes_code",
                schema: "quality",
                table: "quality_reason_codes",
                columns: new[] { "tenant_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_quality_reason_codes_scope",
                schema: "quality",
                table: "quality_reason_codes",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.Sql(
                """
                UPDATE quality.inspections i
                SET released_quantity = COALESCE((
                    SELECT SUM(d.quantity)
                    FROM quality.dispositions d
                    WHERE d.tenant_id = i.tenant_id
                      AND d.inspection_id = i.id
                      AND d.nonconformance_id = '00000000-0000-0000-0000-000000000000'
                      AND d.decision = 'accept'
                      AND d.target_status = 'available'
                      AND d.reversed_at IS NULL
                ), 0);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "quality_reason_codes",
                schema: "quality");

            migrationBuilder.DropColumn(
                name: "correction_reason_code",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "successor_nonconformance_id",
                schema: "quality",
                table: "nonconformances");

            migrationBuilder.DropColumn(
                name: "released_quantity",
                schema: "quality",
                table: "inspections");
        }
    }
}
