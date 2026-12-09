using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Manufacturing.Migrations
{
    /// <inheritdoc />
    public partial class InitialManufacturing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "manufacturing");

            migrationBuilder.CreateTable(
                name: "idempotency_keys",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    resource_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_idempotency_keys", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "material_plans",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    horizon_start = table.Column<DateOnly>(type: "date", nullable: false),
                    horizon_end = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    planned_order_count = table.Column<int>(type: "integer", nullable: false),
                    purchase_suggestion_count = table.Column<int>(type: "integer", nullable: false),
                    warning_codes = table.Column<string[]>(type: "text[]", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_material_plans", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "outbox_messages",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    dispatched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_messages", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "production_definitions",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: true),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    production_model = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    active_revision_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_definitions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "production_orders",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    order_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    output_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    planned_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    production_model = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    definition_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    definition_snapshot = table.Column<string>(type: "jsonb", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    planned_start = table.Column<DateOnly>(type: "date", nullable: false),
                    planned_finish = table.Column<DateOnly>(type: "date", nullable: false),
                    output_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    scrap_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    loss_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    yield = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    parent_production_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    parent_lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    output_lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancellation_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    material_plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                    material_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    labor_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    machine_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    overhead_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    wip_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: false),
                    variance_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    posting_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_orders", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "work_centers",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_centers", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "material_plan_lines",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bucket_start = table.Column<DateOnly>(type: "date", nullable: false),
                    bucket_end = table.Column<DateOnly>(type: "date", nullable: false),
                    demand_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    supply_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    net_requirement = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    need_date = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_material_plan_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_material_plan_lines_material_plans_plan_id",
                        column: x => x.plan_id,
                        principalSchema: "manufacturing",
                        principalTable: "material_plans",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_definition_revisions",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    locked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_definition_revisions", x => x.id);
                    table.ForeignKey(
                        name: "fk_production_definition_revisions_production_definitions_defi~",
                        column: x => x.definition_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_definitions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_order_materials",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    bom_line_id = table.Column<Guid>(type: "uuid", nullable: true),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    required_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    issued_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    consumed_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    over_consumed_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scrap_factor = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    issue_policy = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_order_materials", x => x.id);
                    table.ForeignKey(
                        name: "fk_production_order_materials_production_orders_production_ord~",
                        column: x => x.production_order_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_order_operations",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    work_center_id = table.Column<Guid>(type: "uuid", nullable: false),
                    setup_minutes = table.Column<int>(type: "integer", nullable: false),
                    run_time_minutes_per_unit = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    planned_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    started_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    completed_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    rejected_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_order_operations", x => x.id);
                    table.ForeignKey(
                        name: "fk_production_order_operations_production_orders_production_or~",
                        column: x => x.production_order_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_reports",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    report_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    report_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    operation_sequence = table.Column<int>(type: "integer", nullable: true),
                    work_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    started_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    completed_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    rejected_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    labor_minutes = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    machine_minutes = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    labor_rate_per_hour = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: true),
                    machine_rate_per_hour = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: true),
                    overhead_percentage = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    movement_value = table.Column<decimal>(type: "numeric(19,4)", precision: 19, scale: 4, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    reported_by = table.Column<Guid>(type: "uuid", nullable: false),
                    reported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_reports", x => x.id);
                    table.ForeignKey(
                        name: "fk_production_reports_production_orders_production_order_id",
                        column: x => x.production_order_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "work_center_rates",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_center_id = table.Column<Guid>(type: "uuid", nullable: false),
                    labor_rate_per_hour = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    machine_rate_per_hour = table.Column<decimal>(type: "numeric(18,8)", precision: 18, scale: 8, nullable: false),
                    overhead_percentage = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_center_rates", x => x.id);
                    table.ForeignKey(
                        name: "fk_work_center_rates_work_centers_work_center_id",
                        column: x => x.work_center_id,
                        principalSchema: "manufacturing",
                        principalTable: "work_centers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "bom_lines",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    line_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity_per_parent = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scrap_factor = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    issue_policy = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    planned_yield_percentage = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    output_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bom_lines", x => x.id);
                    table.ForeignKey(
                        name: "fk_bom_lines_production_definition_revisions_revision_id",
                        column: x => x.revision_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_definition_revisions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "routing_operations",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    work_center_id = table.Column<Guid>(type: "uuid", nullable: false),
                    setup_minutes = table.Column<int>(type: "integer", nullable: false),
                    run_time_minutes_per_unit = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    instructions = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_routing_operations", x => x.id);
                    table.ForeignKey(
                        name: "fk_routing_operations_production_definition_revisions_revision~",
                        column: x => x.revision_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_definition_revisions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_report_consumptions",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    material_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    planned_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    over_consumption_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    override_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    movement_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_report_consumptions", x => x.id);
                    table.ForeignKey(
                        name: "fk_production_report_consumptions_production_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_report_outputs",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    serial_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    planned_output_percentage = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    yield_percentage = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    quality_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    movement_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_report_outputs", x => x.id);
                    table.ForeignKey(
                        name: "fk_production_report_outputs_production_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "scrap_records",
                schema: "manufacturing",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    report_id = table.Column<Guid>(type: "uuid", nullable: false),
                    production_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_sequence = table.Column<int>(type: "integer", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason_code = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scrap_records", x => x.id);
                    table.ForeignKey(
                        name: "fk_scrap_records_production_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "manufacturing",
                        principalTable: "production_reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bom_lines_revision_id",
                schema: "manufacturing",
                table: "bom_lines",
                column: "revision_id");

            migrationBuilder.CreateIndex(
                name: "ix_bom_lines_tenant_id_item_id",
                schema: "manufacturing",
                table: "bom_lines",
                columns: new[] { "tenant_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bom_lines_tenant_id_revision_id_line_number",
                schema: "manufacturing",
                table: "bom_lines",
                columns: new[] { "tenant_id", "revision_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_idempotency_keys_tenant_id_operation_key",
                schema: "manufacturing",
                table: "idempotency_keys",
                columns: new[] { "tenant_id", "operation", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_material_plan_lines_plan_id",
                schema: "manufacturing",
                table: "material_plan_lines",
                column: "plan_id");

            migrationBuilder.CreateIndex(
                name: "ix_material_plan_lines_tenant_id_item_id_need_date",
                schema: "manufacturing",
                table: "material_plan_lines",
                columns: new[] { "tenant_id", "item_id", "need_date" });

            migrationBuilder.CreateIndex(
                name: "ix_material_plan_lines_tenant_id_plan_id_item_id_bucket_start",
                schema: "manufacturing",
                table: "material_plan_lines",
                columns: new[] { "tenant_id", "plan_id", "item_id", "bucket_start" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_material_plans_tenant_id_legal_entity_id_run_key",
                schema: "manufacturing",
                table: "material_plans",
                columns: new[] { "tenant_id", "legal_entity_id", "run_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_material_plans_tenant_id_legal_entity_id_started_at",
                schema: "manufacturing",
                table: "material_plans",
                columns: new[] { "tenant_id", "legal_entity_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_tenant_id_dispatched_at_occurred_at",
                schema: "manufacturing",
                table: "outbox_messages",
                columns: new[] { "tenant_id", "dispatched_at", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_production_definition_revisions_definition_id",
                schema: "manufacturing",
                table: "production_definition_revisions",
                column: "definition_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_definition_revisions_tenant_id_definition_id",
                schema: "manufacturing",
                table: "production_definition_revisions",
                columns: new[] { "tenant_id", "definition_id" },
                unique: true,
                filter: "status = 'active'");

            migrationBuilder.CreateIndex(
                name: "ix_production_definition_revisions_tenant_id_definition_id_rev~",
                schema: "manufacturing",
                table: "production_definition_revisions",
                columns: new[] { "tenant_id", "definition_id", "revision_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_definitions_tenant_id_code",
                schema: "manufacturing",
                table: "production_definitions",
                columns: new[] { "tenant_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_definitions_tenant_id_item_id",
                schema: "manufacturing",
                table: "production_definitions",
                columns: new[] { "tenant_id", "item_id" },
                unique: true,
                filter: "legal_entity_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_production_definitions_tenant_id_legal_entity_id_item_id",
                schema: "manufacturing",
                table: "production_definitions",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id" },
                unique: true,
                filter: "legal_entity_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_production_order_materials_production_order_id",
                schema: "manufacturing",
                table: "production_order_materials",
                column: "production_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_order_materials_tenant_id_item_id",
                schema: "manufacturing",
                table: "production_order_materials",
                columns: new[] { "tenant_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_order_materials_tenant_id_production_order_id_li~",
                schema: "manufacturing",
                table: "production_order_materials",
                columns: new[] { "tenant_id", "production_order_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_order_operations_production_order_id",
                schema: "manufacturing",
                table: "production_order_operations",
                column: "production_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_order_operations_tenant_id_production_order_id_s~",
                schema: "manufacturing",
                table: "production_order_operations",
                columns: new[] { "tenant_id", "production_order_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_order_operations_tenant_id_work_center_id",
                schema: "manufacturing",
                table: "production_order_operations",
                columns: new[] { "tenant_id", "work_center_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_legal_entity_id_order_number",
                schema: "manufacturing",
                table: "production_orders",
                columns: new[] { "tenant_id", "legal_entity_id", "order_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_legal_entity_id_status_created_~",
                schema: "manufacturing",
                table: "production_orders",
                columns: new[] { "tenant_id", "legal_entity_id", "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_material_plan_id",
                schema: "manufacturing",
                table: "production_orders",
                columns: new[] { "tenant_id", "material_plan_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_output_item_id_status",
                schema: "manufacturing",
                table: "production_orders",
                columns: new[] { "tenant_id", "output_item_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_production_report_consumptions_report_id",
                schema: "manufacturing",
                table: "production_report_consumptions",
                column: "report_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_report_consumptions_tenant_id_production_order_id",
                schema: "manufacturing",
                table: "production_report_consumptions",
                columns: new[] { "tenant_id", "production_order_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_report_consumptions_tenant_id_report_id_material~",
                schema: "manufacturing",
                table: "production_report_consumptions",
                columns: new[] { "tenant_id", "report_id", "material_line_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_report_outputs_report_id",
                schema: "manufacturing",
                table: "production_report_outputs",
                column: "report_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_report_outputs_tenant_id_production_order_id",
                schema: "manufacturing",
                table: "production_report_outputs",
                columns: new[] { "tenant_id", "production_order_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_report_outputs_tenant_id_report_id_line_number",
                schema: "manufacturing",
                table: "production_report_outputs",
                columns: new[] { "tenant_id", "report_id", "line_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_reports_production_order_id",
                schema: "manufacturing",
                table: "production_reports",
                column: "production_order_id");

            migrationBuilder.CreateIndex(
                name: "ix_production_reports_tenant_id_production_order_id_reported_at",
                schema: "manufacturing",
                table: "production_reports",
                columns: new[] { "tenant_id", "production_order_id", "reported_at" });

            migrationBuilder.CreateIndex(
                name: "ix_production_reports_tenant_id_report_type_reported_at",
                schema: "manufacturing",
                table: "production_reports",
                columns: new[] { "tenant_id", "report_type", "reported_at" });

            migrationBuilder.CreateIndex(
                name: "ix_routing_operations_revision_id",
                schema: "manufacturing",
                table: "routing_operations",
                column: "revision_id");

            migrationBuilder.CreateIndex(
                name: "ix_routing_operations_tenant_id_revision_id_sequence",
                schema: "manufacturing",
                table: "routing_operations",
                columns: new[] { "tenant_id", "revision_id", "sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_scrap_records_report_id",
                schema: "manufacturing",
                table: "scrap_records",
                column: "report_id");

            migrationBuilder.CreateIndex(
                name: "ix_scrap_records_tenant_id_production_order_id_created_at",
                schema: "manufacturing",
                table: "scrap_records",
                columns: new[] { "tenant_id", "production_order_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_work_center_rates_tenant_id_work_center_id_effective_from",
                schema: "manufacturing",
                table: "work_center_rates",
                columns: new[] { "tenant_id", "work_center_id", "effective_from" });

            migrationBuilder.CreateIndex(
                name: "ix_work_center_rates_work_center_id",
                schema: "manufacturing",
                table: "work_center_rates",
                column: "work_center_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_centers_tenant_id_facility_id",
                schema: "manufacturing",
                table: "work_centers",
                columns: new[] { "tenant_id", "facility_id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_centers_tenant_id_legal_entity_id_code",
                schema: "manufacturing",
                table: "work_centers",
                columns: new[] { "tenant_id", "legal_entity_id", "code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bom_lines",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "idempotency_keys",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "material_plan_lines",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "outbox_messages",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "production_order_materials",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "production_order_operations",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "production_report_consumptions",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "production_report_outputs",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "routing_operations",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "scrap_records",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "work_center_rates",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "material_plans",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "production_definition_revisions",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "production_reports",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "work_centers",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "production_definitions",
                schema: "manufacturing");

            migrationBuilder.DropTable(
                name: "production_orders",
                schema: "manufacturing");
        }
    }
}
