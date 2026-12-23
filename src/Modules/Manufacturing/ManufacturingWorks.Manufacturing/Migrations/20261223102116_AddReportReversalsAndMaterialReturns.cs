using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Manufacturing.Migrations
{
    /// <inheritdoc />
    public partial class AddReportReversalsAndMaterialReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "storage_location_id",
                schema: "manufacturing",
                table: "production_report_outputs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "unit_cost",
                schema: "manufacturing",
                table: "production_report_outputs",
                type: "numeric(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "warehouse_id",
                schema: "manufacturing",
                table: "production_report_outputs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "movement_quantity",
                schema: "manufacturing",
                table: "production_report_consumptions",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "serial_id",
                schema: "manufacturing",
                table: "production_report_consumptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "storage_location_id",
                schema: "manufacturing",
                table: "production_report_consumptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "unit_cost",
                schema: "manufacturing",
                table: "production_report_consumptions",
                type: "numeric(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "warehouse_id",
                schema: "manufacturing",
                table: "production_report_consumptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "request_fingerprint",
                schema: "manufacturing",
                table: "idempotency_keys",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "material_returns",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    return_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    movement_reference = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_material_returns", x => x.id);
                    table.ForeignKey(
                        name: "fk_material_returns_production_orders_production_order_id",
                        column: x => x.production_order_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_report_reversals",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    original_report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    reversal_movement_reference = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false, defaultValue: 1)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_report_reversals", x => x.id);
                    table.ForeignKey(
                        name: "fk_production_report_reversals_production_orders_production_or~",
                        column: x => x.production_order_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_report_reversals_production_reports_original_rep~",
                        column: x => x.original_report_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "material_return_lines",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    material_return_id = table.Column<Guid>(type: "uuid", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    material_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    base_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    base_uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    serial_id = table.Column<Guid>(type: "uuid", nullable: true),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    storage_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_material_return_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_material_return_lines_material_returns_material_return_id",
                        column: x => x.material_return_id,
                        principalSchema: "manufacturing",
                        principalTable: "material_returns",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_production_report_outputs_tenant_id_production_order_id_rep~",
                schema: "manufacturing",
                table: "production_report_outputs",
                columns: new[] { "tenant_id", "production_order_id", "report_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_report_consumptions_tenant_id_production_order_i~",
                schema: "manufacturing",
                table: "production_report_consumptions",
                columns: new[] { "tenant_id", "production_order_id", "report_id" });

            migrationBuilder.CreateIndex(
                name: "ix_material_return_lines_material_return_id",
                schema: "manufacturing",
                table: "material_return_lines",
                column: "material_return_id");

            migrationBuilder.CreateIndex(
                name: "ix_material_return_lines_tenant_id_material_line_id",
                schema: "manufacturing",
                table: "material_return_lines",
                columns: new[] { "tenant_id", "material_line_id" });

            migrationBuilder.CreateIndex(
                name: "ix_material_return_lines_tenant_id_material_return_id",
                schema: "manufacturing",
                table: "material_return_lines",
                columns: new[] { "tenant_id", "material_return_id" });

            migrationBuilder.CreateIndex(
                name: "ix_material_returns_production_order_id",
                schema: "manufacturing",
                table: "material_returns",
                column: "production_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_material_returns_tenant_id_legal_entity_id_return_number",
                schema: "manufacturing",
                table: "material_returns",
                columns: new[] { "tenant_id", "legal_entity_id", "return_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_material_returns_tenant_id_production_order_id_created_at",
                schema: "manufacturing",
                table: "material_returns",
                columns: new[] { "tenant_id", "production_order_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_production_report_reversals_original_report_id",
                schema: "manufacturing",
                table: "production_report_reversals",
                column: "original_report_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_report_reversals_production_order_id",
                schema: "manufacturing",
                table: "production_report_reversals",
                column: "production_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_report_reversals_tenant_id_original_report_id",
                schema: "manufacturing",
                table: "production_report_reversals",
                columns: new[] { "tenant_id", "original_report_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_report_reversals_tenant_id_production_order_id_c~",
                schema: "manufacturing",
                table: "production_report_reversals",
                columns: new[] { "tenant_id", "production_order_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "material_return_lines",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "production_report_reversals",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "material_returns",
                schema: "manufacturing");

            migrationBuilder.DropIndex(
                name: "ix_production_report_outputs_tenant_id_production_order_id_rep~",
                schema: "manufacturing",
                table: "production_report_outputs");

            migrationBuilder.DropIndex(
                name: "ix_production_report_consumptions_tenant_id_production_order_i~",
                schema: "manufacturing",
                table: "production_report_consumptions");

            migrationBuilder.DropColumn(
                name: "storage_location_id",
                schema: "manufacturing",
                table: "production_report_outputs");

            migrationBuilder.DropColumn(
                name: "unit_cost",
                schema: "manufacturing",
                table: "production_report_outputs");

            migrationBuilder.DropColumn(
                name: "warehouse_id",
                schema: "manufacturing",
                table: "production_report_outputs");

            migrationBuilder.DropColumn(
                name: "movement_quantity",
                schema: "manufacturing",
                table: "production_report_consumptions");

            migrationBuilder.DropColumn(
                name: "serial_id",
                schema: "manufacturing",
                table: "production_report_consumptions");

            migrationBuilder.DropColumn(
                name: "storage_location_id",
                schema: "manufacturing",
                table: "production_report_consumptions");

            migrationBuilder.DropColumn(
                name: "unit_cost",
                schema: "manufacturing",
                table: "production_report_consumptions");

            migrationBuilder.DropColumn(
                name: "warehouse_id",
                schema: "manufacturing",
                table: "production_report_consumptions");

            migrationBuilder.DropColumn(
                name: "request_fingerprint",
                schema: "manufacturing",
                table: "idempotency_keys");
        }
    }
}
