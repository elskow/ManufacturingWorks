using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Manufacturing.Migrations
{
    /// <inheritdoc />
    public partial class ManufacturingPlanningAndExecution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "consumption_value",
                schema: "manufacturing",
                table: "production_reports",
                type: "numeric(19,4)",
                precision: 19,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "operation_sequence",
                schema: "manufacturing",
                table: "production_report_consumptions",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "routing_revision_id",
                schema: "manufacturing",
                table: "production_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reservation_id",
                schema: "manufacturing",
                table: "production_order_materials",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "purchase_suggestion_failure_code",
                schema: "manufacturing",
                table: "material_plans",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "purchase_suggestion_failure_message",
                schema: "manufacturing",
                table: "material_plans",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "purchase_suggestion_status",
                schema: "manufacturing",
                table: "material_plans",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "completed");

            migrationBuilder.AddColumn<string[]>(
                name: "demand_pegs",
                schema: "manufacturing",
                table: "material_plan_lines",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<Guid>(
                name: "planned_order_id",
                schema: "manufacturing",
                table: "material_plan_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "supply_pegs",
                schema: "manufacturing",
                table: "material_plan_lines",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.CreateTable(
                name: "planned_orders",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    material_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    need_date = table.Column<DateOnly>(type: "date", nullable: false),
                    pegged_demand_document = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    production_model = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    definition_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    planned_start = table.Column<DateOnly>(type: "date", nullable: true),
                    planned_finish = table.Column<DateOnly>(type: "date", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_planned_orders", x => x.id);
                    table.ForeignKey(
                        name: "fk_planned_orders_material_plans_material_plan_id",
                        column: x => x.material_plan_id,
                        principalSchema: "manufacturing",
                        principalTable: "material_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_production_order_materials_tenant_id_reservation_id",
                schema: "manufacturing",
                table: "production_order_materials",
                columns: new[] { "tenant_id", "reservation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_material_plan_lines_tenant_id_planned_order_id",
                schema: "manufacturing",
                table: "material_plan_lines",
                columns: new[] { "tenant_id", "planned_order_id" });

            migrationBuilder.CreateIndex(
                name: "ix_planned_orders_material_plan_id",
                schema: "manufacturing",
                table: "planned_orders",
                column: "material_plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_planned_orders_tenant_id_id",
                schema: "manufacturing",
                table: "planned_orders",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_planned_orders_tenant_id_material_plan_id",
                schema: "manufacturing",
                table: "planned_orders",
                columns: new[] { "tenant_id", "material_plan_id" });

            migrationBuilder.CreateIndex(
                name: "ix_planned_orders_tenant_id_material_plan_id_item_id",
                schema: "manufacturing",
                table: "planned_orders",
                columns: new[] { "tenant_id", "material_plan_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_planned_orders_tenant_id_production_order_id",
                schema: "manufacturing",
                table: "planned_orders",
                columns: new[] { "tenant_id", "production_order_id" });

            migrationBuilder.CreateIndex(
                name: "ix_planned_orders_tenant_id_status_need_date",
                schema: "manufacturing",
                table: "planned_orders",
                columns: new[] { "tenant_id", "status", "need_date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "planned_orders",
                schema: "manufacturing");

            migrationBuilder.DropIndex(
                name: "ix_production_order_materials_tenant_id_reservation_id",
                schema: "manufacturing",
                table: "production_order_materials");

            migrationBuilder.DropIndex(
                name: "ix_material_plan_lines_tenant_id_planned_order_id",
                schema: "manufacturing",
                table: "material_plan_lines");

            migrationBuilder.DropColumn(
                name: "consumption_value",
                schema: "manufacturing",
                table: "production_reports");

            migrationBuilder.DropColumn(
                name: "operation_sequence",
                schema: "manufacturing",
                table: "production_report_consumptions");

            migrationBuilder.DropColumn(
                name: "routing_revision_id",
                schema: "manufacturing",
                table: "production_orders");

            migrationBuilder.DropColumn(
                name: "reservation_id",
                schema: "manufacturing",
                table: "production_order_materials");

            migrationBuilder.DropColumn(
                name: "purchase_suggestion_failure_code",
                schema: "manufacturing",
                table: "material_plans");

            migrationBuilder.DropColumn(
                name: "purchase_suggestion_failure_message",
                schema: "manufacturing",
                table: "material_plans");

            migrationBuilder.DropColumn(
                name: "purchase_suggestion_status",
                schema: "manufacturing",
                table: "material_plans");

            migrationBuilder.DropColumn(
                name: "demand_pegs",
                schema: "manufacturing",
                table: "material_plan_lines");

            migrationBuilder.DropColumn(
                name: "planned_order_id",
                schema: "manufacturing",
                table: "material_plan_lines");

            migrationBuilder.DropColumn(
                name: "supply_pegs",
                schema: "manufacturing",
                table: "material_plan_lines");
        }
    }
}
