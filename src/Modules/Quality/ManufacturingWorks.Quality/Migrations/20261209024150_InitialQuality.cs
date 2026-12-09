using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ManufacturingWorks.Quality.Migrations
{
    /// <inheritdoc />
    public partial class InitialQuality : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "quality");

            migrationBuilder.CreateTable(
                name: "corrective_action_nonconformances",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    corrective_action_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nonconformance_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_corrective_action_nonconformances", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "corrective_actions",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    root_cause = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    action_taken = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    verification_note = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_corrective_actions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "dispositions",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nonconformance_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inspection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decision = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    target_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_dispositions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "inspection_characteristics",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line_number = table.Column<int>(type: "integer", nullable: false),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    lower_limit = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    upper_limit = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    precision = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inspection_characteristics", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "inspection_plan_revisions",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inspection_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_number = table.Column<int>(type: "integer", nullable: false),
                    sampling_rule = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    activated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inspection_plan_revisions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "inspection_plans",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    plan_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    source_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    current_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inspection_plans", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "inspection_results",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inspection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    characteristic_id = table.Column<Guid>(type: "uuid", nullable: false),
                    characteristic_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    measured_value = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    observation = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    passed = table.Column<bool>(type: "boolean", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_by_user_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inspection_results", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "inspections",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inspection_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    inspection_plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                    plan_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    source_event_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    source_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    inspector_id = table.Column<Guid>(type: "uuid", nullable: true),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inspections", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "nonconformances",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    inspection_id = table.Column<Guid>(type: "uuid", nullable: true),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    characteristic_id = table.Column<Guid>(type: "uuid", nullable: true),
                    nonconformance_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    quantity_affected = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    remaining_quantity = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                    uom = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason_code = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    detected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_nonconformances", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "outbox_messages",
                schema: "quality",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    dispatched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outbox_messages", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_corrective_action_nonconformances_link",
                schema: "quality",
                table: "corrective_action_nonconformances",
                columns: new[] { "tenant_id", "corrective_action_id", "nonconformance_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_corrective_action_nonconformances_nonconformance",
                schema: "quality",
                table: "corrective_action_nonconformances",
                columns: new[] { "tenant_id", "nonconformance_id" });

            migrationBuilder.CreateIndex(
                name: "ix_corrective_actions_legal_entity_number",
                schema: "quality",
                table: "corrective_actions",
                columns: new[] { "tenant_id", "legal_entity_id", "action_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_corrective_actions_scope",
                schema: "quality",
                table: "corrective_actions",
                columns: new[] { "tenant_id", "legal_entity_id", "status", "due_date" });

            migrationBuilder.CreateIndex(
                name: "ix_dispositions_idempotency",
                schema: "quality",
                table: "dispositions",
                columns: new[] { "tenant_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_dispositions_nonconformance",
                schema: "quality",
                table: "dispositions",
                columns: new[] { "tenant_id", "nonconformance_id", "decided_at" });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_characteristics_revision",
                schema: "quality",
                table: "inspection_characteristics",
                columns: new[] { "tenant_id", "revision_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_characteristics_revision_code",
                schema: "quality",
                table: "inspection_characteristics",
                columns: new[] { "tenant_id", "revision_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inspection_plan_revisions_plan",
                schema: "quality",
                table: "inspection_plan_revisions",
                columns: new[] { "tenant_id", "inspection_plan_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_plan_revisions_plan_number",
                schema: "quality",
                table: "inspection_plan_revisions",
                columns: new[] { "tenant_id", "inspection_plan_id", "revision_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inspection_plans_active_scope",
                schema: "quality",
                table: "inspection_plans",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "source_type" },
                unique: true,
                filter: "status = 'active'");

            migrationBuilder.CreateIndex(
                name: "ix_inspection_plans_legal_entity_number",
                schema: "quality",
                table: "inspection_plans",
                columns: new[] { "tenant_id", "legal_entity_id", "plan_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inspection_plans_scope",
                schema: "quality",
                table: "inspection_plans",
                columns: new[] { "tenant_id", "item_id", "source_type", "legal_entity_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_results_inspection",
                schema: "quality",
                table: "inspection_results",
                columns: new[] { "tenant_id", "inspection_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspection_results_inspection_characteristic",
                schema: "quality",
                table: "inspection_results",
                columns: new[] { "tenant_id", "inspection_id", "characteristic_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inspections_history",
                schema: "quality",
                table: "inspections",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "opened_at" });

            migrationBuilder.CreateIndex(
                name: "ix_inspections_legal_entity_number",
                schema: "quality",
                table: "inspections",
                columns: new[] { "tenant_id", "legal_entity_id", "inspection_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inspections_lot",
                schema: "quality",
                table: "inspections",
                columns: new[] { "tenant_id", "lot_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspections_revision",
                schema: "quality",
                table: "inspections",
                columns: new[] { "tenant_id", "plan_revision_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inspections_source_event",
                schema: "quality",
                table: "inspections",
                columns: new[] { "tenant_id", "source_type", "source_event_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_history",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "legal_entity_id", "item_id", "detected_at" });

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_inspection_characteristic",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "inspection_id", "characteristic_id" },
                unique: true,
                filter: "characteristic_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_legal_entity_number",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "legal_entity_id", "nonconformance_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_nonconformances_lot",
                schema: "quality",
                table: "nonconformances",
                columns: new[] { "tenant_id", "lot_id" });

            migrationBuilder.CreateIndex(
                name: "ix_outbox_messages_dispatch",
                schema: "quality",
                table: "outbox_messages",
                columns: new[] { "tenant_id", "dispatched_at", "occurred_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "corrective_action_nonconformances",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "corrective_actions",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "dispositions",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "inspection_characteristics",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "inspection_plan_revisions",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "inspection_plans",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "inspection_results",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "inspections",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "nonconformances",
                schema: "quality");

            migrationBuilder.DropTable(
                name: "outbox_messages",
                schema: "quality");
        }
    }
}
